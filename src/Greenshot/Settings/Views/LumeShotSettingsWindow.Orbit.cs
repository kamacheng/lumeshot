using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Greenshot.Styles;

namespace Greenshot.Settings.Views
{
    public partial class LumeShotSettingsWindow
    {
        private readonly DispatcherTimer _openDelay = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private readonly DispatcherTimer _closeDelay = new() { Interval = TimeSpan.FromMilliseconds(145) };
        private readonly DispatcherTimer _previewDelay = new();
        private int _originTab;
        private int _queuedTab = -1;
        private bool _orbitDrag;
        private bool _orbitMoved;
        private bool _keyboardMenu;
        private bool _pressedOpen;
        private bool _clickOpened;
        private Point _downPoint;
        private bool MenuOpen => PageMenu.Visibility == Visibility.Visible;

        private void InitializeOrbit()
        {
            _openDelay.Tick += (_, _) =>
            {
                _openDelay.Stop();
                if (TitleButton.IsMouseOver && IsActive && _recordingSlot == null) OpenMenu(false);
            };
            _closeDelay.Tick += (_, _) => HideMenu(false);
            _previewDelay.Tick += (_, _) =>
            {
                int target = _queuedTab;
                CancelPreview();
                if (MenuOpen && target >= 0) PreviewTab(target);
            };
            PreviewMouseMove += (_, e) =>
            {
                if (MenuOpen && !_keyboardMenu) FollowOrbit(e.GetPosition(InnerRoot));
            };
            PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (MenuOpen && !PageMenu.IsMouseOver && !TitleButton.IsMouseOver) HideMenu(false);
            };
            MouseLeave += (_, _) =>
            {
                if (MenuOpen && !_orbitDrag && !_keyboardMenu) QueueClose();
            };
            AddHandler(RadioButton.CheckedEvent, new RoutedEventHandler(ChoiceChanged));
        }

        private void OrbitEntered(object sender, MouseEventArgs e)
        {
            _closeDelay.Stop();
            if (!MenuOpen && _recordingSlot == null && e.LeftButton == MouseButtonState.Released)
                _openDelay.Start();
        }

        private void OrbitExited(object sender, MouseEventArgs e) => _openDelay.Stop();

        private void OpenMenu(bool keyboard)
        {
            _openDelay.Stop();
            _closeDelay.Stop();
            _keyboardMenu = keyboard;
            if (!MenuOpen)
            {
                StopHotkeyRecording();
                _originTab = _activeTabIndex;
                MoveLabels(218);
                PageMenu.Visibility = Visibility.Visible;
                PorcelainMotion.Aim(EmblemAngle, -10);
                PorcelainMotion.Reveal(PageMenu, 130, .1);
                for (int i = 0; i < _tabButtons.Length; i++)
                    PorcelainMotion.Slide(_tabButtons[i], 8 - 3 * i, 2 + 3 * i, 155, 22 * i);
                AnimatePage(_activeTabIndex, 0);
            }
            if (keyboard) _tabButtons[_activeTabIndex].Focus();
        }

        private void CancelPreview()
        {
            _previewDelay.Stop();
            _queuedTab = -1;
        }

        private void QueueClose()
        {
            CancelPreview();
            if (!_closeDelay.IsEnabled) _closeDelay.Start();
        }

        private void HideMenu(bool focusTitle = true)
        {
            _openDelay.Stop();
            _closeDelay.Stop();
            CancelPreview();
            _orbitDrag = false;
            if (TitleButton.IsMouseCaptured) TitleButton.ReleaseMouseCapture();
            if (!MenuOpen) return;
            PageMenu.Visibility = Visibility.Collapsed;
            MoveLabels(44);
            PorcelainMotion.Aim(EmblemAngle, 0);
            if (focusTitle || _keyboardMenu) TitleButton.Focus();
            _keyboardMenu = _clickOpened = false;
            AnimatePage(_activeTabIndex, 0);
        }

        private void MoveLabels(double left)
        {
            // The right margin is constant, so opening or leaving the orbit never moves a value
            // out from under the pointer. Reverse a partial transition from its displayed position.
            var start = ContentHost.Margin;
            var end = new Thickness(left, 36, 44, 24);
            ContentHost.BeginAnimation(MarginProperty, null);
            ContentHost.Margin = end;
            if (!IsLoaded || !SystemParameters.ClientAreaAnimation || start == end) return;
            ContentHost.BeginAnimation(MarginProperty, new ThicknessAnimation(start, end, TimeSpan.FromMilliseconds(155))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }

        private void CancelMenu()
        {
            if (MenuOpen) PreviewTab(_originTab);
            HideMenu();
        }

        internal static int OrbitSector(Point p, double radius = 212)
        {
            double r2 = p.X * p.X + p.Y * p.Y;
            if (p.X < 0 || p.Y < 0 || r2 < 51 * 51 || r2 > radius * radius) return -1;
            return Math.Min(2, (int)(Math.Atan2(p.Y, p.X) * 6 / Math.PI));
        }

        private void FollowOrbit(Point point)
        {
            if (_orbitDrag && (point - _downPoint).Length > 10) _orbitMoved = true;
            if (_orbitDrag && !_orbitMoved) return;
            double r = Math.Sqrt(point.X * point.X + point.Y * point.Y);
            if (point.X < 0 || point.Y < 0 || r > 212)
            {
                CancelPreview();
                if (!_orbitDrag) QueueClose();
                return;
            }

            _closeDelay.Stop();
            if (r < 47)
            {
                CancelPreview();
                PreviewTab(_originTab);
                return;
            }
            int target = OrbitSector(point);
            if (target < 0 || target == _activeTabIndex) { CancelPreview(); return; }
            if (target == _queuedTab) return;
            CancelPreview();
            // Crossing a slice en route to a right-hand action must not take that action to a different page.
            _queuedTab = target;
            _previewDelay.Interval = TimeSpan.FromMilliseconds(r > 171 ? 98 : _activeTabIndex == _originTab ? 24 : 58);
            _previewDelay.Start();
        }

        private void OrbitPressed(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _pressedOpen = MenuOpen && _clickOpened;
            _downPoint = e.GetPosition(InnerRoot);
            _orbitMoved = false;
            OpenMenu(false);
            _orbitDrag = TitleButton.CaptureMouse();
        }

        private void OrbitReleased(object sender, MouseButtonEventArgs e)
        {
            if (!_orbitDrag) return;
            e.Handled = true;
            _orbitDrag = false;
            TitleButton.ReleaseMouseCapture();
            var p = e.GetPosition(InnerRoot);
            int tab = OrbitSector(p, 235);
            _clickOpened = !_orbitMoved;
            if (_orbitMoved && tab >= 0) SwitchTab(tab, true);
            else if (_orbitMoved || _pressedOpen)
            {
                if (p.X < 0 || p.Y < 0 || p.X > InnerRoot.ActualWidth || p.Y > InnerRoot.ActualHeight || (p.X * p.X + p.Y * p.Y < 51 * 51))
                    CancelMenu();
                else HideMenu(false);
            }
        }

        private void OrbitCaptureLost(object sender, MouseEventArgs e)
        {
            if (_orbitDrag) CancelMenu();
        }

        private void MenuPressed(object sender, MouseButtonEventArgs e)
        {
            int tab = OrbitSector(e.GetPosition(InnerRoot));
            if (tab < 0) return;
            e.Handled = true;
            SwitchTab(tab, true);
        }

        private void TitleButton_Click(object sender, RoutedEventArgs e)
        {
            if (MenuOpen) HideMenu();
            else OpenMenu(true);
        }

        private void TabButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button) SwitchTab(Array.IndexOf(_tabButtons, button), true);
        }

        private void SwitchTab(int index, bool animate)
        {
            HideMenu(false);
            ShowTab(index, animate);
        }

        private void PreviewTab(int index)
        {
            if (index != _activeTabIndex) ShowTab(index, true);
        }

        private void ShowTab(int index, bool animate)
        {
            if (index < 0 || index >= _tabPages.Length) index = 0;
            int direction = Math.Sign(index - _activeTabIndex);
            StopHotkeyRecording();
            _activeTabIndex = index;
            AutomationProperties.SetName(TitleButton, "切换页面，当前为" + _tabButtons[index].Content);
            for (int i = 0; i < _tabPages.Length; i++)
            {
                bool current = i == index;
                _tabPages[i].Visibility = current ? Visibility.Visible : Visibility.Collapsed;
                _tabButtons[i].Tag = current ? "Current" : null;
            }
            if (index == 2) PopulateDisplaysAndPaths();
            PorcelainMotion.Aim(MarkAngle, 30 * index, animate && IsLoaded);
            PorcelainMotion.Aim(PointerAngle, 30 * index, animate && IsLoaded);
            if (animate && IsLoaded && direction != 0) AnimatePage(index, direction);
        }

        private void AnimatePage(int index, int direction)
        {
            if (!IsLoaded || !SystemParameters.ClientAreaAnimation) return;
            var page = _tabPages[index];
            PorcelainMotion.Reveal(page, direction == 0 ? 95 : 148, direction == 0 ? .83 : .34);
            // Keep the right edge and control hit boxes stable while the fan expands.
            if (direction != 0) PorcelainMotion.Slide(page, 0, direction * 7, 158);
        }

        private void ChoiceChanged(object sender, RoutedEventArgs e)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            if (e.OriginalSource is RadioButton radio && radio.Parent is Panel group)
            {
                if (!_isLoading && IsLoaded && group.Tag is RadioButton previous &&
                    radio.Template?.FindName("Line", radio) is FrameworkElement line)
                    PorcelainMotion.Slide(line, previous.TranslatePoint(new Point(), radio).X, 0, 145);
                group.Tag = radio;
            }
            else if (IsLoaded && e.OriginalSource is CheckBox check && check.Template?.FindName("Check", check) is FrameworkElement mark)
                PorcelainMotion.Reveal(mark, 110, .12);
        }
    }
}
