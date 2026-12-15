/*
 * Greenshot - a free and open source screenshot tool
 * Copyright (C) 2007-2026 Thomas Braun, Jens Klingen, Robin Krom
 *
 * For more information see: https://getgreenshot.org/
 * The Greenshot project is hosted on GitHub https://github.com/greenshot/greenshot
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using Dapplo.Windows.Input.Enums;
using Greenshot.Base.Core;
using Greenshot.Base.Recipes.Triggers;
using Greenshot.Capturing.Views;
using Greenshot.Pin;
using log4net;
using Greenshot.Base.Threading;

namespace Greenshot.Recipes.Triggers
{
    /// <summary>
    /// Trigger that fires a recipe when a specific global keyboard hotkey is pressed.
    /// </summary>
    public class HotkeyTrigger : TriggerBase
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(HotkeyTrigger));
        private static readonly System.Diagnostics.Stopwatch QuickSaveCooldown = new System.Diagnostics.Stopwatch();

        private int _registrationId = -1;
        public string HotkeyString { get; set; }
        public bool IsRegistrationFailed { get; private set; }

        /// <inheritdoc />
        protected override System.Collections.Generic.IEnumerable<object> DefinitionValues => new object[] { HotkeyString };

        public HotkeyTrigger(string id, string name, string hotkeyString, string targetRecipeId)
            : base(id, name, targetRecipeId)
        {
            HotkeyString = hotkeyString;
        }

        public override void Start()
        {
            if (_registrationId >= 0 || string.IsNullOrEmpty(HotkeyString)) return;

            Stop();
            var sequence = HotkeySequence.Parse(HotkeyString);
            if (sequence.IsEmpty)
            {
                Log.InfoFormat("Skipping hotkey registration for {0}, no hotkey set!", Name);
                return;
            }

            // An unknown key name is parsed as no key: "Ctrl + Foo" would be registered as Ctrl alone
            if (sequence.Chords.Exists(chord => chord.Key == VirtualKeyCode.None))
            {
                Log.WarnFormat("Skipping hotkey '{0}' for {1}, a key name can't be read", HotkeyString, Name);
                return;
            }

            var ui = SimpleServiceProvider.Current.GetInstance<IUiDispatcher>(isOptional: true) ?? InlineUiDispatcher.Instance;

            _registrationId = HotkeyManager.RegisterHotKey(sequence, () =>
            {
                Log.DebugFormat("Hotkey '{0}' pressed for trigger '{1}' -> recipe '{2}'", HotkeyString, Name, TargetRecipeId);
                // Raise the trigger on the UI thread (posted, the keyboard hook must return quickly)
                ui.InvokeAsync(() =>
                {
                    // Pin hotkey (default F3):
                    // 1) If a capture selection is actively being edited, pin it in-place carrying live vector annotations.
                    // 2) Otherwise pin clipboard image / image file / plain text (frosted-glass note card).
                    if (string.Equals(TargetRecipeId, RecipeManager.RecipeIdClipboard, System.StringComparison.OrdinalIgnoreCase))
                    {
                        var activeCapture = CaptureWindow.ActiveEditingInstance ?? CaptureWindow.ActiveOpenInstance;
                        if (activeCapture != null && activeCapture.TryTriggerPinFromHotkey())
                        {
                            return;
                        }
                        // Never pop a clipboard pin on top of an active capture overlay while selecting
                        if (CaptureWindow.IsAnyOpen)
                        {
                            return;
                        }
                        // If a pinned screenshot is actively in OCR selection mode (T), F3 pins the selected OCR text as a frosted-glass note card
                        if (ImagePinWindow.TryTriggerActiveOcrPinText())
                        {
                            return;
                        }
                        PinManager.PinFromClipboard();
                        return;
                    }
                    // Avoid capturing LumeShot's own dimmed capture overlay or OS key-repeat floods on F12 quick-save
                    if (string.Equals(TargetRecipeId, RecipeManager.RecipeIdQuickSaveFullScreen, System.StringComparison.OrdinalIgnoreCase))
                    {
                        if (CaptureWindow.IsAnyOpen)
                        {
                            return;
                        }
                        if (QuickSaveCooldown.IsRunning && QuickSaveCooldown.ElapsedMilliseconds < 180)
                        {
                            return;
                        }
                        QuickSaveCooldown.Restart();
                    }
                    OnTriggered();
                }).FireAndLog($"Hotkey trigger {Name}", Log);
            });

            if (_registrationId >= 0)
            {
                IsRegistrationFailed = false;
                Log.DebugFormat("Registered hotkey '{0}' for trigger '{1}' (ID {2})", HotkeyString, Name, _registrationId);
            }
            else
            {
                IsRegistrationFailed = true;
                Log.WarnFormat("Failed to register hotkey '{0}' for trigger '{1}'", HotkeyString, Name);
            }
        }

        public override void Stop()
        {
            IsRegistrationFailed = false;
            if (_registrationId >= 0)
            {
                HotkeyManager.UnregisterHotKey(_registrationId);
                _registrationId = -1;
                Log.DebugFormat("Unregistered hotkey for trigger '{0}'", Name);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                Stop();
            }
        }
    }
}
