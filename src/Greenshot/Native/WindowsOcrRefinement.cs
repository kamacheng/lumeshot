using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces.Ocr;
using Greenshot.Base.Interfaces.Plugin;

namespace Greenshot.Plugin.Win10
{
    internal static class WindowsOcrRefinement
    {
        // The second pass is for snippets. Keep full-monitor recognition at its original cost.
        internal const int MaxInputPixels = 1_200_000;

        // A pair of long parallel edges no more than three pixels apart is a possible
        // grid rule. Require repeated rules in BOTH directions before touching any pixels.
        private static List<(int Start, int End)> Rules(int[] edges, int length)
        {
            var rules = new List<(int, int)>();
            int threshold = length * 7 / 10;
            for (int i = 1; i < edges.Length - 1; i++)
            {
                if (edges[i] < threshold) continue;
                for (int j = i + 1; j < edges.Length && j <= i + 3; j++)
                {
                    if (edges[j] < threshold) continue;
                    rules.Add((i, j));
                    i = j;
                    break;
                }
            }
            return rules;
        }

        private static unsafe Bitmap WithoutGrid(BitmapData input, int w, int h, int[] columns)
        {
            if (w < 64 || h < 36) return null;
            var vertical = Rules(columns, h);
            if (vertical.Count < 2 || vertical.Count > w / 12 || !vertical.Any(v => v.Start > 6 && v.End < w - 6)) return null;
            var rows = new int[h];
            for (int y = 1; y < h; y++)
            {
                var pixel = (byte*)input.Scan0 + (long)y * input.Stride;
                var above = pixel - input.Stride;
                for (int x = 0; x < w; x++, pixel += 4, above += 4)
                {
                    int delta = pixel[0] - above[0] + 2 * (pixel[1] - above[1]) + pixel[2] - above[2];
                    if (Math.Abs(delta) >= 36) rows[y]++;
                }
            }
            var horizontal = Rules(rows, w);
            if (horizontal.Count < 2 || horizontal.Count > h / 8 || !horizontal.Any(r => r.Start > 4 && r.End < h - 4)) return null;

            // Repair only the temporary raster. Copy a neighbouring background pixel for
            // each thin stroke so dark and alternating row backgrounds retain their colour.
            var result = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            try
            {
                var data = result.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int rule = 0;
                    for (int y = 0; y < h; y++)
                    {
                        if (rule < horizontal.Count && y >= horizontal[rule].End) rule++;
                        int from = rule < horizontal.Count && y >= horizontal[rule].Start ? horizontal[rule].Start - 1 : y;
                        var source = (byte*)input.Scan0 + (long)from * input.Stride;
                        var target = (uint*)((byte*)data.Scan0 + (long)y * data.Stride);
                        Buffer.MemoryCopy(source, target, w * 4, w * 4);
                        foreach (var line in vertical)
                            for (int x = line.Start; x < line.End; x++) target[x] = target[line.Start - 1];
                    }
                }
                finally { result.UnlockBits(data); }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        // Measure runs of ink between quiet scan lines only on small regions.
        // A full-height quiet gutter is safe to shorten without cutting through any words.
        internal static unsafe double SuggestedScale(Bitmap bitmap, out (int X, int Width)[] gutters,
            out Bitmap clean, bool detectGrid = true)
        {
            clean = null;
            gutters = Array.Empty<(int, int)>();
            int w = bitmap.Width, h = bitmap.Height;
            if ((long)w * h > MaxInputPixels || w < 8 || h < 5) return 1;
            var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var bands = new List<int>();
                var columns = new int[w];
                int band = 0;
                for (int y = 0; y <= h; ++y)
                {
                    int edges = 0;
                    if (y < h)
                    {
                        var row = (byte*)data.Scan0 + (long)y * data.Stride;
                        int before = row[0] + 2 * row[1] + row[2];
                        for (int x = 1; x < w; x++)
                        {
                            row += 4;
                            int luma = row[0] + 2 * row[1] + row[2];
                            int delta = Math.Abs(luma - before);
                            if (delta >= 36) columns[x]++;
                            if (delta >= 60) edges++;
                            before = luma;
                        }
                    }
                    if (edges >= 5) { band++; continue; }
                    if (band >= 5) bands.Add(band);
                    band = 0;
                }

                if (detectGrid)
                {
                    clean = WithoutGrid(data, w, h, columns);
                    if (clean != null) return SuggestedScale(clean, out gutters, out _, false);
                }

                if (bands.Count == 0) return 1;
                bands.Sort();
                int size = bands[(bands.Count - 1) / 2];
                if (bands.Count >= 2 && size <= 52 && w >= 7 * size && bands.Last() <= 2 * size)
                {
                    var cuts = new List<(int, int)>();
                    int prior = -1, density = 0;
                    for (int x = 0; x < w; x++)
                    {
                        if (columns[x] == 0) continue;
                        int gap = x - prior - 1;
                        if (prior >= 0 && gap >= 2 * size)
                        {
                            // Keep enough separation to prevent adjoining numbers becoming a single token.
                            if (density >= 3 * size) cuts.Add((prior + 1 + size / 3, gap - 2 * (size / 3)));
                            density = 0;
                        }
                        density += columns[x];
                        prior = x;
                    }
                    if (cuts.Count >= 1 && cuts.Count <= 24 && density >= 3 * size) gutters = cuts.ToArray();
                }
                if (size <= 17) return 2;
                // A smaller enlargement smooths split strokes in medium-size screen fonts.
                // Keep table strips on integral pixels so their joins are exact.
                return size <= 32 && gutters.Length == 0 && bands.Last() <= 2 * size ? 1.4 : 1;
            }
            finally { bitmap.UnlockBits(data); }
        }

        private static bool Latin(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
        private static bool Candidate(string text) =>
            text?.Length >= 2 && text.Any(c => Latin(c) || char.IsDigit(c)) && text.All(c => c <= 127);

        // Treat a row as prose in English only when both recognizers agree on at least
        // two real words. This excludes isolated IDs embedded in Chinese text.
        private static bool EnglishSentence(IOcrLineFeature original, IOcrLineFeature english)
        {
            if (original.Text.Length < 10 || original.Text.Count(Latin) < original.Text.Length * .65 ||
                original.Text.Count(char.IsDigit) > 1 || original.Text.Count(c => c >= 0x4e00 && c <= 0x9fff) > 1 ||
                original.Text.IndexOfAny(new[] { '_', '/', '\\', '@' }) >= 0) return false;
            // A real standalone number must not silently disappear from a sentence.
            for (int i = 0; i < original.Text.Length; i++)
            {
                if (char.IsDigit(original.Text[i]) && (i == 0 || i == original.Text.Length - 1 ||
                    !Latin(original.Text[i - 1]) || !Latin(original.Text[i + 1]))) return false;
            }
            var words = english.Words;
            if (words.Count < 3 || words.Any(w => !Candidate(w.Text) || w.Text.Any(char.IsDigit))) return false;
            return words.Count(w => w.Text.Count(Latin) >= 3 &&
                original.Text.IndexOf(w.Text, StringComparison.OrdinalIgnoreCase) >= 0) >= 2;
        }

        // Windows exposes no confidence scores. Keep the Chinese result unless an English token
        // covers a corresponding Latin/number run. Do not substitute lookalike digits by rule.
        internal static List<IOcrLineFeature> Refine(List<IOcrLineFeature> primary,
            List<IOcrLineFeature> english, CancellationToken token)
        {
            if (english.Count == 0) return primary;
            var replacements = new Dictionary<IOcrLineFeature, List<OcrWordInfo>>();
            var extras = new List<IOcrLineFeature>();
            foreach (var line in english)
            {
                token.ThrowIfCancellationRequested();
                // Small deskew angles occur even in a screenshot. Compare only matching axes.
                if (Math.Abs(line.Box.Angle) > 3) continue;
                var other = primary.Where(l => Math.Abs(l.Box.Angle - line.Box.Angle) < .1 &&
                    Math.Abs(l.Box.Center.Y - line.Box.Center.Y) < Math.Min(l.Box.Height, line.Box.Height) * .55).ToArray();
                if (other.Length == 1 && EnglishSentence(other[0], line) &&
                    Math.Abs(other[0].Box.Unrotated.Left - line.Box.Unrotated.Left) < line.Box.Height * .4 &&
                    Math.Abs(other[0].Box.Unrotated.Right - line.Box.Unrotated.Right) < line.Box.Height * 1.35 &&
                    !replacements.ContainsKey(other[0]))
                {
                    replacements[other[0]] = line.Words;
                    continue;
                }

                foreach (var word in line.Words)
                {
                    if (!Candidate(word.Text)) continue;
                    var box = word.Box.Unrotated;
                    var parent = other.FirstOrDefault(l => l.Box.Unrotated.IntersectsWith(box));
                    if (parent == null)
                    {
                        // A separate numeric cell can be absent in the Chinese pass. An arbitrary
                        // English reading of a Chinese-only region is not enough to add a new cell.
                        if (word.Text.Count(char.IsDigit) >= 2 && !word.Text.Any(Latin) &&
                            primary.All(l => !l.Box.Unrotated.IntersectsWith(box)) && (other.Length > 0 || primary.Count == 0))
                            extras.Add(new DetectedOcrLine(word.Box, word.Text, new List<OcrWordInfo> { word }));
                        continue;
                    }
                    if (!replacements.TryGetValue(parent, out var words)) words = parent.Words;
                    int first = words.FindIndex(w => w.Box.Center.X >= box.Left && w.Box.Center.X <= box.Right);
                    if (first < 0) continue;
                    int last = first;
                    while (last + 1 < words.Count && words[last + 1].Box.Center.X <= box.Right) last++;
                    double tolerance = .35 * parent.Box.Height;
                    if (Math.Abs(words[first].Box.Unrotated.Left - box.Left) > tolerance ||
                        Math.Abs(words[last].Box.Unrotated.Right - box.Right) > tolerance) continue;
                    string original = string.Concat(words.Skip(first).Take(last - first + 1).Select(w => w.Text));
                    // Agreement on a single numeric token is also evidence about missing spaces.
                    if (original == word.Text && (first == last || !original.All(char.IsDigit))) continue;
                    if (original.Count(c => Latin(c) || char.IsDigit(c)) < Math.Max(1, original.Length / 3)) continue;
                    if (word.Text.Count(char.IsDigit) < original.Count(char.IsDigit)) continue;
                    if (word.Text.Any(char.IsDigit) && original.All(Latin)) continue;
                    if (original.Count(c => c >= 0x4e00 && c <= 0x9fff && c != '一') > 1) continue;
                    if (ReferenceEquals(words, parent.Words)) replacements[parent] = words = new List<OcrWordInfo>(words);
                    words.RemoveRange(first, last - first + 1);
                    words.Insert(first, word);
                }
            }
            if (replacements.Count == 0 && extras.Count == 0) return primary;
            var result = new List<IOcrLineFeature>(primary.Count + extras.Count);
            foreach (var line in primary)
                result.Add(replacements.TryGetValue(line, out var words)
                    ? new DetectedOcrLine(default(OcrBox), OcrLines.JoinWords(words.Select(w => w.Text)), words)
                    : line);
            result.AddRange(extras);
            return result;
        }
    }
}
