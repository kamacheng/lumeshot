using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Dapplo.Windows.Common.Structs;
using Greenshot.Base.Interfaces.Ocr;
using Greenshot.Base.Interfaces.Plugin;

namespace Greenshot.Ocr
{
    public enum OcrDragMode
    {
        None,
        WholeLineMarquee,
        IntraLineWords,
        MultiLineWords
    }

    /// <summary>
    /// Shared interactive OCR selection state machine used by both CaptureWindow (T mode) and ImagePinWindow (T mode).
    /// Supports cumulative click-to-toggle skip-line selection, double-click instant single-line copy,
    /// marquee whole-line batch selection, horizontal intra-line word/character sweeping, and Shift multi-line word selection.
    /// </summary>
    public sealed class OcrSelectionModel
    {
        private readonly List<IOcrLineFeature> _lines = new List<IOcrLineFeature>();
        private readonly Dictionary<IOcrLineFeature, HashSet<int>> _selectedWords = new Dictionary<IOcrLineFeature, HashSet<int>>();

        public event Action SelectionChanged;

        public IReadOnlyList<IOcrLineFeature> Lines => _lines;

        public int LineCount => _lines.Count;

        public bool HasSelection => _selectedWords.Count > 0;

        public int SelectedLineCount => _selectedWords.Count;

        public bool IsAllSelected => _lines.Count > 0 && _lines.All(IsWholeLineSelected);

        public int SelectedCharCount
        {
            get
            {
                string text = BuildSelectedText(fallbackToAllIfEmpty: false);
                if (string.IsNullOrEmpty(text)) return 0;
                int count = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    if (!char.IsWhiteSpace(text[i])) count++;
                }
                return count;
            }
        }

        public void SetLines(IEnumerable<IOcrLineFeature> lines)
        {
            _lines.Clear();
            _selectedWords.Clear();
            if (lines != null)
            {
                foreach (var line in lines)
                {
                    if (line != null && !line.Box.IsEmpty)
                    {
                        _lines.Add(line);
                    }
                }
                SortLinesReadingOrder();
            }
            SelectionChanged?.Invoke();
        }

        public void SyncLines(IEnumerable<IOcrLineFeature> lines)
        {
            var fresh = new List<IOcrLineFeature>();
            var freshSet = new HashSet<IOcrLineFeature>();
            if (lines != null)
            {
                foreach (var line in lines)
                {
                    if (line != null && !line.Box.IsEmpty && freshSet.Add(line))
                    {
                        fresh.Add(line);
                    }
                }
            }

            _lines.Clear();
            _lines.AddRange(fresh);
            SortLinesReadingOrder();

            // Prune any stale selections if features were replaced (e.g. UI Automation replacing OCR)
            var stale = _selectedWords.Keys.Where(k => !freshSet.Contains(k)).ToList();
            foreach (var k in stale)
            {
                _selectedWords.Remove(k);
            }

            SelectionChanged?.Invoke();
        }

        public IOcrLineFeature FindLineAt(Point pt)
        {
            for (int i = 0; i < _lines.Count; i++)
            {
                var line = _lines[i];
                if (!line.Box.IsEmpty && line.Box.Contains(pt))
                {
                    return line;
                }
            }
            return null;
        }

        public bool IsLineSelected(IOcrLineFeature line) => line != null && _selectedWords.ContainsKey(line);

        public bool IsWholeLineSelected(IOcrLineFeature line)
        {
            if (line == null || !_selectedWords.TryGetValue(line, out var indices))
            {
                return false;
            }
            return line.Words == null || line.Words.Count == 0 || indices.Count >= line.Words.Count;
        }

        public bool IsWordSelected(IOcrLineFeature line, int wordIndex)
        {
            if (line == null || !_selectedWords.TryGetValue(line, out var indices))
            {
                return false;
            }
            return line.Words == null || line.Words.Count == 0 || indices.Contains(wordIndex);
        }

        /// <summary>
        /// Single-click toggle on a text line: selects whole line if unselected, deselects if selected (no Ctrl required for skip-line selection).
        /// </summary>
        public void ToggleLine(IOcrLineFeature line)
        {
            if (line == null) return;
            if (_selectedWords.ContainsKey(line))
            {
                _selectedWords.Remove(line);
            }
            else
            {
                SelectWholeLineInternal(line);
            }
            SelectionChanged?.Invoke();
        }

        public void ToggleSelectAll()
        {
            if (IsAllSelected)
            {
                _selectedWords.Clear();
            }
            else
            {
                foreach (var line in _lines)
                {
                    SelectWholeLineInternal(line);
                }
            }
            SelectionChanged?.Invoke();
        }

        public void ClearSelection()
        {
            if (_selectedWords.Count == 0) return;
            _selectedWords.Clear();
            SelectionChanged?.Invoke();
        }

        public static OcrDragMode ClassifyDrag(Rect dragRect, IOcrLineFeature anchorLine, bool shiftHeld)
        {
            if (dragRect.IsEmpty || (dragRect.Width < 4 && dragRect.Height < 4))
            {
                return OcrDragMode.None;
            }
            if (shiftHeld)
            {
                return OcrDragMode.MultiLineWords;
            }
            if (anchorLine != null && anchorLine.Words != null && anchorLine.Words.Count > 1)
            {
                var ab = anchorLine.Bounds;
                double vMargin = Math.Max(10.0, ab.Height * 0.45);
                bool staysInLineBand = dragRect.Top >= ab.Top - vMargin && dragRect.Bottom <= ab.Bottom + vMargin;
                if (staysInLineBand && dragRect.Width >= 4.0)
                {
                    return OcrDragMode.IntraLineWords;
                }
            }
            return OcrDragMode.WholeLineMarquee;
        }

        /// <summary>
        /// Computes which lines/words are hit by an active drag gesture (used identically by both live preview rendering and MouseUp commit).
        /// </summary>
        public Dictionary<IOcrLineFeature, HashSet<int>> ComputeDragHits(Rect dragRect, IOcrLineFeature anchorLine, bool shiftHeld, out OcrDragMode mode)
        {
            var hits = new Dictionary<IOcrLineFeature, HashSet<int>>();
            mode = ClassifyDrag(dragRect, anchorLine, shiftHeld);
            if (mode == OcrDragMode.None) return hits;

            var nativeRect = ToNativeRect(dragRect);

            if (mode == OcrDragMode.IntraLineWords && anchorLine != null && anchorLine.Words != null)
            {
                var wordIndices = new HashSet<int>();
                for (int i = 0; i < anchorLine.Words.Count; i++)
                {
                    var wb = anchorLine.Words[i].Box;
                    if (wb.IsEmpty) continue;
                    // Match horizontally along the line band so slight vertical hand drift never skips a character
                    var ur = wb.Unrotated;
                    bool xOverlap = ur.Right >= dragRect.Left && ur.Left <= dragRect.Right;
                    if (wb.IntersectsWith(nativeRect) || xOverlap)
                    {
                        wordIndices.Add(i);
                    }
                }
                if (wordIndices.Count > 0)
                {
                    hits[anchorLine] = wordIndices;
                }
                return hits;
            }

            if (mode == OcrDragMode.MultiLineWords)
            {
                foreach (var line in _lines)
                {
                    if (!line.Box.IntersectsWith(nativeRect)) continue;
                    if (line.Words != null && line.Words.Count > 0)
                    {
                        var wordIndices = new HashSet<int>();
                        for (int i = 0; i < line.Words.Count; i++)
                        {
                            if (!line.Words[i].Box.IsEmpty && line.Words[i].Box.IntersectsWith(nativeRect))
                            {
                                wordIndices.Add(i);
                            }
                        }
                        if (wordIndices.Count > 0)
                        {
                            hits[line] = wordIndices;
                        }
                    }
                    else
                    {
                        hits[line] = new HashSet<int>();
                    }
                }
                return hits;
            }

            // WholeLineMarquee: touching any part of a text box selects the entire line cleanly
            foreach (var line in _lines)
            {
                if (!line.Box.IntersectsWith(nativeRect)) continue;
                var all = new HashSet<int>();
                if (line.Words != null)
                {
                    for (int i = 0; i < line.Words.Count; i++) all.Add(i);
                }
                hits[line] = all;
            }
            return hits;
        }

        /// <summary>
        /// Commits a finished drag gesture into the cumulative selection set. Returns true if at least one line/word was matched.
        /// </summary>
        public bool CommitDrag(Rect dragRect, IOcrLineFeature anchorLine, bool shiftHeld)
        {
            var hits = ComputeDragHits(dragRect, anchorLine, shiftHeld, out var mode);
            if (hits.Count == 0) return false;

            if (mode == OcrDragMode.IntraLineWords && anchorLine != null && hits.TryGetValue(anchorLine, out var draggedWords))
            {
                // If user already had this whole line selected and now drags a subset inside it, refine to that subset
                if (IsWholeLineSelected(anchorLine) && anchorLine.Words != null && draggedWords.Count < anchorLine.Words.Count)
                {
                    _selectedWords[anchorLine] = new HashSet<int>(draggedWords);
                }
                else
                {
                    if (!_selectedWords.TryGetValue(anchorLine, out var existing))
                    {
                        existing = new HashSet<int>();
                        _selectedWords[anchorLine] = existing;
                    }
                    foreach (int idx in draggedWords) existing.Add(idx);
                }
            }
            else
            {
                foreach (var kv in hits)
                {
                    if (kv.Key.Words == null || kv.Key.Words.Count == 0)
                    {
                        _selectedWords[kv.Key] = new HashSet<int>();
                    }
                    else
                    {
                        if (!_selectedWords.TryGetValue(kv.Key, out var existing))
                        {
                            existing = new HashSet<int>();
                            _selectedWords[kv.Key] = existing;
                        }
                        foreach (int idx in kv.Value) existing.Add(idx);
                    }
                }
            }

            SelectionChanged?.Invoke();
            return true;
        }

        public string BuildSingleLineText(IOcrLineFeature line)
        {
            if (line == null) return string.Empty;
            if (line.Words != null && line.Words.Count > 0)
            {
                return OcrLines.JoinWords(line.Words.Select(w => w.Text));
            }
            return line.Text ?? string.Empty;
        }

        public string BuildSelectedText(bool fallbackToAllIfEmpty = false)
        {
            if (_selectedWords.Count == 0)
            {
                return fallbackToAllIfEmpty ? BuildAllText() : string.Empty;
            }

            var sb = new StringBuilder();
            for (int i = 0; i < _lines.Count; i++)
            {
                var line = _lines[i];
                if (!_selectedWords.TryGetValue(line, out var indices)) continue;

                string lineText;
                if (line.Words != null && line.Words.Count > 0)
                {
                    var chosen = new List<string>(indices.Count);
                    for (int w = 0; w < line.Words.Count; w++)
                    {
                        if (indices.Contains(w))
                        {
                            chosen.Add(line.Words[w].Text);
                        }
                    }
                    lineText = OcrLines.JoinWords(chosen);
                }
                else
                {
                    lineText = line.Text ?? string.Empty;
                }

                if (!string.IsNullOrEmpty(lineText))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(lineText);
                }
            }
            return sb.ToString();
        }

        public string BuildAllText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _lines.Count; i++)
            {
                string lineText = BuildSingleLineText(_lines[i]);
                if (!string.IsNullOrEmpty(lineText))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(lineText);
                }
            }
            return sb.ToString();
        }

        private void SelectWholeLineInternal(IOcrLineFeature line)
        {
            var set = new HashSet<int>();
            if (line.Words != null)
            {
                for (int i = 0; i < line.Words.Count; i++) set.Add(i);
            }
            _selectedWords[line] = set;
        }

        private void SortLinesReadingOrder()
        {
            _lines.Sort((a, b) =>
            {
                double minH = Math.Max(8.0, Math.Min(a.Bounds.Height, b.Bounds.Height));
                double dy = a.Box.Center.Y - b.Box.Center.Y;
                if (Math.Abs(dy) > minH * 0.55)
                {
                    return dy < 0 ? -1 : 1;
                }
                return a.Box.Center.X.CompareTo(b.Box.Center.X);
            });
        }

        private static NativeRect ToNativeRect(Rect r)
        {
            int x = (int)Math.Floor(r.X);
            int y = (int)Math.Floor(r.Y);
            int w = Math.Max(1, (int)Math.Ceiling(r.Right) - x);
            int h = Math.Max(1, (int)Math.Ceiling(r.Bottom) - y);
            return new NativeRect(x, y, w, h);
        }
    }

    /// <summary>
    /// Shared crisp 3-state vector renderer for interactive OCR boxes (unselected outline, hover tint, selected amber fill + border, and live drag preview).
    /// </summary>
    public static class OcrSelectionRenderer
    {
        private static readonly SolidColorBrush UnselectedOutlineBrush = Frozen(Color.FromArgb(0x8A, 0xE5, 0x39, 0x35));
        private static readonly SolidColorBrush UiAutoOutlineBrush = Frozen(Color.FromArgb(0x9A, 0x1E, 0x90, 0xFF));
        private static readonly SolidColorBrush HoverFillBrush = Frozen(Color.FromArgb(0x36, 0xFF, 0xD6, 0x0A));
        private static readonly SolidColorBrush HoverBorderBrush = Frozen(Color.FromArgb(0xE0, 0xFF, 0x6B, 0x5B));
        private static readonly SolidColorBrush SelectedFillBrush = Frozen(Color.FromArgb(0x74, 0xFF, 0xDC, 0x32));
        private static readonly SolidColorBrush SelectedBorderBrush = Frozen(Color.FromArgb(0xF2, 0xFF, 0x9F, 0x0A));
        private static readonly SolidColorBrush PreviewFillBrush = Frozen(Color.FromArgb(0x5E, 0xFF, 0xE0, 0x42));
        private static readonly SolidColorBrush MarqueeFillBrush = Frozen(Color.FromArgb(0x20, 0x3C, 0xB3, 0x71));
        private static readonly SolidColorBrush MarqueeBorderBrush = Frozen(Color.FromArgb(0xDF, 0x2E, 0x8B, 0x57));

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static void DrawBackgroundLines(DrawingContext dc, OcrSelectionModel model, double invScale = 1.0)
        {
            if (dc == null || model == null || model.LineCount == 0) return;

            double stroke = Math.Max(1.0, invScale);
            var ocrPen = new Pen(UnselectedOutlineBrush, stroke);
            ocrPen.Freeze();
            var uiaPen = new Pen(UiAutoOutlineBrush, stroke);
            uiaPen.Freeze();

            var lines = model.Lines;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var box = line.Box;
                if (box.IsEmpty) continue;
                var pen = line.Source == TextSource.UiAutomation ? uiaPen : ocrPen;
                var outline = box.IsRotated
                    ? box.Unrotated
                    : new Rect(line.Bounds.X + 0.5, line.Bounds.Y + 0.5, line.Bounds.Width, line.Bounds.Height);
                DrawRotated(dc, box, () => dc.DrawRectangle(null, pen, outline));
            }
        }

        public static void DrawInteractiveState(
            DrawingContext dc,
            OcrSelectionModel model,
            IOcrLineFeature hoveredLine,
            bool isDragging,
            Rect dragRect,
            IOcrLineFeature dragAnchorLine,
            bool shiftHeld,
            double invScale = 1.0)
        {
            if (dc == null || model == null) return;

            double stroke = Math.Max(1.0, invScale);
            var selectedPen = new Pen(SelectedBorderBrush, Math.Max(1.25, 1.35 * invScale));
            selectedPen.Freeze();
            var hoverPen = new Pen(HoverBorderBrush, Math.Max(1.1, 1.2 * invScale));
            hoverPen.Freeze();

            // 1. Committed selections (whole lines and partial intra-line word selections)
            var lines = model.Lines;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (!model.IsLineSelected(line)) continue;

                if (model.IsWholeLineSelected(line))
                {
                    DrawBox(dc, line.Box, SelectedFillBrush, selectedPen);
                }
                else if (line.Words != null)
                {
                    for (int w = 0; w < line.Words.Count; w++)
                    {
                        if (model.IsWordSelected(line, w) && !line.Words[w].Box.IsEmpty)
                        {
                            DrawBox(dc, line.Words[w].Box, SelectedFillBrush, selectedPen);
                        }
                    }
                }
            }

            // 2. Live drag preview (or hover cue when idle)
            if (isDragging && !dragRect.IsEmpty && (dragRect.Width >= 4 || dragRect.Height >= 4))
            {
                var hits = model.ComputeDragHits(dragRect, dragAnchorLine, shiftHeld, out var mode);
                foreach (var kv in hits)
                {
                    var line = kv.Key;
                    if (mode == OcrDragMode.WholeLineMarquee || line.Words == null || line.Words.Count == 0)
                    {
                        DrawBox(dc, line.Box, PreviewFillBrush, selectedPen);
                    }
                    else
                    {
                        foreach (int wIdx in kv.Value)
                        {
                            if (wIdx >= 0 && wIdx < line.Words.Count && !line.Words[wIdx].Box.IsEmpty)
                            {
                                DrawBox(dc, line.Words[wIdx].Box, PreviewFillBrush, null);
                            }
                        }
                    }
                }

                // Draw clean marquee rectangle for whole-line / Shift multi-line drag; skip tall green box during sleek intra-line word sweep
                if (mode != OcrDragMode.IntraLineWords)
                {
                    var marqueePen = new Pen(MarqueeBorderBrush, Math.Max(1.0, 1.2 * stroke));
                    marqueePen.Freeze();
                    dc.DrawRectangle(MarqueeFillBrush, marqueePen, dragRect);
                }
            }
            else if (hoveredLine != null && !hoveredLine.Box.IsEmpty)
            {
                if (!model.IsWholeLineSelected(hoveredLine))
                {
                    DrawBox(dc, hoveredLine.Box, HoverFillBrush, hoverPen);
                }
                else
                {
                    DrawBox(dc, hoveredLine.Box, null, hoverPen);
                }
            }
        }

        private static void DrawBox(DrawingContext dc, OcrBox box, Brush fill, Pen border)
        {
            if (box.IsEmpty) return;
            DrawRotated(dc, box, () => dc.DrawRectangle(fill, border, box.Unrotated));
        }

        private static void DrawRotated(DrawingContext dc, OcrBox box, Action draw)
        {
            if (!box.IsRotated)
            {
                draw();
                return;
            }
            dc.PushTransform(new RotateTransform(box.Angle, box.Center.X, box.Center.Y));
            draw();
            dc.Pop();
        }
    }
}
