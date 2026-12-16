using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Greenshot.Styles;

namespace Greenshot.Annotation
{
    /// <summary>
    /// Reusable interactive WPF vector annotation overlay shared by both CaptureWindow (M3) and PinWindow (M4).
    /// Supports creating, selecting, moving, resizing, inline Chinese IME text editing, Delete, and Undo/Redo.
    /// </summary>
    public sealed class AnnotationCanvas : Canvas
    {
        private enum DragMode
        {
            None,
            Creating,
            Moving,
            ResizingHandle
        }

        private readonly List<AnnotationItem> _items = new List<AnnotationItem>();
        private readonly AnnotationHistory _history = new AnnotationHistory();
        private readonly AnnotationRenderer _renderer = new AnnotationRenderer();

        private AnnotationToolKind _activeTool = AnnotationToolKind.Select;
        private Color _currentColor = Color.FromRgb(0xEF, 0x35, 0x1C);
        private double _currentThickness = 3.5;
        private double _currentFontSize = 22.0;
        private ObfuscateMode _currentObfuscateMode = ObfuscateMode.Mosaic;
        private ObfuscateShape _currentObfuscateShape = ObfuscateShape.Brush;
        private int _currentObfuscateStrength = 13;
        private TextBadgeStyle _currentTextStyle = TextBadgeStyle.Outlined;
        private Point? _hoverPoint;

        private BitmapSource _sourceBitmap;
        private AnnotationItem _selectedItem;
        private AnnotationItem _draftItem;
        private DragMode _dragMode = DragMode.None;
        private int _activeHandleIndex = -1;
        private Point _dragStartPoint;
        private Point _lastDragPoint;
        private Rect _resizeStartBounds;
        private bool _dragMoved;
        private List<AnnotationItem> _preDragSnapshot;

        private static readonly Pen BrushPreviewOuterPen;
        private static readonly Pen BrushPreviewInnerPen;

        static AnnotationCanvas()
        {
            BrushPreviewOuterPen = new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0x00, 0x00, 0x00)), 2.0);
            BrushPreviewOuterPen.Freeze();
            BrushPreviewInnerPen = new Pen(new SolidColorBrush(Color.FromArgb(0xEC, 0xFF, 0xFF, 0xFF)), 1.2);
            BrushPreviewInnerPen.Freeze();
        }

        // Inline TextBox for full Chinese IME editing
        private TextBox _inlineTextBox;
        private AnnotationItem _editingTextItem;
        private AnnotationItem _originalEditingTextClone;
        private List<AnnotationItem> _preTextEditSnapshot;
        private bool _editingNewText;

        public event Action StateChanged;

        private AnnotationItem _appearing;
        private Transform _entrance;

        // Animate just the new label on the interactive surface. Its real bounds, the history
        // and the renderer used for copying, OCR and saving are already final.
        private void ShowLabel(AnnotationItem label)
        {
            if (!IsLoaded || !SystemParameters.ClientAreaAnimation) return;
            _appearing = label;
            if (label.Kind == AnnotationToolKind.StepNumber)
            {
                var scale = new ScaleTransform(1, 1, label.Start.X, label.Start.Y);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, PorcelainMotion.Ease(.68, 1, 140));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, PorcelainMotion.Ease(.68, 1, 140));
                _entrance = scale;
            }
            else
            {
                var move = new TranslateTransform();
                move.BeginAnimation(TranslateTransform.YProperty, PorcelainMotion.Ease(4 * DisplayScale, 0, 120));
                _entrance = move;
            }
        }

        public AnnotationCanvas()
        {
            Background = Brushes.Transparent;
            ClipToBounds = true;
            Focusable = false;
            RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

            AnnotationPreferences.EnsureLoaded();
            _currentColor = AnnotationPreferences.Color;
            _currentThickness = AnnotationPreferences.Thickness;
            _currentFontSize = AnnotationPreferences.FontSize;
            _currentObfuscateMode = AnnotationPreferences.ObfuscateMode;
            _currentObfuscateShape = AnnotationPreferences.ObfuscateShape;
            _currentObfuscateStrength = ThicknessToObfuscateStrength(_currentThickness);
            _currentTextStyle = AnnotationPreferences.TextStyle;
        }

        private void PersistStylePreferences()
        {
            AnnotationPreferences.Save(
                _currentColor,
                _currentThickness,
                _currentFontSize,
                _currentObfuscateMode,
                _currentObfuscateShape,
                _currentTextStyle);
        }

        public BitmapSource SourceBitmap
        {
            get => _sourceBitmap;
            set
            {
                if (!ReferenceEquals(_sourceBitmap, value))
                {
                    _sourceBitmap = value;
                    _renderer.InvalidateCache();
                    InvalidateVisual();
                }
            }
        }

        public double DisplayScale { get; set; } = 1.0;

        public AnnotationToolKind ActiveTool
        {
            get => _activeTool;
            set
            {
                if (_activeTool != value)
                {
                    CommitInlineText();
                    _activeTool = value;
                    if (value != AnnotationToolKind.Select)
                    {
                        _selectedItem = null;
                    }
                    UpdateCursor(null);
                    InvalidateVisual();
                    StateChanged?.Invoke();
                }
            }
        }

        public Color CurrentColor
        {
            get => _currentColor;
            set
            {
                _currentColor = value;
                if (_selectedItem != null && _selectedItem.Kind != AnnotationToolKind.Obfuscate)
                {
                    _history.PushSnapshot(_items);
                    _selectedItem.StrokeColor = value;
                    InvalidateVisual();
                }
                if (_inlineTextBox != null && _inlineTextBox.Visibility == Visibility.Visible)
                {
                    ApplyInlineTextStyle();
                }
                PersistStylePreferences();
                StateChanged?.Invoke();
            }
        }

        public double CurrentThickness
        {
            get => _currentThickness;
            set
            {
                _currentThickness = value;
                if (_selectedItem != null)
                {
                    _history.PushSnapshot(_items);
                    if (_selectedItem.Kind == AnnotationToolKind.Obfuscate)
                    {
                        _selectedItem.ObfuscateStrength = ThicknessToObfuscateStrength(value);
                    }
                    else
                    {
                        _selectedItem.StrokeThickness = value;
                    }
                    InvalidateVisual();
                }
                _currentObfuscateStrength = ThicknessToObfuscateStrength(value);
                PersistStylePreferences();
                StateChanged?.Invoke();
            }
        }

        public double CurrentFontSize
        {
            get => _currentFontSize;
            set
            {
                _currentFontSize = value;
                if (_selectedItem != null && _selectedItem.Kind == AnnotationToolKind.Text)
                {
                    _history.PushSnapshot(_items);
                    _selectedItem.FontSize = value;
                    _selectedItem.MeasuredTextSize = AnnotationRenderer.MeasureTextSize(_selectedItem.Text, value);
                    InvalidateVisual();
                }
                if (_inlineTextBox != null && _inlineTextBox.Visibility == Visibility.Visible)
                {
                    ApplyInlineTextStyle();
                }
                PersistStylePreferences();
                StateChanged?.Invoke();
            }
        }

        public ObfuscateMode CurrentObfuscateMode
        {
            get => _currentObfuscateMode;
            set
            {
                _currentObfuscateMode = value;
                if (_selectedItem != null && _selectedItem.Kind == AnnotationToolKind.Obfuscate)
                {
                    _history.PushSnapshot(_items);
                    _selectedItem.ObfuscateStyle = value;
                    InvalidateVisual();
                }
                PersistStylePreferences();
                StateChanged?.Invoke();
            }
        }

        public ObfuscateShape CurrentObfuscateShape
        {
            get => _currentObfuscateShape;
            set
            {
                if (_currentObfuscateShape != value)
                {
                    _currentObfuscateShape = value;
                    UpdateCursor(_hoverPoint);
                    InvalidateVisual();
                    PersistStylePreferences();
                    StateChanged?.Invoke();
                }
            }
        }

        public TextBadgeStyle CurrentTextStyle
        {
            get => _currentTextStyle;
            set
            {
                _currentTextStyle = value;
                if (_selectedItem != null && _selectedItem.Kind == AnnotationToolKind.Text)
                {
                    _history.PushSnapshot(_items);
                    _selectedItem.TextStyle = value;
                    InvalidateVisual();
                }
                if (_inlineTextBox != null && _inlineTextBox.Visibility == Visibility.Visible)
                {
                    ApplyInlineTextStyle();
                }
                PersistStylePreferences();
                StateChanged?.Invoke();
            }
        }

        public int CurrentObfuscateStrength => _currentObfuscateStrength;

        public IReadOnlyList<AnnotationItem> Items => _items;
        public AnnotationItem SelectedItem => _selectedItem;
        public bool IsEditingText => _inlineTextBox != null && _inlineTextBox.Visibility == Visibility.Visible;
        public event Action<bool> InlineTextStateChanged;
        public bool CanUndo => _history.CanUndo;
        public bool CanRedo => _history.CanRedo;
        public bool HasAnnotations => _items.Count > 0;

        public void LoadItems(IEnumerable<AnnotationItem> items)
        {
            CancelInlineText();
            _items.Clear();
            if (items != null)
            {
                _items.AddRange(AnnotationItem.CloneList(items));
            }
            _selectedItem = null;
            _draftItem = null;
            _history.Clear();
            _renderer.InvalidateCache();
            InvalidateVisual();
            StateChanged?.Invoke();
        }

        public List<AnnotationItem> CloneItems()
        {
            CommitInlineText();
            return AnnotationItem.CloneList(_items);
        }

        internal System.Drawing.Bitmap MergeCopy(System.Drawing.Bitmap source) =>
            _renderer.MergeCopy(source, _items, _sourceBitmap);

        internal void MergeInto(System.Drawing.Bitmap crop, IReadOnlyList<AnnotationItem> items) =>
            _renderer.MergeInto(crop, items, _sourceBitmap);

        public void OffsetAll(double dx, double dy)
        {
            if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001) return;
            _history.Offset(dx, dy);
            foreach (var item in _items)
            {
                item.MoveBy(dx, dy);
            }
            _renderer.InvalidateCache();
            InvalidateVisual();
        }

        internal void RotateClockwise(int oldHeight, int oldWidth)
        {
            Point Rotate(Point p) => new Point(oldHeight - p.Y, p.X);

            void Transform(AnnotationItem item)
            {
                item.Start = Rotate(item.Start);
                item.End = Rotate(item.End);
                if (item.Points != null)
                    for (int i = 0; i < item.Points.Count; i++) item.Points[i] = Rotate(item.Points[i]);

                // Text stays upright. The rotated anchor is the top-right, not the top-left.
                if (item.Kind == AnnotationToolKind.Text)
                {
                    item.MeasuredTextSize = AnnotationRenderer.MeasureTextSize(item.Text, item.FontSize);
                    var bounds = item.GetBounds();
                    double x = Math.Max(0, Math.Min(oldHeight, item.Start.X) - bounds.Width);
                    double y = Math.Max(0, Math.Min(oldWidth - bounds.Height, item.Start.Y));
                    item.MoveBy(x - item.Start.X, y - item.Start.Y);
                }
            }

            _items.ForEach(Transform);
            _history.Transform(Transform);
            _selectedItem = null;
            _renderer.InvalidateCache();
            InvalidateVisual();
            StateChanged?.Invoke();
        }

        public void ClearAll()
        {
            _appearing = null;
            _entrance = null;
            CancelInlineText();
            _items.Clear();
            _selectedItem = null;
            _draftItem = null;
            _history.Clear();
            _renderer.InvalidateCache();
            InvalidateVisual();
            StateChanged?.Invoke();
        }

        public void ClearSelection()
        {
            CommitInlineText();
            if (_selectedItem != null)
            {
                _selectedItem = null;
                InvalidateVisual();
                StateChanged?.Invoke();
            }
        }

        public bool Undo()
        {
            if (IsEditingText)
            {
                CancelInlineText();
                return true;
            }

            var prev = _history.Undo(_items);
            if (prev == null) return false;
            _items.Clear();
            _items.AddRange(prev);
            _selectedItem = null;
            _renderer.InvalidateCache();
            InvalidateVisual();
            StateChanged?.Invoke();
            return true;
        }

        public bool Redo()
        {
            if (IsEditingText) return false;
            var next = _history.Redo(_items);
            if (next == null) return false;
            _items.Clear();
            _items.AddRange(next);
            _selectedItem = null;
            _renderer.InvalidateCache();
            InvalidateVisual();
            StateChanged?.Invoke();
            return true;
        }

        public bool DeleteSelected()
        {
            if (IsEditingText || _selectedItem == null) return false;
            _history.PushSnapshot(_items);
            _items.Remove(_selectedItem);
            _selectedItem = null;
            _renderer.InvalidateCache();
            InvalidateVisual();
            StateChanged?.Invoke();
            return true;
        }

        /// <summary>
        /// True when a point in local canvas coordinates hits any existing annotation or its handles.
        /// </summary>
        public bool HitTestAny(Point pt)
        {
            if (_selectedItem != null && HitTestHandle(_selectedItem, pt) >= 0)
            {
                return true;
            }
            return HitTestItem(pt) != null;
        }

        #region Mouse & Pointer Handling

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Point pt = e.GetPosition(this);

            if (IsEditingText)
            {
                CommitInlineText();
                e.Handled = true;
                return;
            }

            // Double-click on an existing Text annotation opens inline IME editor
            if (e.ClickCount == 2)
            {
                var hitText = HitTestItem(pt);
                if (hitText != null && hitText.Kind == AnnotationToolKind.Text)
                {
                    _selectedItem = hitText;
                    BeginInlineTextEdit(hitText, isNew: false);
                    e.Handled = true;
                    return;
                }
            }

            // 1. Check resize/endpoint handle on currently selected annotation first (even while a drawing tool is active!)
            if (_selectedItem != null)
            {
                int handleIdx = HitTestHandle(_selectedItem, pt);
                if (handleIdx >= 0)
                {
                    _dragMode = DragMode.ResizingHandle;
                    _activeHandleIndex = handleIdx;
                    _dragStartPoint = pt;
                    _lastDragPoint = pt;
                    _resizeStartBounds = _selectedItem.GetBounds();
                    _preDragSnapshot = AnnotationItem.CloneList(_items);
                    _dragMoved = false;
                    CaptureMouse();
                    e.Handled = true;
                    return;
                }
            }

            // 2. If Select mode: hit-test existing items to select & move
            if (_activeTool == AnnotationToolKind.Select)
            {
                var hit = HitTestItem(pt);
                if (hit != null)
                {
                    _selectedItem = hit;
                    SyncStyleFromSelected(hit);
                    _dragMode = DragMode.Moving;
                    _dragStartPoint = pt;
                    _lastDragPoint = pt;
                    _preDragSnapshot = AnnotationItem.CloneList(_items);
                    _dragMoved = false;
                    CaptureMouse();
                    InvalidateVisual();
                    StateChanged?.Invoke();
                    e.Handled = true;
                    return;
                }

                // Clicked empty space in Select mode -> deselect, let parent handle selection drag / double-click
                if (_selectedItem != null)
                {
                    _selectedItem = null;
                    InvalidateVisual();
                    StateChanged?.Invoke();
                }
                return;
            }

            // 3b. StepNumber tool (① ② ③): click existing badge to move it, or click empty space to stamp next sequential step
            if (_activeTool == AnnotationToolKind.StepNumber)
            {
                var existingStep = HitTestItem(pt);
                if (existingStep != null && existingStep.Kind == AnnotationToolKind.StepNumber)
                {
                    _selectedItem = existingStep;
                    SyncStyleFromSelected(existingStep);
                    _dragMode = DragMode.Moving;
                    _dragStartPoint = pt;
                    _lastDragPoint = pt;
                    _preDragSnapshot = AnnotationItem.CloneList(_items);
                    _dragMoved = false;
                    CaptureMouse();
                    InvalidateVisual();
                    StateChanged?.Invoke();
                }
                else
                {
                    int nextNum = ComputeNextStepNumber();
                    _history.PushSnapshot(_items);
                    var badge = new AnnotationItem
                    {
                        Kind = AnnotationToolKind.StepNumber,
                        Start = pt,
                        End = pt,
                        StrokeColor = _currentColor,
                        StrokeThickness = _currentThickness,
                        StepNumber = nextNum
                    };
                    _items.Add(badge);
                    ShowLabel(badge);
                    _selectedItem = badge;
                    _dragMode = DragMode.Moving;
                    _dragStartPoint = pt;
                    _lastDragPoint = pt;
                    _preDragSnapshot = null; // Already pushed before stamp
                    _dragMoved = false;
                    CaptureMouse();
                    InvalidateVisual();
                    StateChanged?.Invoke();
                }
                e.Handled = true;
                return;
            }

            // 3. Text tool: single-click existing text to select & move it; click empty space to insert new text
            //    (double-click existing text is handled above to reopen inline IME editing!)
            if (_activeTool == AnnotationToolKind.Text)
            {
                var existingText = HitTestItem(pt);
                if (existingText != null && existingText.Kind == AnnotationToolKind.Text)
                {
                    _selectedItem = existingText;
                    SyncStyleFromSelected(existingText);
                    _dragMode = DragMode.Moving;
                    _dragStartPoint = pt;
                    _lastDragPoint = pt;
                    _preDragSnapshot = AnnotationItem.CloneList(_items);
                    _dragMoved = false;
                    CaptureMouse();
                    InvalidateVisual();
                    StateChanged?.Invoke();
                }
                else
                {
                    var newText = new AnnotationItem
                    {
                        Kind = AnnotationToolKind.Text,
                        Start = pt,
                        End = pt,
                        StrokeColor = _currentColor,
                        FontSize = _currentFontSize,
                        TextStyle = _currentTextStyle,
                        Text = string.Empty
                    };
                    BeginInlineTextEdit(newText, isNew: true);
                }
                e.Handled = true;
                return;
            }

            // 4. If clicking body of the ALREADY-selected item right after drawing it (non-brush tools), allow immediate move
            bool isFreePaintTool = _activeTool == AnnotationToolKind.Freehand
                || (_activeTool == AnnotationToolKind.Obfuscate && _currentObfuscateShape == ObfuscateShape.Brush);
            if (!isFreePaintTool && _selectedItem != null && HitTestSpecificItem(_selectedItem, pt))
            {
                _dragMode = DragMode.Moving;
                _dragStartPoint = pt;
                _lastDragPoint = pt;
                _preDragSnapshot = AnnotationItem.CloneList(_items);
                _dragMoved = false;
                CaptureMouse();
                e.Handled = true;
                return;
            }

            // 5. Start creating a new vector annotation
            _selectedItem = null;
            _dragMode = DragMode.Creating;
            _dragStartPoint = pt;
            _lastDragPoint = pt;
            _dragMoved = false;
            _draftItem = new AnnotationItem
            {
                Kind = _activeTool,
                Start = pt,
                End = pt,
                StrokeColor = _currentColor,
                StrokeThickness = _currentThickness,
                ObfuscateStyle = _currentObfuscateMode,
                ObfuscateKind = _currentObfuscateShape,
                ObfuscateStrength = _currentObfuscateStrength
            };
            if (_activeTool == AnnotationToolKind.Freehand
                || (_activeTool == AnnotationToolKind.Obfuscate && _currentObfuscateShape == ObfuscateShape.Brush))
            {
                _draftItem.Points.Add(pt);
            }

            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point pt = ClampToCanvas(e.GetPosition(this));
            _hoverPoint = pt;

            if (_dragMode == DragMode.None)
            {
                UpdateCursor(pt);
                if (_activeTool == AnnotationToolKind.Obfuscate && _currentObfuscateShape == ObfuscateShape.Brush)
                {
                    InvalidateVisual();
                }
                return;
            }

            double dx = pt.X - _lastDragPoint.X;
            double dy = pt.Y - _lastDragPoint.Y;
            if ((pt - _dragStartPoint).Length > 2.0)
            {
                _dragMoved = true;
            }

            if (_dragMode == DragMode.Creating && _draftItem != null)
            {
                Point constrained = ApplyShiftConstraint(_draftItem.Kind, _draftItem.Start, pt);
                bool isBrush = _draftItem.Kind == AnnotationToolKind.Freehand
                    || (_draftItem.Kind == AnnotationToolKind.Obfuscate && _draftItem.ObfuscateKind == ObfuscateShape.Brush);
                if (isBrush)
                {
                    double minStep = _draftItem.Kind == AnnotationToolKind.Obfuscate ? 3.0 : 2.0;
                    if (_draftItem.Points.Count == 0 || (pt - _draftItem.Points[_draftItem.Points.Count - 1]).Length >= minStep)
                    {
                        _draftItem.Points.Add(pt);
                    }
                    _draftItem.End = pt;
                }
                else
                {
                    _draftItem.End = constrained;
                }
                InvalidateVisual();
            }
            else if (_dragMode == DragMode.Moving && _selectedItem != null)
            {
                _selectedItem.MoveBy(dx, dy);
                InvalidateVisual();
            }
            else if (_dragMode == DragMode.ResizingHandle && _selectedItem != null)
            {
                ResizeSelectedByHandle(_selectedItem, _activeHandleIndex, pt);
                InvalidateVisual();
            }

            _lastDragPoint = pt;
            e.Handled = true;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverPoint.HasValue)
            {
                _hoverPoint = null;
                if (_activeTool == AnnotationToolKind.Obfuscate && _currentObfuscateShape == ObfuscateShape.Brush)
                {
                    InvalidateVisual();
                }
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_dragMode == DragMode.None)
            {
                return;
            }

            ReleaseMouseCapture();
            var mode = _dragMode;
            _dragMode = DragMode.None;
            _activeHandleIndex = -1;

            if (mode == DragMode.Creating && _draftItem != null)
            {
                var finished = _draftItem;
                _draftItem = null;

                bool isBrushObfuscate = finished.Kind == AnnotationToolKind.Obfuscate && finished.ObfuscateKind == ObfuscateShape.Brush;
                bool valid = isBrushObfuscate
                    ? finished.Points.Count >= 1
                    : (finished.Kind == AnnotationToolKind.Freehand
                        ? finished.Points.Count >= 2
                        : (finished.End - finished.Start).Length >= 4.0);

                if (valid)
                {
                    _history.PushSnapshot(_items);
                    _items.Add(finished);
                    // Keep geometric shapes selected for instant handle tweaking; freehand brush strokes stay unselected so multi-stroke painting is effortless
                    _selectedItem = (isBrushObfuscate || finished.Kind == AnnotationToolKind.Freehand) ? null : finished;
                    StateChanged?.Invoke();
                }
                InvalidateVisual();
            }
            else if ((mode == DragMode.Moving || mode == DragMode.ResizingHandle) && _dragMoved && _preDragSnapshot != null)
            {
                _history.PushSnapshot(_preDragSnapshot);
                _preDragSnapshot = null;
                StateChanged?.Invoke();
            }
            else
            {
                _preDragSnapshot = null;
            }

            e.Handled = true;
        }

        #endregion

        #region Inline Chinese IME Text Editing

        private void BeginInlineTextEdit(AnnotationItem item, bool isNew)
        {
            CommitInlineText();
            _preTextEditSnapshot = AnnotationItem.CloneList(_items);
            _originalEditingTextClone = isNew ? null : item.Clone();
            _editingTextItem = item;
            _editingNewText = isNew;

            if (_inlineTextBox == null)
            {
                _inlineTextBox = new TextBox
                {
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.NoWrap,
                    MinWidth = 72,
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)),
                    CaretBrush = Brushes.White,
                    FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"),
                    FontWeight = FontWeights.SemiBold
                };
                TextOptions.SetTextFormattingMode(_inlineTextBox, TextFormattingMode.Ideal);
                TextOptions.SetTextRenderingMode(_inlineTextBox, TextRenderingMode.Grayscale);
                InputMethod.SetIsInputMethodEnabled(_inlineTextBox, true);
                InputMethod.SetPreferredImeState(_inlineTextBox, InputMethodState.DoNotCare);
                _inlineTextBox.PreviewKeyDown += InlineTextBox_PreviewKeyDown;
                Children.Add(_inlineTextBox);
            }

            _inlineTextBox.Text = item.Text ?? string.Empty;
            ApplyInlineTextStyle();

            double x = Math.Max(2, Math.Min(Math.Max(2, ActualWidth - 90), item.Start.X));
            double y = Math.Max(2, Math.Min(Math.Max(2, ActualHeight - 36), item.Start.Y));
            SetLeft(_inlineTextBox, x);
            SetTop(_inlineTextBox, y);
            _inlineTextBox.Visibility = Visibility.Visible;
            PorcelainMotion.Reveal(_inlineTextBox, 90, .68);

            // Hide existing item while being edited so text doesn't double-render
            if (!isNew)
            {
                _items.Remove(item);
                InvalidateVisual();
            }

            InlineTextStateChanged?.Invoke(true);
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                _inlineTextBox.Focus();
                _inlineTextBox.CaretIndex = _inlineTextBox.Text.Length;
            }), System.Windows.Threading.DispatcherPriority.Input);
            StateChanged?.Invoke();
        }

        private void ApplyInlineTextStyle()
        {
            if (_inlineTextBox == null || _editingTextItem == null) return;
            _editingTextItem.StrokeColor = _currentColor;
            _editingTextItem.FontSize = _currentFontSize;
            _editingTextItem.TextStyle = _currentTextStyle;

            _inlineTextBox.FontSize = Math.Max(11.0, _currentFontSize);
            if (_currentTextStyle == TextBadgeStyle.Pill)
            {
                _inlineTextBox.Background = new SolidColorBrush(_currentColor);
                double lum = (0.2126 * _currentColor.R + 0.7152 * _currentColor.G + 0.0722 * _currentColor.B) / 255.0;
                var fg = lum > 0.45 ? new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x16)) : Brushes.White;
                _inlineTextBox.Foreground = fg;
                _inlineTextBox.CaretBrush = fg;
            }
            else
            {
                _inlineTextBox.Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x12, 0x12, 0x16));
                _inlineTextBox.Foreground = new SolidColorBrush(_currentColor);
                _inlineTextBox.CaretBrush = new SolidColorBrush(_currentColor);
            }
        }

        private void InlineTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelInlineText();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                CommitInlineText();
                e.Handled = true;
            }
        }

        public void CommitInlineText()
        {
            if (!IsEditingText || _editingTextItem == null) return;

            string text = (_inlineTextBox.Text ?? string.Empty).TrimEnd('\r', '\n');
            _inlineTextBox.Visibility = Visibility.Collapsed;

            var item = _editingTextItem;
            var snapshot = _preTextEditSnapshot;
            bool wasNew = _editingNewText;
            _editingTextItem = null;
            _originalEditingTextClone = null;
            _preTextEditSnapshot = null;

            if (!string.IsNullOrWhiteSpace(text))
            {
                _history.PushSnapshot(snapshot ?? _items);
                item.Text = text;
                item.Start = new Point(GetLeft(_inlineTextBox), GetTop(_inlineTextBox));
                item.MeasuredTextSize = AnnotationRenderer.MeasureTextSize(text, item.FontSize);
                _items.Add(item);
                ShowLabel(item);
                _selectedItem = item;
            }
            else if (!wasNew)
            {
                // Cleared existing text -> delete it with full Undo support
                _history.PushSnapshot(snapshot ?? _items);
                _selectedItem = null;
            }

            InlineTextStateChanged?.Invoke(false);
            RestoreOwnerWindowKeyboardFocus();
            InvalidateVisual();
            StateChanged?.Invoke();
        }

        public void CancelInlineText()
        {
            if (!IsEditingText || _editingTextItem == null) return;

            _inlineTextBox.Visibility = Visibility.Collapsed;
            var original = _originalEditingTextClone ?? _editingTextItem;
            bool wasNew = _editingNewText;
            _editingTextItem = null;
            _originalEditingTextClone = null;
            _preTextEditSnapshot = null;

            if (!wasNew && !string.IsNullOrWhiteSpace(original.Text))
            {
                _items.Add(original);
                _selectedItem = original;
            }

            InlineTextStateChanged?.Invoke(false);
            RestoreOwnerWindowKeyboardFocus();
            InvalidateVisual();
            StateChanged?.Invoke();
        }

        private void RestoreOwnerWindowKeyboardFocus()
        {
            var ownerWin = Window.GetWindow(this);
            if (ownerWin != null && ownerWin.IsActive)
            {
                Keyboard.Focus(ownerWin);
            }
        }

        #endregion

        #region Hit-Testing, Handles & Rendering

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            // Transparent fill so mouse hit-testing works across the entire canvas when a drawing tool is active
            if (_activeTool != AnnotationToolKind.Select)
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            }
            _renderer.Render(dc, _sourceBitmap, _items, _draftItem, _selectedItem, showSelectionChrome: true, handleScale: DisplayScale,
                appearing: _appearing, entrance: _entrance);

            // Subtle crisp brush-size indicator ring when hovering with Mosaic / Blur brush
            if (_activeTool == AnnotationToolKind.Obfuscate
                && _currentObfuscateShape == ObfuscateShape.Brush
                && _hoverPoint.HasValue
                && _dragMode != DragMode.Moving)
            {
                double r = AnnotationItem.BrushWidth(_currentObfuscateStrength) * 0.5;
                double invScale = 1.0 / Math.Max(0.25, DisplayScale);
                if (Math.Abs(invScale - 1.0) < 0.05)
                {
                    dc.DrawEllipse(null, BrushPreviewOuterPen, _hoverPoint.Value, r, r);
                    dc.DrawEllipse(null, BrushPreviewInnerPen, _hoverPoint.Value, r, r);
                    dc.DrawEllipse(Brushes.White, null, _hoverPoint.Value, 1.3, 1.3);
                }
                else
                {
                    var outerPen = new Pen(BrushPreviewOuterPen.Brush, 2.0 * invScale);
                    var innerPen = new Pen(BrushPreviewInnerPen.Brush, 1.2 * invScale);
                    dc.DrawEllipse(null, outerPen, _hoverPoint.Value, r, r);
                    dc.DrawEllipse(null, innerPen, _hoverPoint.Value, r, r);
                    dc.DrawEllipse(Brushes.White, null, _hoverPoint.Value, 1.3 * invScale, 1.3 * invScale);
                }
            }
        }

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            if (IsEditingText || (_selectedItem != null && _selectedItem.Kind == AnnotationToolKind.Text))
            {
                double delta = e.Delta > 0 ? 2.0 : -2.0;
                double cur = IsEditingText ? _currentFontSize : _selectedItem.FontSize;
                double next = Math.Max(12.0, Math.Min(72.0, cur + delta));
                if (Math.Abs(next - cur) > 0.1)
                {
                    CurrentFontSize = next;
                }
                e.Handled = true;
            }
        }

        private int ComputeNextStepNumber()
        {
            int max = 0;
            foreach (var item in _items)
            {
                if (item.Kind == AnnotationToolKind.StepNumber && item.StepNumber > max)
                {
                    max = item.StepNumber;
                }
            }
            return max + 1;
        }

        private AnnotationItem HitTestItem(Point pt)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (HitTestSpecificItem(_items[i], pt))
                {
                    return _items[i];
                }
            }
            return null;
        }

        private static bool HitTestSpecificItem(AnnotationItem item, Point pt)
        {
            double tol = Math.Max(7.0, item.StrokeThickness + 4.0);
            switch (item.Kind)
            {
                case AnnotationToolKind.Line:
                case AnnotationToolKind.Arrow:
                    return DistanceToSegment(pt, item.Start, item.End) <= tol + 3.0;

                case AnnotationToolKind.Freehand:
                    if (item.Points == null || item.Points.Count < 2) return false;
                    for (int i = 0; i < item.Points.Count - 1; i++)
                    {
                        if (DistanceToSegment(pt, item.Points[i], item.Points[i + 1]) <= tol)
                        {
                            return true;
                        }
                    }
                    return false;

                case AnnotationToolKind.Obfuscate:
                    if (item.ObfuscateKind == ObfuscateShape.Brush)
                    {
                        if (item.Points == null || item.Points.Count == 0) return false;
                        double radius = item.GetObfuscateBrushWidth() * 0.5 + 4.0;
                        if (item.Points.Count == 1)
                        {
                            return (pt - item.Points[0]).Length <= radius;
                        }
                        for (int i = 0; i < item.Points.Count - 1; i++)
                        {
                            if (DistanceToSegment(pt, item.Points[i], item.Points[i + 1]) <= radius)
                            {
                                return true;
                            }
                        }
                        return false;
                    }
                    return item.GetBounds().Contains(pt);

                case AnnotationToolKind.Text:
                    var tb = item.GetBounds();
                    tb.Inflate(4.0, 4.0);
                    return tb.Contains(pt);

                case AnnotationToolKind.StepNumber:
                    return (pt - item.Start).Length <= item.GetStepBadgeRadius() + 4.0;

                case AnnotationToolKind.Rectangle:
                    var rb = item.GetBounds();
                    var outer = new Rect(rb.X - tol, rb.Y - tol, rb.Width + tol * 2, rb.Height + tol * 2);
                    if (!outer.Contains(pt)) return false;
                    if (rb.Width <= tol * 2 || rb.Height <= tol * 2) return true;
                    var inner = new Rect(rb.X + tol, rb.Y + tol, rb.Width - tol * 2, rb.Height - tol * 2);
                    return !inner.Contains(pt);

                case AnnotationToolKind.Ellipse:
                    var eb = item.GetBounds();
                    double rx = eb.Width / 2.0;
                    double ry = eb.Height / 2.0;
                    if (rx < 1 || ry < 1) return false;
                    double nx = (pt.X - (eb.X + rx)) / rx;
                    double ny = (pt.Y - (eb.Y + ry)) / ry;
                    double dist = Math.Sqrt(nx * nx + ny * ny);
                    double relTol = tol / Math.Max(1.0, Math.Min(rx, ry));
                    return Math.Abs(dist - 1.0) <= Math.Max(0.18, relTol);

                default:
                    return false;
            }
        }

        private int HitTestHandle(AnnotationItem item, Point pt)
        {
            double r = 9.0 / Math.Max(0.25, DisplayScale);
            if (item.Kind == AnnotationToolKind.Arrow || item.Kind == AnnotationToolKind.Line)
            {
                if ((pt - item.Start).Length <= r) return 0;
                if ((pt - item.End).Length <= r) return 1;
                return -1;
            }

            if (item.Kind == AnnotationToolKind.Rectangle
                || item.Kind == AnnotationToolKind.Ellipse
                || (item.Kind == AnnotationToolKind.Obfuscate && item.ObfuscateKind == ObfuscateShape.Rectangle))
            {
                var handles = AnnotationRenderer.GetEightHandles(item.GetBounds());
                for (int i = 0; i < handles.Length; i++)
                {
                    if ((pt - handles[i]).Length <= r)
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private void ResizeSelectedByHandle(AnnotationItem item, int handleIdx, Point pt)
        {
            if (item.Kind == AnnotationToolKind.Arrow || item.Kind == AnnotationToolKind.Line)
            {
                if (handleIdx == 0) item.Start = pt;
                else if (handleIdx == 1) item.End = pt;
                return;
            }

            double left = _resizeStartBounds.Left;
            double top = _resizeStartBounds.Top;
            double right = _resizeStartBounds.Right;
            double bottom = _resizeStartBounds.Bottom;

            switch (handleIdx)
            {
                case 0: left = pt.X; top = pt.Y; break;
                case 1: top = pt.Y; break;
                case 2: right = pt.X; top = pt.Y; break;
                case 3: right = pt.X; break;
                case 4: right = pt.X; bottom = pt.Y; break;
                case 5: bottom = pt.Y; break;
                case 6: left = pt.X; bottom = pt.Y; break;
                case 7: left = pt.X; break;
            }

            item.Start = new Point(Math.Min(left, right), Math.Min(top, bottom));
            item.End = new Point(Math.Max(left, right), Math.Max(top, bottom));
        }

        private void UpdateCursor(Point? pt)
        {
            if (pt.HasValue && _selectedItem != null)
            {
                int h = HitTestHandle(_selectedItem, pt.Value);
                if (h >= 0)
                {
                    if (_selectedItem.Kind == AnnotationToolKind.Arrow || _selectedItem.Kind == AnnotationToolKind.Line)
                    {
                        Cursor = Cursors.Cross;
                        return;
                    }
                    Cursor = h switch
                    {
                        0 or 4 => Cursors.SizeNWSE,
                        2 or 6 => Cursors.SizeNESW,
                        1 or 5 => Cursors.SizeNS,
                        _ => Cursors.SizeWE
                    };
                    return;
                }
                if (HitTestSpecificItem(_selectedItem, pt.Value))
                {
                    Cursor = Cursors.SizeAll;
                    return;
                }
            }

            if (_activeTool == AnnotationToolKind.Select)
            {
                Cursor = pt.HasValue && HitTestItem(pt.Value) != null ? Cursors.SizeAll : Cursors.Arrow;
            }
            else if (_activeTool == AnnotationToolKind.Text)
            {
                var hit = pt.HasValue ? HitTestItem(pt.Value) : null;
                Cursor = hit != null && hit.Kind == AnnotationToolKind.Text ? Cursors.SizeAll : Cursors.IBeam;
            }
            else if (_activeTool == AnnotationToolKind.Obfuscate && _currentObfuscateShape == ObfuscateShape.Brush)
            {
                Cursor = Cursors.None;
            }
            else
            {
                Cursor = Cursors.Cross;
            }
        }

        private void SyncStyleFromSelected(AnnotationItem item)
        {
            if (item == null) return;
            if (item.Kind != AnnotationToolKind.Obfuscate)
            {
                _currentColor = item.StrokeColor;
            }
            if (item.Kind == AnnotationToolKind.Text)
            {
                _currentFontSize = item.FontSize;
                _currentTextStyle = item.TextStyle;
            }
            else if (item.Kind == AnnotationToolKind.Obfuscate)
            {
                _currentObfuscateMode = item.ObfuscateStyle;
                _currentObfuscateShape = item.ObfuscateKind;
                _currentObfuscateStrength = item.ObfuscateStrength;
            }
            else
            {
                _currentThickness = item.StrokeThickness;
            }
        }

        private Point ClampToCanvas(Point pt)
        {
            double w = ActualWidth > 0 ? ActualWidth : double.MaxValue;
            double h = ActualHeight > 0 ? ActualHeight : double.MaxValue;
            return new Point(Math.Max(0, Math.Min(w, pt.X)), Math.Max(0, Math.Min(h, pt.Y)));
        }

        private static Point ApplyShiftConstraint(AnnotationToolKind kind, Point start, Point current)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                return current;
            }

            double dx = current.X - start.X;
            double dy = current.Y - start.Y;

            if (kind == AnnotationToolKind.Rectangle || kind == AnnotationToolKind.Ellipse)
            {
                double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                return new Point(start.X + Math.Sign(dx == 0 ? 1 : dx) * side, start.Y + Math.Sign(dy == 0 ? 1 : dy) * side);
            }

            if (kind == AnnotationToolKind.Line || kind == AnnotationToolKind.Arrow)
            {
                double angle = Math.Atan2(dy, dx);
                double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
                double len = Math.Sqrt(dx * dx + dy * dy);
                return new Point(start.X + Math.Cos(snapped) * len, start.Y + Math.Sin(snapped) * len);
            }

            return current;
        }

        private static double DistanceToSegment(Point p, Point a, Point b)
        {
            Vector ab = b - a;
            double lenSq = ab.LengthSquared;
            if (lenSq < 1e-6) return (p - a).Length;
            double t = Math.Max(0.0, Math.Min(1.0, ((p - a) * ab) / lenSq));
            Point proj = a + ab * t;
            return (p - proj).Length;
        }

        private static int ThicknessToObfuscateStrength(double thickness)
        {
            if (thickness <= 2.5) return 8;
            if (thickness <= 5.0) return 13;
            return 20;
        }

        #endregion
    }
}
