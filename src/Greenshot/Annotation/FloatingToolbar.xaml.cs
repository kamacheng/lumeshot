using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Greenshot.Annotation
{
    /// <summary>
    /// Shared Plain Frame monochrome frosted-glass floating annotation toolbar.
    /// Uses dedicated sibling shadow + frosted-glass backdrop layers so all foreground vector icons and text render at 100% native vector clarity.
    /// </summary>
    public partial class FloatingToolbar : UserControl
    {
        private static readonly double[] StrokePresetValues = { 2.0, 3.5, 6.5 };
        private static readonly double[] FontPresetValues = { 16.0, 22.0, 30.0 };

        private static readonly Color[] SwatchColors =
        {
            Color.FromRgb(0xFF, 0x3B, 0x30),
            Color.FromRgb(0xFF, 0x95, 0x00),
            Color.FromRgb(0xFF, 0xCC, 0x00),
            Color.FromRgb(0x34, 0xC7, 0x59),
            Color.FromRgb(0x0A, 0x84, 0xFF),
            Color.FromRgb(0xFF, 0xFF, 0xFF),
            Color.FromRgb(0x14, 0x14, 0x18)
        };

        private readonly Dictionary<AnnotationToolKind, Button> _toolButtons;
        private readonly Button[] _swatchButtons;
        private AnnotationCanvas _canvas;
        private bool _expandUpward;
        private AnnotationToolKind _lastEffectiveKind = AnnotationToolKind.Select;

        public event Action CopyRequested;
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

            // Exact 0px sharp rectangular clipping for edge-to-edge frosted glass blur layers
            MainGlassClip.SizeChanged += (s, e) => UpdateRoundedClip(MainGlassClip, e.NewSize, 0.0);
            PropGlassClip.SizeChanged += (s, e) => UpdateRoundedClip(PropGlassClip, e.NewSize, 0.0);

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
                if (!value)
                {
                    BtnCopy.ToolTip = "完成标注 (Space / Enter)";
                    BtnCancel.ToolTip = "退出标注 (Esc)";
                }
                else
                {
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

        /// <summary>
        /// When placed above a selection, expands the property sub-bar upward so it never obscures the selection.
        /// </summary>
        public bool ExpandUpward
        {
            get => _expandUpward;
            set
            {
                if (_expandUpward == value) return;
                _expandUpward = value;
                if (value)
                {
                    Grid.SetRow(PropertyCapsule, 0);
                    PropertyCapsule.Margin = new Thickness(0, 0, 0, 6);
                }
                else
                {
                    Grid.SetRow(PropertyCapsule, 2);
                    PropertyCapsule.Margin = new Thickness(0, 6, 0, 0);
                }
            }
        }

        public bool IsPropertyBarVisible => PropertyCapsule.Visibility == Visibility.Visible;

        /// <summary>
        /// Smooth 120ms CubicEase reveal for the floating toolbar capsule (respects Windows reduced-motion setting).
        /// </summary>
        public void PlayRevealAnimation()
        {
            PlayEntranceAnimation(MainCapsuleContainer, _expandUpward ? 5.0 : -5.0, 125);
        }

        private static void PlayEntranceAnimation(UIElement target, double fromOffsetY, int durationMs)
        {
            if (target == null) return;
            if (!SystemParameters.ClientAreaAnimation)
            {
                target.BeginAnimation(OpacityProperty, null);
                target.Opacity = 1.0;
                target.RenderTransform = Transform.Identity;
                return;
            }

            var tt = new TranslateTransform(0, fromOffsetY);
            target.RenderTransform = tt;
            target.Opacity = 0.0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(durationMs);
            target.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromOffsetY, 0.0, dur) { EasingFunction = ease });
        }

        /// <summary>
        /// Samples the live screen bitmap behind the toolbar so the sibling backdrop layer renders genuine GPU frosted glass
        /// without blurring or rasterizing foreground icons/text.
        /// </summary>
        public void UpdateGlassBackdrop(BitmapSource screenImage, double rootLeft, double rootTop, double dpiScale, int frostStrength)
        {
            double s = Math.Max(0.5, dpiScale);
            double t = Math.Max(0.0, Math.Min(1.0, frostStrength / 100.0));
            // High-contrast deep obsidian tint: 0xF5 (matte) down to 0xD8 (subtle glass) — stays razor-sharp even over pure white windows
            byte tintAlpha = (byte)Math.Round(0xF5 - t * (0xF5 - 0xD8));
            var tintBrush = new SolidColorBrush(Color.FromArgb(tintAlpha, 0x10, 0x12, 0x16));
            tintBrush.Freeze();
            MainGlassTintRect.Fill = tintBrush;
            PropGlassTintRect.Fill = tintBrush;

            if (screenImage == null)
            {
                MainGlassBlurRect.Visibility = Visibility.Collapsed;
                PropGlassBlurRect.Visibility = Visibility.Collapsed;
                return;
            }

            MainCapsuleContainer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double mainW = MainCapsuleContainer.DesiredSize.Width * s;
            double mainH = MainCapsuleContainer.DesiredSize.Height * s;

            bool propVisible = PropertyCapsule.Visibility == Visibility.Visible;
            double propW = 0, propH = 0;
            if (propVisible)
            {
                PropertyCapsule.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                propW = PropertyCapsule.DesiredSize.Width * s;
                propH = PropertyCapsule.DesiredSize.Height * s;
            }

            double gapPx = 6.0 * s;
            double mainTop = propVisible && _expandUpward ? rootTop + propH + gapPx : rootTop;
            double propTop = _expandUpward ? rootTop : rootTop + mainH + gapPx;

            ApplyBlurSlice(MainGlassBlurRect, screenImage, rootLeft, mainTop, mainW, mainH, s);
            if (propVisible)
            {
                ApplyBlurSlice(PropGlassBlurRect, screenImage, rootLeft, propTop, propW, propH, s);
            }
            else
            {
                PropGlassBlurRect.Visibility = Visibility.Collapsed;
            }
        }

        private static void UpdateRoundedClip(UIElement target, Size size, double radius)
        {
            if (size.Width <= 0 || size.Height <= 0) return;
            var geo = new RectangleGeometry(new Rect(0, 0, size.Width, size.Height), radius, radius);
            geo.Freeze();
            target.Clip = geo;
        }

        private static void ApplyBlurSlice(System.Windows.Shapes.Rectangle target, BitmapSource screenImage, double x, double y, double w, double h, double dpiScale)
        {
            if (w <= 1 || h <= 1 || screenImage.PixelWidth <= 0 || screenImage.PixelHeight <= 0)
            {
                target.Visibility = Visibility.Collapsed;
                return;
            }

            // Expand sampled viewbox by 24 DIPs on every side to match Margin="-24" so Gaussian BlurEffect never feathers inward
            double pad = 24.0 * dpiScale;
            double sx = x - pad;
            double sy = y - pad;
            double sw = w + pad * 2.0;
            double sh = h + pad * 2.0;

            double cx = Math.Max(0, Math.Min(screenImage.PixelWidth - 1, sx));
            double cy = Math.Max(0, Math.Min(screenImage.PixelHeight - 1, sy));
            double cw = Math.Max(1, Math.Min(screenImage.PixelWidth - cx, sw));
            double ch = Math.Max(1, Math.Min(screenImage.PixelHeight - cy, sh));

            var brush = new ImageBrush(screenImage)
            {
                Viewbox = new Rect(cx, cy, cw, ch),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill
            };
            brush.Freeze();
            target.Fill = brush;
            target.Visibility = Visibility.Visible;
        }

        public void AttachCanvas(AnnotationCanvas canvas)
        {
            if (_canvas != null)
            {
                _canvas.StateChanged -= OnCanvasStateChanged;
            }
            _canvas = canvas;
            if (_canvas != null)
            {
                _canvas.StateChanged += OnCanvasStateChanged;
            }
            RefreshUiState();
        }

        public void DetachCanvas()
        {
            if (_canvas != null)
            {
                _canvas.StateChanged -= OnCanvasStateChanged;
                _canvas = null;
            }
        }

        private void OnCanvasStateChanged()
        {
            RefreshUiState();
        }

        public void RefreshUiState()
        {
            var activeTool = _canvas?.ActiveTool ?? AnnotationToolKind.Select;
            var selectedItem = _canvas?.SelectedItem;

            foreach (var kv in _toolButtons)
            {
                kv.Value.Tag = kv.Key == activeTool ? "Active" : null;
            }

            BtnUndo.IsEnabled = _canvas?.CanUndo == true || _canvas?.IsEditingText == true;
            BtnRedo.IsEnabled = _canvas?.CanRedo == true;

            AnnotationToolKind effectiveKind = activeTool != AnnotationToolKind.Select
                ? activeTool
                : (selectedItem != null ? selectedItem.Kind : AnnotationToolKind.Select);

            bool shouldShowProps = effectiveKind != AnnotationToolKind.Select;
            bool prevVisible = PropertyCapsule.Visibility == Visibility.Visible;
            PropertyCapsule.Visibility = shouldShowProps ? Visibility.Visible : Visibility.Collapsed;
            if (shouldShowProps && !prevVisible)
            {
                PlayEntranceAnimation(PropertyCapsule, _expandUpward ? 4.0 : -4.0, 110);
            }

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
                    for (int i = 0; i < _swatchButtons.Length; i++)
                    {
                        _swatchButtons[i].Tag = SwatchColors[i] == activeColor ? "Active" : null;
                    }
                }
            }

            bool kindChanged = _lastEffectiveKind != effectiveKind;
            _lastEffectiveKind = effectiveKind;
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

        private void OnToolClick(object sender, RoutedEventArgs e)
        {
            if (_canvas == null || !(sender is Button btn)) return;
            foreach (var kv in _toolButtons)
            {
                if (ReferenceEquals(kv.Value, btn))
                {
                    _canvas.ActiveTool = _canvas.ActiveTool == kv.Key ? AnnotationToolKind.Select : kv.Key;
                    break;
                }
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
            if (_canvas == null || !(sender is Button btn)) return;
            for (int i = 0; i < _swatchButtons.Length; i++)
            {
                if (ReferenceEquals(_swatchButtons[i], btn))
                {
                    _canvas.CurrentColor = SwatchColors[i];
                    break;
                }
            }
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
