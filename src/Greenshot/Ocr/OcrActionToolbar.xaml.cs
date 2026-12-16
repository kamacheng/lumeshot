using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Greenshot.Styles;

namespace Greenshot.Ocr
{
    /// <summary>
    /// Fixed-size action row and optional editor shared by OCR hosts.
    /// Shared across CaptureWindow (T mode) and ImagePinWindow (T mode via PinOcrToolbarWindow).
    /// </summary>
    public partial class OcrActionToolbar : UserControl
    {
        private bool _isEditorOpen;
        private bool _expandDownward;
        private bool _settingText;
        private bool _edited;
        private string _editorSource;
        private string _pendingSource;
        private bool _allSelected;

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
            IsVisibleChanged += (_, _) => { if (!IsVisible) StopScan(); };
            MouseLeftButtonDown += (s, e) => e.Handled = true;
            MouseLeftButtonUp += (s, e) => e.Handled = true;
            MouseRightButtonDown += (s, e) => e.Handled = true;
            MouseRightButtonUp += (s, e) => e.Handled = true;
            MouseDoubleClick += (s, e) => e.Handled = true;
            EditorTextBox.PreviewMouseWheel += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Shift || EditorTextBox.ExtentWidth <= EditorTextBox.ViewportWidth) return;
                EditorTextBox.ScrollToHorizontalOffset(EditorTextBox.HorizontalOffset - e.Delta * .65);
                e.Handled = true;
            };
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
                    EditorDrawer.Margin = new Thickness(0, 8, 0, 0);
                }
                else
                {
                    Grid.SetRow(EditorDrawer, 0);
                    EditorDrawer.Margin = new Thickness(0, 0, 0, 8);
                }
            }
        }

        public void PlayRevealAnimation() => PorcelainMotion.Reveal(MainBarContainer);

        // Choose an anchor once for both states. Opening the editor must not move the buttons.
        internal Point PlaceBeside(Rect selection, Size monitor)
        {
            const double edge = 10, gap = 14;
            double full = MainBarContainer.Height + EditorDrawer.Height + 8;
            double scale = Math.Min(1, Math.Min(Math.Max(1, monitor.Width - edge * 2) / RootGrid.Width,
                Math.Max(1, monitor.Height - edge * 2) / full));
            MaxWidth = RootGrid.Width * scale;
            double height = MainBarContainer.Height * scale;
            double drawer = full * scale - height;
            double x = Math.Max(edge, Math.Min(selection.Left + (selection.Width - MaxWidth) / 2, monitor.Width - edge - MaxWidth));
            double last = Math.Max(edge, monitor.Height - height - edge);
            double below = selection.Bottom + gap;
            double above = selection.Top - gap - height;
            double bar = below + drawer <= last ? below
                : above - drawer >= edge ? above
                : below <= last ? below : above >= edge ? above : last;
            bar = Math.Max(edge, Math.Min(bar, last));
            ExpandEditorDownward = bar + drawer <= last || (bar - drawer < edge && bar <= (last + edge) / 2);
            bar = ExpandEditorDownward ? Math.Min(bar, last - drawer) : Math.Max(bar, edge + drawer);
            return new Point(x, bar - (IsEditorOpen && !ExpandEditorDownward ? drawer : 0));
        }

        public void SetRecognizingState()
        {
            SetUnavailable("正在识别文字…");
            if (!SystemParameters.ClientAreaAnimation) return;
            Scan.Visibility = Visibility.Visible;
            // Fast reads finish before the indicator appears. Keep the photograph untouched.
            ScanPosition.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-Scan.Width, ScanTrack.ActualWidth > 0 ? ScanTrack.ActualWidth : RootGrid.Width,
                TimeSpan.FromMilliseconds(950))
            {
                BeginTime = TimeSpan.FromMilliseconds(170),
                RepeatBehavior = RepeatBehavior.Forever
            });
        }

        private void StopScan()
        {
            if (Scan.Visibility != Visibility.Visible) return;
            ScanPosition.BeginAnimation(TranslateTransform.XProperty, null);
            Scan.Visibility = Visibility.Collapsed;
        }

        internal void SetUnavailable(string message)
        {
            StopScan();
            _allSelected = false;
            ResetEditor();
            BtnSelectAll.Tag = null;
            BtnSelectAll.Content = "全选";
            StatusText.Text = message;
            BtnSelectAll.IsEnabled = BtnEdit.IsEnabled = BtnPinText.IsEnabled = BtnCopy.IsEnabled = false;
        }

        public void UpdateFromModel(OcrSelectionModel model)
        {
            if (model == null || model.LineCount == 0)
            {
                SetUnavailable("未识别到文字");
                return;
            }

            StopScan();
            BtnSelectAll.IsEnabled = BtnEdit.IsEnabled = BtnPinText.IsEnabled = BtnCopy.IsEnabled = true;
            _allSelected = model.IsAllSelected;
            StatusText.Text = model.HasSelection ? $"{model.SelectedLineCount} / {model.LineCount} 行" : $"共 {model.LineCount} 行";
            UpdateEditorLabels();
            BtnSelectAll.Content = !_isEditorOpen && _allSelected ? "取消全选" : "全选";
            BtnSelectAll.Tag = !_isEditorOpen && _allSelected ? "Selected" : null;
        }

        public void OpenEditor(string initialText)
        {
            _isEditorOpen = true;
            SyncEditorTextIfOpen(initialText);
            UpdateEditorLabels();
            BtnSelectAll.Content = "全选";
            BtnSelectAll.Tag = null;
            EditorDrawer.Visibility = Visibility.Visible;
            BtnEdit.Tag = "Selected";
            PorcelainMotion.Reveal(EditorDrawer);
            EditorStateChanged?.Invoke(true);
            LayoutMetricsChanged?.Invoke();

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_isEditorOpen) return;
                EditorTextBox.Focus();
                if (!_edited) EditorTextBox.ScrollToHome();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        public void SyncEditorTextIfOpen(string text)
        {
            if (!_isEditorOpen) return;
            string next = text ?? string.Empty;
            if (_edited)
            {
                // A selection change or a late monitor result must not overwrite corrections.
                _pendingSource = string.Equals(next, _editorSource, StringComparison.Ordinal) ? null : next;
                UpdateEditorLabels();
                return;
            }

            if (string.Equals(next, _editorSource, StringComparison.Ordinal)) return;
            ReplaceEditorSource(next);
        }

        private void ReplaceEditorSource(string text)
        {
            _editorSource = text;
            _pendingSource = null;
            _edited = false;
            _settingText = true;
            try
            {
                bool table = text.Contains("\t");
                EditorTitle.Text = table ? "校对表格" : "校对文字";
                EditorTitle.ToolTip = table ? "用 Tab 分列，可粘贴到表格。按住 Shift 滚动可横向查看。" : null;
                TextBlock.SetLineHeight(EditorTextBox, table ? 27 : 25);
                EditorTextBox.TextWrapping = table ? TextWrapping.NoWrap : TextWrapping.Wrap;
                EditorTextBox.HorizontalScrollBarVisibility = table ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                EditorTextBox.Text = text;
                EditorTextBox.CaretIndex = 0;
            }
            finally
            {
                _settingText = false;
            }
            UpdateEditorLabels();
        }

        private void EditorTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_settingText || !_isEditorOpen || _edited) return;
            _edited = true;
            UpdateEditorLabels();
        }

        private void OnUseSelectionClick(object sender, RoutedEventArgs e)
        {
            if (_pendingSource == null) return;
            ReplaceEditorSource(_pendingSource);
            EditorTextBox.Focus();
        }

        private void UpdateEditorLabels()
        {
            bool changed = _pendingSource != null;
            UseSelection.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
            BtnEdit.Content = _isEditorOpen ? "收起" : _edited ? "草稿" : "校对";
            BtnCopy.ToolTip = _isEditorOpen ? "复制选中的文字或全部校对内容 (Ctrl+Enter)" : "复制文字 (Enter / Ctrl+C)";
        }

        public void ResetEditor()
        {
            StopScan();
            CloseEditor();
            _editorSource = _pendingSource = null;
            _edited = false;
            if (EditorTextBox.Text.Length != 0) EditorTextBox.Clear();
            UpdateEditorLabels();
        }

        public void CloseEditor()
        {
            if (!_isEditorOpen) return;
            _isEditorOpen = false;
            EditorDrawer.Visibility = Visibility.Collapsed;
            BtnEdit.Tag = null;
            UpdateEditorLabels();
            BtnSelectAll.Content = _allSelected ? "取消全选" : "全选";
            BtnSelectAll.Tag = _allSelected ? "Selected" : null;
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
