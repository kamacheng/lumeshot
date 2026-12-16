using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Greenshot.Styles;

namespace Greenshot.Pin
{
    public partial class ImagePinWindow
    {
        private PinToolbarWindow _actionWindow;
        private PinActionBar _actions;
        private DispatcherTimer _actionDelay;
        private bool _menuOpen;

        private bool CanShowActions => IsVisible && !(_isClickThrough || _menuOpen || _isSelectingOcr ||
            _isAnnotating || _isWheelZooming || _isBorderDragging || _zoomHandoffPending || _panCenter.HasValue);

        private void InitializeActions()
        {
            MouseEnter += (_, _) => QueueActions();
            MouseLeave += (_, _) => QueueActions();
            IsVisibleChanged += (_, _) => { if (!IsVisible) HideActions(); };
            LostMouseCapture += (_, _) => QueueActions();
            Closed += (_, _) =>
            {
                _actionDelay?.Stop();
                _actionWindow = null;
                _actions = null;
            };
        }

        // One idle timer spans the gap between the owner and the non-activating toolbar.
        // Never create or move a window on every pointer or wheel event.
        private void QueueActions()
        {
            if (!CanShowActions || !IsMouseOver && _actionWindow?.IsVisible != true) return;
            if (_actionDelay == null)
            {
                _actionDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(175) };
                _actionDelay.Tick += (_, _) =>
                {
                    _actionDelay.Stop();
                    if (CanShowActions && (IsMouseOver || _actionWindow?.IsMouseOver == true) &&
                        Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released)
                        ShowActions();
                    else HideActions();
                };
            }
            _actionDelay.Stop();
            _actionDelay.Start();
        }

        private void HideActions()
        {
            _actionDelay?.Stop();
            if (_actionWindow?.IsVisible == true) _actionWindow.Hide();
        }

        private void ShowActions()
        {
            if (!CanShowActions || _actionWindow?.IsVisible == true) return;
            if (_actions == null)
            {
                _actions = new PinActionBar();
                _actionWindow = new PinToolbarWindow(_actions, this);
                _actionWindow.MouseEnter += (_, _) => _actionDelay?.Stop();
                _actionWindow.MouseLeave += (_, _) => QueueActions();
                _actions.Reset.Click += (_, _) => SetZoom(1);
                _actions.Rotate.Click += (_, _) => Rotate90Clockwise();
                _actions.Edit.Click += (_, _) => { HideActions(); Activate(); EnterAnnotationMode(); };
                _actions.Read.Click += (_, _) => EnterOcrSelectMode();
                _actions.Copy.Click += (_, _) => CopyMergedToClipboard();
                _actions.Dismiss.Click += (_, _) => Close();
            }
            _actionWindow.Show();
            PositionActions();
            PorcelainMotion.Reveal(_actions, 125);
        }

        private void PositionActions()
        {
            if (_actionWindow?.IsVisible != true) return;
            _actions.Zoom.Text = $"{Math.Round(_zoom * 100):0}%";
            _actionWindow.RepositionRelativeTo(this, ShadowPad);
        }
    }
}
