using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Greenshot.Ocr
{
    /// <summary>
    /// Minimalist smoked-obsidian floating action bar + expandable inline TextBox editor for interactive OCR selection.
    /// Shared across CaptureWindow (T mode) and ImagePinWindow (T mode via PinOcrToolbarWindow).
    /// </summary>
    public partial class OcrActionToolbar : UserControl
    {
        private bool _isEditorOpen;
        private bool _expandDownward;

        public event Action SelectAllRequested;
        public event Action EditToggleRequested;
        public event Action<bool> EditorStateChanged;
        public event Action<string> CopyRequested;
        public event Action<string> PinTextRequested;
        public event Action CloseRequested;
        public event Action LayoutMetricsChanged;

        public OcrActionToolbar()
        {
            InitializeComponent();
            MouseLeftButtonDown += (s, e) => e.Handled = true;
            MouseLeftButtonUp += (s, e) => e.Handled = true;
            MouseRightButtonDown += (s, e) => e.Handled = true;
            MouseRightButtonUp += (s, e) => e.Handled = true;
            MouseDoubleClick += (s, e) => e.Handled = true;
        }

        public bool IsEditorOpen => _isEditorOpen;

        /// <summary>
        /// When anchored near the top of the screen, expand the inline text editor downward instead of upward.
        /// </summary>
        public bool ExpandEditorDownward
        {
            get => _expandDownward;
            set
            {
                if (_expandDownward == value) return;
                _expandDownward = value;
                if (value)
                {
                    Grid.SetRow(EditorDrawer, 2);
                    EditorDrawer.Margin = new Thickness(0, 6, 0, 0);
                }
                else
                {
                    Grid.SetRow(EditorDrawer, 0);
                    EditorDrawer.Margin = new Thickness(0, 0, 0, 6);
                }
            }
        }

        public void PlayRevealAnimation()
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                MainBarContainer.Opacity = 1.0;
                MainBarContainer.RenderTransform = Transform.Identity;
                return;
            }

            var tt = new TranslateTransform(0, 5);
            MainBarContainer.RenderTransform = tt;
            MainBarContainer.Opacity = 0.0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(120);
            MainBarContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5.0, 0.0, dur) { EasingFunction = ease });
        }

        public void SetRecognizingState()
        {
            StatusText.Text = "正在识别文字...";
            BtnSelectAll.IsEnabled = false;
            BtnEdit.IsEnabled = false;
            BtnPinText.IsEnabled = false;
            BtnCopy.IsEnabled = false;
            CopyBtnLabel.Text = "复制";
        }

        public void UpdateFromModel(OcrSelectionModel model)
        {
            if (model == null || model.LineCount == 0)
            {
                StatusText.Text = "未识别到文字";
                BtnSelectAll.IsEnabled = false;
                BtnEdit.IsEnabled = false;
                BtnPinText.IsEnabled = false;
                BtnCopy.IsEnabled = false;
                return;
            }

            BtnSelectAll.IsEnabled = true;
            BtnEdit.IsEnabled = true;
            BtnPinText.IsEnabled = true;
            BtnCopy.IsEnabled = true;

            if (model.HasSelection)
            {
                StatusText.Text = $"已选 {model.SelectedLineCount} 处 · {model.SelectedCharCount} 字";
                CopyBtnLabel.Text = "复制";
            }
            else
            {
                StatusText.Text = $"共 {model.LineCount} 行 · 点击跳选 / 行内划字";
                CopyBtnLabel.Text = "复制全部";
            }

            BtnSelectAll.Content = model.IsAllSelected ? "取消全选" : "全选";
            BtnSelectAll.Tag = model.IsAllSelected ? "Active" : null;
        }

        public void OpenEditor(string initialText)
        {
            _isEditorOpen = true;
            EditorTextBox.Text = initialText ?? string.Empty;
            EditorDrawer.Visibility = Visibility.Visible;
            BtnEdit.Tag = "Active";
            EditorStateChanged?.Invoke(true);
            LayoutMetricsChanged?.Invoke();

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                EditorTextBox.Focus();
                EditorTextBox.CaretIndex = EditorTextBox.Text.Length;
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        public void SyncEditorTextIfOpen(string text)
        {
            if (!_isEditorOpen) return;
            string next = text ?? string.Empty;
            if (!string.Equals(EditorTextBox.Text, next, StringComparison.Ordinal))
            {
                EditorTextBox.Text = next;
                EditorTextBox.CaretIndex = next.Length;
            }
        }

        public void CloseEditor()
        {
            if (!_isEditorOpen) return;
            _isEditorOpen = false;
            EditorDrawer.Visibility = Visibility.Collapsed;
            BtnEdit.Tag = null;
            EditorStateChanged?.Invoke(false);
            LayoutMetricsChanged?.Invoke();
        }

        /// <summary>
        /// When the inline editor is open: returns the user's highlighted substring if any, otherwise the full edited text.
        /// When closed: returns null so the host reads from OcrSelectionModel.
        /// </summary>
        public string GetActiveEditorTextOrNull()
        {
            if (!_isEditorOpen) return null;
            if (!string.IsNullOrEmpty(EditorTextBox.SelectedText))
            {
                return EditorTextBox.SelectedText;
            }
            return EditorTextBox.Text ?? string.Empty;
        }

        private void EditorTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseEditor();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                CopyRequested?.Invoke(GetActiveEditorTextOrNull());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F3 && Keyboard.Modifiers == ModifierKeys.None)
            {
                PinTextRequested?.Invoke(GetActiveEditorTextOrNull());
                e.Handled = true;
            }
        }

        private void OnSelectAllClick(object sender, RoutedEventArgs e)
        {
            if (_isEditorOpen)
            {
                EditorTextBox.Focus();
                EditorTextBox.SelectAll();
                return;
            }
            SelectAllRequested?.Invoke();
        }

        private void OnEditClick(object sender, RoutedEventArgs e)
        {
            EditToggleRequested?.Invoke();
        }

        private void OnPinTextClick(object sender, RoutedEventArgs e) => PinTextRequested?.Invoke(GetActiveEditorTextOrNull());
        private void OnCopyClick(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(GetActiveEditorTextOrNull());
        private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    }
}
