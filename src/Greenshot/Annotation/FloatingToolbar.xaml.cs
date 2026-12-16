using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Greenshot.Styles;

namespace Greenshot.Annotation
{
    /// <summary>
    /// The same tools and output commands run on a capture canvas or in independent pin windows.
    /// </summary>
    public partial class FloatingToolbar : UserControl
    {
        private static readonly double[] StrokePresetValues = { 2.0, 3.5, 6.5 };
        private static readonly double[] FontPresetValues = { 16.0, 22.0, 30.0 };

        private readonly Dictionary<AnnotationToolKind, Button> _toolButtons;
        private readonly Button[] _swatchButtons;
        private AnnotationCanvas _canvas;
        private bool _optionsRequested;
        private AnnotationItem _inspectedItem;
        private AnnotationToolKind _lastEffectiveKind = AnnotationToolKind.Select;

        public event Action CopyRequested;
        public event Action CopyPinRequested;
        public event Action SaveRequested;
        public event Action PinRequested;
        public event Action OcrRequested;
        public event Action CancelRequested;
        public event Action LayoutMetricsChanged;

        public FloatingToolbar()
        {
            InitializeComponent();

            _toolButtons = new Dictionary<AnnotationToolKind, Button>
            {
                [AnnotationToolKind.Rectangle] = BtnRect,
                [AnnotationToolKind.Ellipse] = BtnEllipse,
                [AnnotationToolKind.Arrow] = BtnArrow,
                [AnnotationToolKind.Line] = BtnLine,
                [AnnotationToolKind.Freehand] = BtnFreehand,
                [AnnotationToolKind.Obfuscate] = BtnObfuscate,
                [AnnotationToolKind.Text] = BtnText,
                [AnnotationToolKind.StepNumber] = BtnStep
            };

            _swatchButtons = new[]
            {
                SwatchRed,
                SwatchOrange,
                SwatchYellow,
                SwatchGreen,
                SwatchBlue,
                SwatchWhite,
                SwatchDark
            };

            // Swallow clicks on container gaps so CaptureWindow underneath never starts drags/cancels
            MouseLeftButtonDown += (s, e) => e.Handled = true;
            MouseLeftButtonUp += (s, e) => e.Handled = true;
            MouseRightButtonDown += (s, e) => e.Handled = true;
            MouseRightButtonUp += (s, e) => e.Handled = true;
            MouseDoubleClick += (s, e) => e.Handled = true;

            RefreshUiState();
        }

        public bool ShowPinButton
        {
            get => BtnPin.Visibility == Visibility.Visible;
            set
            {
                BtnPin.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                CopyGlyph.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                BtnPinCopy.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
                if (!value)
                {
                    BtnOcr.ToolTip = "识别文字 (T)";
                    BtnCopy.ToolTip = "完成标注 (Space / Enter)";
                    BtnCancel.ToolTip = "退出标注 (Esc)";
                }
                else
                {
                    BtnOcr.ToolTip = "识别文字 (T)　直接复制文字 (Ctrl+T)";
                    BtnCopy.ToolTip = "复制到剪贴板 (Enter / 双击)";
                    BtnCancel.ToolTip = "取消 (Esc)";
                }
            }
        }

        public string ConfirmLabel
        {
            get => CopyButtonLabel.Text;
            set => CopyButtonLabel.Text = string.IsNullOrEmpty(value) ? "复制" : value;
        }

        internal ToolbarLayout GetLayout(Rect selection, Size monitor)
        {
            var layout = ToolbarLayout.Place(selection, monitor, _lastEffectiveKind);
            CommandStrip.Tag = layout.Compact ? "Compact" : null;
            CommandBar.Width = layout.Bar.Width;
            CommandBar.Height = layout.Bar.Height;
            PropertyCapsule.Width = layout.Options.Width;
            return layout;
        }

        internal ToolbarLayout ArrangeForCapture(Rect selection, Size monitor)
        {
            var layout = GetLayout(selection, monitor);
            Width = monitor.Width;
            Height = monitor.Height;
            Position(CommandBar, layout.Bar);
            Position(PropertyCapsule, layout.Options);
            return layout;
        }

        private static void Position(FrameworkElement element, Rect bounds)
        {
            Canvas.SetLeft(element, bounds.Left);
            Canvas.SetTop(element, bounds.Top);
        }

        // Each part has its own small layered HWND on pins. A desktop-sized transparent
        // window would waste a full-size backing surface and interfere with hit testing.
        internal void DetachForPin()
        {
            Panels.Children.Clear();
            ShowPinButton = false;
            ConfirmLabel = "完成";
        }

        public void PlayRevealAnimation()
        {
            PorcelainMotion.Reveal(CommandBar);
        }

        private void OnPinCopyClick(object sender, RoutedEventArgs e) => CopyPinRequested?.Invoke();

        internal bool CloseOptions()
        {
            if (!_optionsRequested) return false;
            _optionsRequested = false;
            PropertyCapsule.Visibility = Visibility.Collapsed;
            LayoutMetricsChanged?.Invoke();
            return true;
        }

        // A single click selects the tool. A repeat click, its number key or a right click
        // exposes the settings for that tool without clearing a selected annotation.
        internal void ChooseTool(AnnotationToolKind kind, bool showOptions = false)
        {
            if (_canvas == null || kind == AnnotationToolKind.Select) return;
            bool same = _lastEffectiveKind == kind;
            if (!same) _canvas.ActiveTool = kind;
            _optionsRequested = showOptions || same && !_optionsRequested;
            RefreshUiState();
        }

        public void AttachCanvas(AnnotationCanvas canvas)
        {
            DetachCanvas();
            _canvas = canvas;
            if (_canvas != null)
            {
                _canvas.StateChanged += OnCanvasStateChanged;
                _canvas.PreviewMouseLeftButtonDown += OnCanvasPress;
            }
            RefreshUiState();
        }

        public void DetachCanvas()
        {
            if (_canvas != null)
            {
                _canvas.StateChanged -= OnCanvasStateChanged;
                _canvas.PreviewMouseLeftButtonDown -= OnCanvasPress;
                _canvas = null;
                _inspectedItem = null;
                _optionsRequested = false;
            }
        }

        private void OnCanvasPress(object sender, MouseButtonEventArgs e)
        {
            if (_canvas.ActiveTool != AnnotationToolKind.Select) CloseOptions();
        }

        private void OnCanvasStateChanged()
        {
            RefreshUiState();
        }

        public void RefreshUiState()
        {
            var activeTool = _canvas?.ActiveTool ?? AnnotationToolKind.Select;
            var selectedItem = _canvas?.SelectedItem;

            var inspected = activeTool == AnnotationToolKind.Select ? selectedItem : null;
            var effectiveKind = inspected?.Kind ?? activeTool;
            var kindChanged = effectiveKind != _lastEffectiveKind;
            _toolButtons.TryGetValue(_lastEffectiveKind, out var previous);
            if (kindChanged || !ReferenceEquals(inspected, _inspectedItem))
            {
                _optionsRequested = inspected != null;
                _lastEffectiveKind = effectiveKind;
                _inspectedItem = inspected;
            }

            foreach (var kv in _toolButtons)
            {
                string state = kv.Key == effectiveKind ? "Active" : null;
                if (Equals(kv.Value.Tag, state)) continue;
                kv.Value.Tag = state;
                if (state == null) continue;
                PorcelainMotion.Reveal(kv.Value, 80, .72);
                if (previous != null && previous.IsLoaded && kv.Value.IsLoaded &&
                    kv.Value.Template?.FindName("Marker", kv.Value) is FrameworkElement marker)
                {
                    var offset = previous.TranslatePoint(new Point(), kv.Value);
                    PorcelainMotion.Slide(marker, offset.X, 0, 135);
                }
            }

            BtnUndo.IsEnabled = _canvas?.CanUndo == true || _canvas?.IsEditingText == true;
            BtnRedo.IsEnabled = _canvas?.CanRedo == true;

            bool shouldShowProps = _optionsRequested && effectiveKind != AnnotationToolKind.Select;
            bool prevVisible = PropertyCapsule.Visibility == Visibility.Visible;
            PropertyCapsule.Visibility = shouldShowProps ? Visibility.Visible : Visibility.Collapsed;
            if (shouldShowProps && (!prevVisible || kindChanged)) PorcelainMotion.Reveal(PropertyCapsule, 90);

            if (shouldShowProps && _canvas != null)
            {
                bool isObfuscate = effectiveKind == AnnotationToolKind.Obfuscate;
                bool isText = effectiveKind == AnnotationToolKind.Text;

                ObfuscateModePanel.Visibility = isObfuscate ? Visibility.Visible : Visibility.Collapsed;
                TextStylePanel.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
                ColorSwatchPanel.Visibility = isObfuscate ? Visibility.Collapsed : Visibility.Visible;

                int sizeIdx;
                if (isText)
                {
                    double fs = selectedItem != null && selectedItem.Kind == AnnotationToolKind.Text ? selectedItem.FontSize : _canvas.CurrentFontSize;
                    sizeIdx = NearestIndex(FontPresetValues, fs);
                }
                else if (isObfuscate)
                {
                    int str = selectedItem != null && selectedItem.Kind == AnnotationToolKind.Obfuscate
                        ? selectedItem.ObfuscateStrength
                        : _canvas.CurrentObfuscateStrength;
                    sizeIdx = str <= 10 ? 0 : (str <= 16 ? 1 : 2);
                }
                else
                {
                    double st = selectedItem != null
                        ? selectedItem.StrokeThickness
                        : _canvas.CurrentThickness;
                    sizeIdx = NearestIndex(StrokePresetValues, st);
                }

                BtnSizeSmall.Tag = sizeIdx == 0 ? "Active" : null;
                BtnSizeMedium.Tag = sizeIdx == 1 ? "Active" : null;
                BtnSizeLarge.Tag = sizeIdx == 2 ? "Active" : null;

                if (isObfuscate)
                {
                    var mode = selectedItem != null && selectedItem.Kind == AnnotationToolKind.Obfuscate
                        ? selectedItem.ObfuscateStyle
                        : _canvas.CurrentObfuscateMode;
                    BtnModeMosaic.Tag = mode == ObfuscateMode.Mosaic ? "Active" : null;
                    BtnModeBlur.Tag = mode == ObfuscateMode.Blur ? "Active" : null;

                    var shape = selectedItem != null && selectedItem.Kind == AnnotationToolKind.Obfuscate
                        ? selectedItem.ObfuscateKind
                        : _canvas.CurrentObfuscateShape;
                    BtnShapeBrush.Tag = shape == ObfuscateShape.Brush ? "Active" : null;
                    BtnShapeRect.Tag = shape == ObfuscateShape.Rectangle ? "Active" : null;
                }

                if (isText)
                {
                    var ts = selectedItem != null && selectedItem.Kind == AnnotationToolKind.Text
                        ? selectedItem.TextStyle
                        : _canvas.CurrentTextStyle;
                    BtnTextPlain.Tag = ts == TextBadgeStyle.Plain ? "Active" : null;
                    BtnTextOutlined.Tag = ts == TextBadgeStyle.Outlined ? "Active" : null;
                    BtnTextPill.Tag = ts == TextBadgeStyle.Pill ? "Active" : null;
                }

                if (!isObfuscate)
                {
                    Color activeColor = selectedItem != null && selectedItem.Kind != AnnotationToolKind.Obfuscate
                        ? selectedItem.StrokeColor
                        : _canvas.CurrentColor;
                    foreach (var swatch in _swatchButtons)
                    {
                        swatch.Tag = ((SolidColorBrush)swatch.Background).Color == activeColor ? "Active" : null;
                    }
                }
            }

            if (prevVisible != shouldShowProps || (shouldShowProps && kindChanged))
            {
                LayoutMetricsChanged?.Invoke();
            }
        }

        private static int NearestIndex(double[] values, double target)
        {
            int bestIdx = 1;
            double bestDist = double.MaxValue;
            for (int i = 0; i < values.Length; i++)
            {
                double d = Math.Abs(values[i] - target);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        private void OnToolClick(object sender, RoutedEventArgs e) => ChooseButton(sender, false);

        private void OnToolRightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ChooseButton(sender, true);
        }

        private void ChooseButton(object sender, bool showOptions)
        {
            foreach (var pair in _toolButtons)
            {
                if (!ReferenceEquals(sender, pair.Value)) continue;
                ChooseTool(pair.Key, showOptions);
                return;
            }
        }

        private void OnSizeSmallClick(object sender, RoutedEventArgs e) => ApplySizePreset(0);
        private void OnSizeMediumClick(object sender, RoutedEventArgs e) => ApplySizePreset(1);
        private void OnSizeLargeClick(object sender, RoutedEventArgs e) => ApplySizePreset(2);

        private void ApplySizePreset(int index)
        {
            if (_canvas == null || index < 0 || index >= StrokePresetValues.Length) return;
            var effective = _canvas.ActiveTool != AnnotationToolKind.Select
                ? _canvas.ActiveTool
                : (_canvas.SelectedItem?.Kind ?? AnnotationToolKind.Select);

            if (effective == AnnotationToolKind.Text)
            {
                _canvas.CurrentFontSize = FontPresetValues[index];
            }
            else
            {
                _canvas.CurrentThickness = StrokePresetValues[index];
            }
        }

        private void OnModeMosaicClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null) _canvas.CurrentObfuscateMode = ObfuscateMode.Mosaic;
        }

        private void OnModeBlurClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null) _canvas.CurrentObfuscateMode = ObfuscateMode.Blur;
        }

        private void OnShapeBrushClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null) _canvas.CurrentObfuscateShape = ObfuscateShape.Brush;
        }

        private void OnShapeRectClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null) _canvas.CurrentObfuscateShape = ObfuscateShape.Rectangle;
        }

        private void OnTextPlainClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null) _canvas.CurrentTextStyle = TextBadgeStyle.Plain;
        }

        private void OnTextOutlinedClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null) _canvas.CurrentTextStyle = TextBadgeStyle.Outlined;
        }

        private void OnTextPillClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null) _canvas.CurrentTextStyle = TextBadgeStyle.Pill;
        }

        private void OnColorClick(object sender, RoutedEventArgs e)
        {
            if (_canvas != null && sender is Button { Background: SolidColorBrush brush })
                _canvas.CurrentColor = brush.Color;
        }

        private void OnUndoClick(object sender, RoutedEventArgs e) => _canvas?.Undo();
        private void OnRedoClick(object sender, RoutedEventArgs e) => _canvas?.Redo();
        private void OnOcrClick(object sender, RoutedEventArgs e) => OcrRequested?.Invoke();
        private void OnPinClick(object sender, RoutedEventArgs e) => PinRequested?.Invoke();
        private void OnSaveClick(object sender, RoutedEventArgs e) => SaveRequested?.Invoke();
        private void OnCancelClick(object sender, RoutedEventArgs e) => CancelRequested?.Invoke();
        private void OnCopyClick(object sender, RoutedEventArgs e) => CopyRequested?.Invoke();
    }
}
