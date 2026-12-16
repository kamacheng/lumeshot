using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Greenshot.Base.Interfaces.Plugin;

namespace Greenshot.Base.Interfaces.Ocr
{
    /// <summary>Reconstruct visual rows before exporting. A Windows OCR "line" may be just one cell.</summary>
    public static class OcrTextLayout
    {
        private sealed class Fragment
        {
            public IOcrLineFeature Line;
            public double Left;
            public double Y;
            public double Height;
        }

        private sealed class Cell
        {
            public double Left;
            public double Right;
            public readonly StringBuilder Text = new();
        }

        private sealed class Row
        {
            public readonly List<Fragment> Parts = new();
            public readonly List<Cell> Cells = new();
            public Fragment Anchor => Parts[0];
        }

        // All boxes returned by Windows have the same skew. Project their centres on the text axes.
        private static (double X, double Y) Project(OcrBox box)
        {
            if (!box.IsRotated) return (box.Center.X, box.Center.Y);
            double a = box.Angle * Math.PI / 180;
            return (box.Center.X * Math.Cos(a) + box.Center.Y * Math.Sin(a),
                box.Center.Y * Math.Cos(a) - box.Center.X * Math.Sin(a));
        }

        private static List<Row> Rows(IEnumerable<IOcrLineFeature> lines)
        {
            var parts = new List<Fragment>();
            foreach (var line in lines)
            {
                if (line == null) continue;
                var (x, y) = Project(line.Box);
                parts.Add(new Fragment { Line = line, Left = x - line.Box.Width / 2, Y = y, Height = Math.Max(1, line.Box.Height) });
            }

            // Do not use a fuzzy Y comparison inside Sort: A~B and B~C does not imply A~C.
            var rows = new List<Row>();
            Row row = null;
            foreach (var part in parts.OrderBy(p => p.Y))
            {
                if (row == null || part.Line.Box.IsEmpty || row.Anchor.Line.Box.IsEmpty ||
                    Math.Abs(row.Anchor.Line.Box.Angle - part.Line.Box.Angle) > 1 ||
                    part.Y - row.Anchor.Y > Math.Min(part.Height, row.Anchor.Height) * .54)
                {
                    row = new Row();
                    rows.Add(row);
                }
                row.Parts.Add(part);
            }

            foreach (var r in rows) r.Parts.Sort((a, b) => a.Left.CompareTo(b.Left));
            return rows;
        }

        public static IEnumerable<IOcrLineFeature[]> ReadingRows(IEnumerable<IOcrLineFeature> lines) =>
            Rows(lines).Select(r => r.Parts.Select(p => p.Line).ToArray());

        private static bool Cjk(char c) =>
            c is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF'
                or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE4F' or >= '\uFF00' and <= '\uFFEF';

        internal static bool Space(string previous, string next) => Space(previous[previous.Length - 1], next[0], double.NaN);

        private static bool Space(char a, char b, double gap, bool singleDigit = false)
        {
            if (char.IsWhiteSpace(a) || char.IsWhiteSpace(b)) return false;
            if (",.;:!?%)]}，。；：！？、）》】…".IndexOf(b) >= 0 || "([{（《【￥$#".IndexOf(a) >= 0) return false;
            if ("@_\\/".IndexOf(a) >= 0 || "@_\\/".IndexOf(b) >= 0) return false;
            if ((a == '-' || b == '-' || a == '\'' || b == '\'') && !(gap >= .25)) return false;
            if ((a == '.' || a == ',' || a == ':') && char.IsDigit(b) && !(gap > .22)) return false;
            if (a == '.' && gap < .19) return false;
            if (Cjk(a) || Cjk(b))
                return Cjk(a) != Cjk(b) && gap >= .23 && char.IsLetterOrDigit(a) && char.IsLetterOrDigit(b);
            // Fragments of a number or identifier often come back as several touching words.
            if (char.IsDigit(a) && char.IsDigit(b) && gap <= (singleDigit ? .34 : .235)) return false;
            if (gap < .14 && char.IsLetterOrDigit(a) && char.IsLetterOrDigit(b)) return false;
            return true;
        }

        private static void Add(Row row, OcrBox box, string text, bool continuation)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var (x, _) = Project(box);
            double left = x - box.Width / 2, right = x + box.Width / 2;
            var last = row.Cells.LastOrDefault();
            double gap = last == null || box.IsEmpty ? double.NaN : (left - last.Right) / row.Anchor.Height;
            if (last == null || gap >= (continuation ? 1.8 : 1.35))
            {
                var cell = new Cell { Left = left, Right = right };
                cell.Text.Append(text);
                row.Cells.Add(cell);
                return;
            }
            if (Space(last.Text[last.Text.Length - 1], text[0], gap, text.Length == 1)) last.Text.Append(' ');
            last.Text.Append(text);
            last.Right = Math.Max(last.Right, right);
        }

        /// <summary>Use the same output for a capture, a pin, a partial selection and quick copy. Index -1 denotes a line without words.</summary>
        public static string Format(IEnumerable<IOcrLineFeature> lines, Func<IOcrLineFeature, int, bool> include = null)
        {
            if (lines == null) return string.Empty;
            var rows = Rows(lines);
            foreach (var row in rows)
            {
                foreach (var part in row.Parts)
                {
                    var line = part.Line;
                    if (line.Source == TextSource.UiAutomation && !string.IsNullOrEmpty(line.Text) &&
                        (include == null || (line.Words?.Count > 0 && Enumerable.Range(0, line.Words.Count).All(i => include(line, i)))))
                    {
                        Add(row, line.Box, line.Text, false);
                        continue;
                    }
                    if (line.Words == null || line.Words.Count == 0)
                    {
                        if (include == null || include(line, -1)) Add(row, line.Box, line.Text, false);
                        continue;
                    }
                    for (int i = 0; i < line.Words.Count; i++)
                    {
                        if (include != null && !include(line, i)) continue;
                        var word = line.Words[i];
                        Add(row, word.Box, word.Text, i > 0);
                    }
                }
            }

            var result = new StringBuilder();
            Row prior = null;
            int end = 0;
            Row template = null;
            bool isolatedGap = false;
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (row.Cells.Count == 0) continue;
                if (result.Length != 0) result.AppendLine();
                if (i >= end)
                {
                    // Start a new column grid after a paragraph gap. A table above a footnote
                    // must not add tabs to the footnote, even if their right edges align.
                    if (prior != null && (include == null || rows[i - 1] == prior)) result.AppendLine();
                    end = i + 1;
                    template = row;
                    int withColumns = row.Cells.Count > 1 ? 1 : 0;
                    int nonempty = 1;
                    while (end < rows.Count)
                    {
                        if (ParagraphBreak(rows, end)) break;
                        if (rows[end].Cells.Count > 0) nonempty++;
                        if (rows[end].Cells.Count > 1) withColumns++;
                        if (rows[end].Cells.Count > template.Cells.Count) template = rows[end];
                        end++;
                    }
                    // A missed word in a paragraph can create a large gap. A single
                    // such gap without a peer on any other line is weak evidence for a table.
                    isolatedGap = nonempty > 1 && withColumns == 1 && template.Cells.Count == 2 &&
                        template.Cells[1].Left - template.Cells[0].Right < 4 * template.Anchor.Height;
                    if (template.Cells.Count < 2 || nonempty < 2 || isolatedGap) template = null;
                }
                if (isolatedGap && row.Cells.Count == 2)
                {
                    result.Append(row.Cells[0].Text).Append(' ').Append(row.Cells[1].Text);
                }
                else WriteRow(result, row, template);
                prior = row;
            }
            return result.ToString();
        }

        private static bool ParagraphBreak(IReadOnlyList<Row> rows, int index)
        {
            var previous = rows[index - 1].Anchor;
            var next = rows[index].Anchor;
            double gap = next.Y - previous.Y;
            double height = Math.Max(previous.Height, next.Height);
            if (gap <= 2.6 * height) return false;
            // Lists and settings pages often have evenly spaced but tall rows.
            // Do not turn every row into a paragraph when another baseline repeats that cadence.
            if (gap > 5 * height) return true;
            if (index >= 2 && Math.Abs(previous.Y - rows[index - 2].Anchor.Y - gap) < .25 * gap) return false;
            if (index + 1 < rows.Count && Math.Abs(rows[index + 1].Anchor.Y - next.Y - gap) < .25 * gap) return false;
            return true;
        }

        private static void WriteRow(StringBuilder result, Row row, Row template)
        {
            int column = 0;
            for (int i = 0; i < row.Cells.Count; i++)
            {
                var cell = row.Cells[i];
                int target = column;
                if (template != null && row.Cells.Count < template.Cells.Count)
                {
                    // A numeric column may be right aligned. Leave enough room for the rest
                    // of the cells even when two adjacent short ones are a similar fit.
                    double closest = row.Anchor.Height * .85;
                    for (int j = column; j <= template.Cells.Count - row.Cells.Count + i; j++)
                    {
                        var candidate = template.Cells[j];
                        double delta = Math.Min(Math.Abs(cell.Left - candidate.Left), Math.Abs(cell.Right - candidate.Right));
                        if (delta >= closest) continue;
                        target = j;
                        closest = delta;
                    }
                }
                result.Append('\t', target - column + (i > 0 ? 1 : 0));
                result.Append(cell.Text.ToString());
                column = target + 1;
            }
            // Preserve the width of a sparse table when a final field is empty.
            // A standalone heading or note should not acquire trailing tabs.
            if (template != null && row.Cells.Count > 1 && column < template.Cells.Count)
                result.Append('\t', template.Cells.Count - column);
        }
    }
}
