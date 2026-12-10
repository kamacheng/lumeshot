using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Dapplo.Windows.DesktopWindowsManager;
using Dapplo.Windows.DesktopWindowsManager.Enums;
using log4net;
using Windows.Graphics.Effects;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace Greenshot.Base.Wpf
{
    /// <summary>
    /// Native Windows 11 <see cref="Windows.UI.Composition"/> always-on frosted glass backdrop for WPF windows.
    /// Hosts <c>Compositor.CreateHostBackdropBrush()</c> -> Direct2D <c>GaussianBlur</c> -> <c>Saturation</c> + smoked tint
    /// on a dedicated zero-redirection (<c>WS_EX_NOREDIRECTIONBITMAP</c>) backdrop HWND locked directly behind a transparent
    /// WPF UI window (<c>AllowsTransparency="True"</c>). Eliminates WPF D3D9 airspace overlap while preserving native Win11
    /// rounded corners, soft drop shadow, 120fps lockstep dragging, and Plain Frame's high-clarity always-on frosted glass.
    /// </summary>
    public sealed class CompositionGlassBackdrop : IDisposable
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(CompositionGlassBackdrop));

        // Thread-static DispatcherQueueController kept alive on the WPF UI thread for Windows.UI.Composition
        [ThreadStatic]
        private static object _dispatcherQueueController;

        private const string BackdropClassName = "LumeShotCompositionGlassHost";
        private static bool _classRegistered;
        private static readonly WndProcDelegate GlassWndProc = HandleGlassWndProc;

        private const int DwmwaUseHostBackdropBrush = 17;
        private const int DwmwaBorderColor = 34;
        private const uint DwmwaColorNone = 0xFFFFFFFE;

        private const uint WsPopup = 0x80000000;
        private const int GwlExStyle = -20;
        private const uint WsExTopmost = 0x00000008;
        private const uint WsExTransparent = 0x00000020;
        private const uint WsExToolWindow = 0x00000080;
        private const uint WsExLayered = 0x00080000;
        private const uint WsExNoRedirectionBitmap = 0x00200000;
        private const uint WsExNoActivate = 0x08000000;

        private const uint WmMouseActivate = 0x0021;
        private const uint WmNcHitTest = 0x0084;
        private static readonly IntPtr HtTransparent = new IntPtr(-1);
        private static readonly IntPtr MaNoActivate = new IntPtr(3);

        private static readonly IntPtr HwndTopMost = new IntPtr(-1);
        private static readonly IntPtr HwndNoTopMost = new IntPtr(-2);

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const uint SwpHideWindow = 0x0080;

        private const int WmActivate = 0x0006;
        private const int WmShowWindow = 0x0018;
        private const int WmWindowPosChanging = 0x0046;
        private const int WmWindowPosChanged = 0x0047;

        private IntPtr _uiHwnd;
        private IntPtr _glassHwnd;
        private HwndSource _uiSource;
        private Compositor _compositor;
        private DesktopWindowTarget _target;
        private ContainerVisual _rootContainer;
        private CompositionBackdropBrush _hostBackdrop;
        private CompositionEffectFactory _effectFactory;
        private CompositionEffectBrush _effectBrush;
        private SpriteVisual _blurVisual;
        private CompositionColorBrush _tintBrush;
        private SpriteVisual _tintVisual;
        private bool _isDark = true;
        private int _frostStrength = 50;
        private double _opacity = 1.0;
        private bool _glassIsTopmost;
        private bool _glassVisible;
        private int _lastX = int.MinValue;
        private int _lastY = int.MinValue;
        private int _lastW = -1;
        private int _lastH = -1;
        private bool _disposed;

        /// <summary>
        /// True when the native <see cref="Windows.UI.Composition"/> frosted glass backdrop is active.
        /// </summary>
        public bool IsCompositionActive => _target != null && _glassHwnd != IntPtr.Zero && !_disposed;

        /// <summary>
        /// Attaches a synchronized GPU frosted glass backdrop directly behind an <c>AllowsTransparency="True"</c> WPF window.
        /// Call from <see cref="Window.OnSourceInitialized"/>.
        /// </summary>
        public bool Attach(Window window, bool isDark, int frostStrength = 50, bool smallCorners = false, bool squareCorners = false)
        {
            if (window == null || !window.CheckAccess())
            {
                return false;
            }

            _uiHwnd = new WindowInteropHelper(window).Handle;
            if (_uiHwnd == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                EnsureDispatcherQueue();
                EnsureWindowClassRegistered();

                GetWindowRect(_uiHwnd, out var rect);
                int w = Math.Max(1, rect.Right - rect.Left);
                int h = Math.Max(1, rect.Bottom - rect.Top);
                bool uiTopmost = (GetWindowLong(_uiHwnd, GwlExStyle) & WsExTopmost) != 0;
                _glassIsTopmost = uiTopmost;

                // Dedicated non-owned WS_EX_NOREDIRECTIONBITMAP popup matching _uiHwnd's Topmost band so it locks cleanly behind _uiHwnd.
                // WS_EX_LAYERED | WS_EX_TRANSPARENT ensures 100% cross-process click-through so clicking through a transparent pin
                // NEVER hits or raises the glass backdrop window above _uiHwnd!
                uint glassExStyle = WsExNoRedirectionBitmap | WsExLayered | WsExToolWindow | WsExNoActivate | WsExTransparent;
                if (uiTopmost)
                {
                    glassExStyle |= WsExTopmost;
                }

                _glassHwnd = CreateWindowExW(
                    glassExStyle,
                    BackdropClassName,
                    string.Empty,
                    WsPopup,
                    rect.Left,
                    rect.Top,
                    w,
                    h,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    GetModuleHandleW(null),
                    IntPtr.Zero);

                if (_glassHwnd == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"CreateWindowExW failed with Win32 error {Marshal.GetLastWin32Error()}.");
                }

                _isDark = isDark;
                _frostStrength = frostStrength;
                _opacity = 1.0;

                ConfigureGlassDwm(_glassHwnd, isDark, smallCorners, squareCorners);

                _compositor = new Compositor();
                var desktopInterop = (ICompositorDesktopInterop)(object)_compositor;
                desktopInterop.CreateDesktopWindowTarget(_glassHwnd, true, out var targetObj);
                _target = (DesktopWindowTarget)targetObj;

                _hostBackdrop = _compositor.CreateHostBackdropBrush();

                var blurEffect = new D2DGaussianBlurEffect
                {
                    Name = "Blur",
                    BlurAmount = ComputeBlurAmount(frostStrength),
                    Source = new CompositionEffectSourceParameter("Backdrop")
                };

                var saturationEffect = new D2DSaturationEffect
                {
                    Name = "Sat",
                    Saturation = isDark ? 1.24f : 1.10f,
                    Source = blurEffect
                };

                _effectFactory = _compositor.CreateEffectFactory(
                    saturationEffect,
                    new[] { "Blur.BlurAmount", "Sat.Saturation" });

                _effectBrush = _effectFactory.CreateBrush();
                _effectBrush.SetSourceParameter("Backdrop", _hostBackdrop);

                _rootContainer = _compositor.CreateContainerVisual();
                _rootContainer.RelativeSizeAdjustment = Vector2.One;

                _blurVisual = _compositor.CreateSpriteVisual();
                _blurVisual.RelativeSizeAdjustment = Vector2.One;
                _blurVisual.Brush = _effectBrush;
                _rootContainer.Children.InsertAtBottom(_blurVisual);

                _tintBrush = _compositor.CreateColorBrush(ComputeTintColor(isDark, frostStrength));
                _tintVisual = _compositor.CreateSpriteVisual();
                _tintVisual.RelativeSizeAdjustment = Vector2.One;
                _tintVisual.Brush = _tintBrush;
                _rootContainer.Children.InsertAtTop(_tintVisual);

                _target.Root = _rootContainer;

                _uiSource = HwndSource.FromHwnd(_uiHwnd);
                _uiSource?.AddHook(UiWndProc);

                SyncBoundsAndZOrder(forceShow: IsWindowVisible(_uiHwnd));

                Log.Info($"Attached Windows.UI.Composition layered frosted glass (blur={ComputeBlurAmount(frostStrength):0.0}px, dark={isDark}).");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Windows.UI.Composition frosted glass unavailable.", ex);
                Dispose();
                return false;
            }
        }

        /// <summary>
        /// Updates blur radius, saturation, smoked tint color, and DWM dark shadow weight live at 120fps.
        /// </summary>
        public void Update(bool isDark, int frostStrength)
        {
            _isDark = isDark;
            _frostStrength = frostStrength;
            ApplyCompositionParameters();
        }

        /// <summary>
        /// Smoothly scales the native Composition frosted glass visibility (0.1 to 1.0) without putting Opacity &lt; 1
        /// on a HostBackdropBrush container (which would force an offscreen intermediate surface and break backdrop sampling on Win11).
        /// </summary>
        public void SetOpacity(double opacity)
        {
            _opacity = Math.Max(0.1, Math.Min(1.0, opacity));
            ApplyCompositionParameters();
        }

        private void ApplyCompositionParameters()
        {
            if (_disposed || _glassHwnd == IntPtr.Zero)
            {
                return;
            }

            try
            {
                uint useDark = _isDark ? 1u : 0u;
                DwmSetWindowAttribute(_glassHwnd, (int)DwmWindowAttributes.UseImmersiveDarkMode, ref useDark, sizeof(uint));

                float op = (float)_opacity;
                // Smoothly scale blur sigma & saturation down toward 0 / 1.0 as opacity decreases so glass fades cleanly without DComp artifacts
                float baseBlur = ComputeBlurAmount(_frostStrength);
                float effectiveBlur = Math.Max(0.5f, baseBlur * op * op);
                float baseSat = _isDark ? 1.24f : 1.10f;
                float effectiveSat = 1.0f + (baseSat - 1.0f) * op;

                if (_effectBrush != null)
                {
                    _effectBrush.Properties.InsertScalar("Blur.BlurAmount", effectiveBlur);
                    _effectBrush.Properties.InsertScalar("Sat.Saturation", effectiveSat);
                }

                if (_tintBrush != null)
                {
                    var baseTint = ComputeTintColor(_isDark, _frostStrength);
                    byte scaledAlpha = (byte)Math.Round(baseTint.A * op);
                    _tintBrush.Color = Windows.UI.Color.FromArgb(scaledAlpha, baseTint.R, baseTint.G, baseTint.B);
                }

                if (_rootContainer != null)
                {
                    _rootContainer.Opacity = 1.0f;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Couldn't update composition frost properties", ex);
            }
        }

        /// <summary>
        /// Synchronizes the glass backdrop's position, size, visibility, and Z-order directly behind the WPF window.
        /// </summary>
        public void SyncBoundsAndZOrder(bool forceShow = false)
        {
            if (_disposed || _uiHwnd == IntPtr.Zero || _glassHwnd == IntPtr.Zero)
            {
                return;
            }

            if (IsIconic(_uiHwnd) || (!forceShow && !IsWindowVisible(_uiHwnd)))
            {
                if (_glassVisible)
                {
                    _glassVisible = false;
                    SetWindowPos(_glassHwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpHideWindow);
                }
                return;
            }

            if (GetWindowRect(_uiHwnd, out var rect))
            {
                int w = Math.Max(1, rect.Right - rect.Left);
                int h = Math.Max(1, rect.Bottom - rect.Top);
                SyncGlassTo(rect.Left, rect.Top, w, h, forceZSync: true);
            }
        }

        private void SyncGlassTo(int x, int y, int w, int h, bool forceZSync)
        {
            bool uiTopmost = (GetWindowLong(_uiHwnd, GwlExStyle) & WsExTopmost) != 0;
            bool bandChanged = uiTopmost != _glassIsTopmost;
            if (bandChanged)
            {
                _glassIsTopmost = uiTopmost;
                SetWindowPos(_glassHwnd, uiTopmost ? HwndTopMost : HwndNoTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }

            if (!forceZSync && !bandChanged && _glassVisible && x == _lastX && y == _lastY && w == _lastW && h == _lastH)
            {
                return;
            }

            _glassVisible = true;
            _lastX = x;
            _lastY = y;
            _lastW = w;
            _lastH = h;
            SetWindowPos(_glassHwnd, _uiHwnd, x, y, w, h, SwpNoActivate | SwpShowWindow);
        }

        private IntPtr UiWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_disposed || _glassHwnd == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            switch (msg)
            {
                case WmWindowPosChanging:
                case WmWindowPosChanged:
                    if (lParam != IntPtr.Zero)
                    {
                        var pos = Marshal.PtrToStructure<WindowPos>(lParam);
                        if (IsIconic(_uiHwnd) || (!IsWindowVisible(_uiHwnd) && (pos.Flags & SwpShowWindow) == 0))
                        {
                            if (_glassVisible)
                            {
                                _glassVisible = false;
                                SetWindowPos(_glassHwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpHideWindow);
                            }
                        }
                        else if ((pos.Flags & SwpHideWindow) != 0)
                        {
                            if (_glassVisible)
                            {
                                _glassVisible = false;
                                SetWindowPos(_glassHwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpHideWindow);
                            }
                        }
                        else
                        {
                            bool isSizing = (pos.Flags & SwpNoSize) == 0;
                            // During resize, wait for WmWindowPosChanged so DComp swapchain resizes once instead of twice per frame;
                            // during pure dragging (SwpNoSize), keep syncing in WmWindowPosChanging for 120fps zero-lag lockstep!
                            if (msg == WmWindowPosChanging && isSizing)
                            {
                                break;
                            }

                            GetWindowRect(_uiHwnd, out var r);
                            int x = (pos.Flags & SwpNoMove) != 0 ? r.Left : pos.X;
                            int y = (pos.Flags & SwpNoMove) != 0 ? r.Top : pos.Y;
                            int cx = isSizing ? Math.Max(1, pos.Cx) : Math.Max(1, r.Right - r.Left);
                            int cy = isSizing ? Math.Max(1, pos.Cy) : Math.Max(1, r.Bottom - r.Top);
                            bool zChanged = (pos.Flags & 0x0004) == 0; // !SWP_NOZORDER
                            SyncGlassTo(x, y, cx, cy, forceZSync: zChanged);
                        }
                    }
                    break;

                case WmShowWindow:
                    SyncBoundsAndZOrder(forceShow: wParam != IntPtr.Zero);
                    break;

                case WmActivate:
                    SyncBoundsAndZOrder();
                    break;
            }

            return IntPtr.Zero;
        }

        private static float ComputeBlurAmount(int frostStrength)
        {
            // Crisp Plain Frame / Apple vibrancy blur sigma:
            // 0 -> 26px soft matte, 50 -> 20px balanced frost, 100 -> 14px crystal thin frost
            double v = Math.Max(0, Math.Min(100, frostStrength)) / 100.0;
            return (float)(26.0 - v * 12.0);
        }

        private static Windows.UI.Color ComputeTintColor(bool isDark, int frostStrength)
        {
            double v = Math.Max(0, Math.Min(100, frostStrength)) / 100.0;
            // Dark:  0 -> 94% deep obsidian, 35 -> 79% rich smoked glass (crisp over pure white web pages!), 100 -> 50% crystal dark glass
            // Light: 0 -> 90% matte snow,    50 -> 64% frosted snow,                                          100 -> 38% crystal snow
            byte alpha = isDark
                ? (byte)Math.Round((0.94 - v * 0.44) * 255.0)
                : (byte)Math.Round((0.90 - v * 0.52) * 255.0);
            return isDark
                ? Windows.UI.Color.FromArgb(alpha, 0x0E, 0x10, 0x15)
                : Windows.UI.Color.FromArgb(alpha, 0xF6, 0xF6, 0xF9);
        }

        private static void ConfigureGlassDwm(IntPtr hwnd, bool isDark, bool smallCorners, bool squareCorners)
        {
            uint useHostBackdrop = 1u;
            DwmSetWindowAttribute(hwnd, DwmwaUseHostBackdropBrush, ref useHostBackdrop, sizeof(uint));

            uint useDark = isDark ? 1u : 0u;
            DwmSetWindowAttribute(hwnd, (int)DwmWindowAttributes.UseImmersiveDarkMode, ref useDark, sizeof(uint));

            if (WindowFrameTheme.HasRoundedCorners)
            {
                var pref = squareCorners
                    ? DwmWindowCornerPreference.DoNotRound
                    : (smallCorners ? DwmWindowCornerPreference.RoundSmall : DwmWindowCornerPreference.Round);
                DwmApi.SetWindowCornerPreference(hwnd, pref);
                uint borderNone = DwmwaColorNone;
                DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderNone, sizeof(uint));
            }
        }

        private static IntPtr HandleGlassWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WmNcHitTest)
            {
                return HtTransparent;
            }
            if (msg == WmMouseActivate)
            {
                return MaNoActivate;
            }
            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        private static void EnsureWindowClassRegistered()
        {
            if (_classRegistered)
            {
                return;
            }

            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf(typeof(WndClassEx)),
                WndProc = GlassWndProc,
                Instance = GetModuleHandleW(null),
                ClassName = BackdropClassName
            };

            ushort atom = RegisterClassExW(ref wc);
            if (atom == 0 && Marshal.GetLastWin32Error() != 1410) // ERROR_CLASS_ALREADY_EXISTS
            {
                throw new InvalidOperationException($"RegisterClassExW failed with Win32 error {Marshal.GetLastWin32Error()}.");
            }
            _classRegistered = true;
        }

        private static void EnsureDispatcherQueue()
        {
            if (_dispatcherQueueController != null || Windows.System.DispatcherQueue.GetForCurrentThread() != null)
            {
                return;
            }

            var options = new DispatcherQueueOptions
            {
                Size = Marshal.SizeOf(typeof(DispatcherQueueOptions)),
                ThreadType = 2,    // DQTYPE_THREAD_CURRENT
                ApartmentType = 2  // DQTAT_COM_STA
            };
            int hr = CreateDispatcherQueueController(options, out var controller);
            if (hr != 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
            _dispatcherQueueController = controller;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            try { _uiSource?.RemoveHook(UiWndProc); } catch { }
            _uiSource = null;

            try { if (_target != null) _target.Root = null; } catch { }
            try { _tintVisual?.Dispose(); } catch { }
            try { _tintBrush?.Dispose(); } catch { }
            try { _blurVisual?.Dispose(); } catch { }
            try { _rootContainer?.Dispose(); } catch { }
            try { _effectBrush?.Dispose(); } catch { }
            try { _effectFactory?.Dispose(); } catch { }
            try { _hostBackdrop?.Dispose(); } catch { }
            try { _target?.Dispose(); } catch { }
            try { _compositor?.Dispose(); } catch { }

            if (_glassHwnd != IntPtr.Zero)
            {
                try { DestroyWindow(_glassHwnd); } catch { }
                _glassHwnd = IntPtr.Zero;
            }

            _tintVisual = null;
            _tintBrush = null;
            _blurVisual = null;
            _rootContainer = null;
            _effectBrush = null;
            _effectFactory = null;
            _hostBackdrop = null;
            _target = null;
            _compositor = null;
        }

        #region WinRT / Direct2D Effect Interop

        private enum GraphicsEffectPropertyMapping
        {
            Unknown = 0,
            Direct = 1
        }

        [ComImport]
        [Guid("29E691FA-4567-4DCA-B319-D0F207EB6807")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICompositorDesktopInterop
        {
            void CreateDesktopWindowTarget(
                IntPtr hwndTarget,
                [MarshalAs(UnmanagedType.Bool)] bool isTopmost,
                [MarshalAs(UnmanagedType.IUnknown)] out object result);
        }

        [ComImport]
        [Guid("2FC57384-A068-44D7-A331-30982FCF7177")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsEffectD2D1Interop
        {
            [PreserveSig]
            int GetEffectId(out Guid id);

            [PreserveSig]
            int GetNamedPropertyMapping(
                [MarshalAs(UnmanagedType.LPWStr)] string name,
                out uint index,
                out GraphicsEffectPropertyMapping mapping);

            [PreserveSig]
            int GetPropertyCount(out uint count);

            [PreserveSig]
            int GetProperty(
                uint index,
                out IntPtr value);

            [PreserveSig]
            int GetSource(
                uint index,
                out IGraphicsEffectSource source);

            [PreserveSig]
            int GetSourceCount(out uint count);
        }

        [ComImport]
        [Guid("629BDBC8-D932-4FF4-96B9-8D96C5C1E858")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyValueStatics
        {
            void GetIids();
            void GetRuntimeClassName();
            void GetTrustLevel();
            [PreserveSig] int CreateEmpty(out IntPtr pv);
            [PreserveSig] int CreateUInt8(byte v, out IntPtr pv);
            [PreserveSig] int CreateInt16(short v, out IntPtr pv);
            [PreserveSig] int CreateUInt16(ushort v, out IntPtr pv);
            [PreserveSig] int CreateInt32(int v, out IntPtr pv);
            [PreserveSig] int CreateUInt32(uint v, out IntPtr pv);
            [PreserveSig] int CreateInt64(long v, out IntPtr pv);
            [PreserveSig] int CreateUInt64(ulong v, out IntPtr pv);
            [PreserveSig] int CreateSingle(float v, out IntPtr pv);
        }

        private static class NativePropertyValueFactory
        {
            private static readonly Guid IidPropertyValueStatics = new Guid("629BDBC8-D932-4FF4-96B9-8D96C5C1E858");
            private static readonly Guid IidPropertyValue = new Guid("4BD682DD-7554-40E9-9A9B-82654EDE7E62");
            private static IPropertyValueStatics _statics;

            [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", CharSet = CharSet.Unicode)]
            private static extern int WindowsCreateString(string src, uint len, out IntPtr hstr);

            [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
            private static extern int WindowsDeleteString(IntPtr hstr);

            [DllImport("api-ms-win-core-winrt-l1-1-0.dll")]
            private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

            private static IPropertyValueStatics GetStatics()
            {
                if (_statics != null) return _statics;

                const string className = "Windows.Foundation.PropertyValue";
                int hr = WindowsCreateString(className, (uint)className.Length, out IntPtr hstr);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                try
                {
                    Guid iid = IidPropertyValueStatics;
                    hr = RoGetActivationFactory(hstr, ref iid, out IntPtr facPtr);
                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                    try
                    {
                        _statics = (IPropertyValueStatics)Marshal.GetObjectForIUnknown(facPtr);
                        return _statics;
                    }
                    finally
                    {
                        Marshal.Release(facPtr);
                    }
                }
                finally
                {
                    WindowsDeleteString(hstr);
                }
            }

            public static int CreateSingle(float value, out IntPtr propertyValuePtr)
            {
                propertyValuePtr = IntPtr.Zero;
                int hr = GetStatics().CreateSingle(value, out IntPtr inspectable);
                if (hr != 0 || inspectable == IntPtr.Zero) return hr != 0 ? hr : unchecked((int)0x80004005);
                return QueryIPropertyValue(inspectable, out propertyValuePtr);
            }

            public static int CreateUInt32(uint value, out IntPtr propertyValuePtr)
            {
                propertyValuePtr = IntPtr.Zero;
                int hr = GetStatics().CreateUInt32(value, out IntPtr inspectable);
                if (hr != 0 || inspectable == IntPtr.Zero) return hr != 0 ? hr : unchecked((int)0x80004005);
                return QueryIPropertyValue(inspectable, out propertyValuePtr);
            }

            private static int QueryIPropertyValue(IntPtr inspectable, out IntPtr propertyValuePtr)
            {
                try
                {
                    Guid iid = IidPropertyValue;
                    return Marshal.QueryInterface(inspectable, ref iid, out propertyValuePtr);
                }
                finally
                {
                    Marshal.Release(inspectable);
                }
            }
        }

        private sealed class D2DGaussianBlurEffect : IGraphicsEffect, IGraphicsEffectSource, IGraphicsEffectD2D1Interop
        {
            private static readonly Guid ClsidD2D1GaussianBlur = new Guid("1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5");

            public string Name { get; set; }
            public IGraphicsEffectSource Source { get; set; }
            public float BlurAmount { get; set; } = 18.0f;

            public int GetEffectId(out Guid id)
            {
                id = ClsidD2D1GaussianBlur;
                return 0;
            }

            public int GetNamedPropertyMapping(string name, out uint index, out GraphicsEffectPropertyMapping mapping)
            {
                if (string.Equals(name, nameof(BlurAmount), StringComparison.Ordinal))
                {
                    index = 0;
                    mapping = GraphicsEffectPropertyMapping.Direct;
                    return 0;
                }
                index = 0;
                mapping = GraphicsEffectPropertyMapping.Unknown;
                return unchecked((int)0x80070057);
            }

            public int GetPropertyCount(out uint count)
            {
                count = 3;
                return 0;
            }

            public int GetProperty(uint index, out IntPtr value)
            {
                switch (index)
                {
                    case 0: return NativePropertyValueFactory.CreateSingle(BlurAmount, out value);
                    case 1: return NativePropertyValueFactory.CreateUInt32(1u, out value); // D2D1_GAUSSIANBLUR_OPTIMIZATION_BALANCED
                    case 2: return NativePropertyValueFactory.CreateUInt32(1u, out value); // D2D1_BORDER_MODE_HARD
                    default:
                        value = IntPtr.Zero;
                        return unchecked((int)0x80070057);
                }
            }

            public int GetSource(uint index, out IGraphicsEffectSource source)
            {
                if (index != 0)
                {
                    source = null;
                    return unchecked((int)0x80070057);
                }
                source = Source;
                return 0;
            }

            public int GetSourceCount(out uint count)
            {
                count = 1;
                return 0;
            }
        }

        private sealed class D2DSaturationEffect : IGraphicsEffect, IGraphicsEffectSource, IGraphicsEffectD2D1Interop
        {
            private static readonly Guid ClsidD2D1Saturation = new Guid("5CB2D9CF-327D-459F-A0CE-40C0B2086BF7");

            public string Name { get; set; }
            public IGraphicsEffectSource Source { get; set; }
            public float Saturation { get; set; } = 1.2f;

            public int GetEffectId(out Guid id)
            {
                id = ClsidD2D1Saturation;
                return 0;
            }

            public int GetNamedPropertyMapping(string name, out uint index, out GraphicsEffectPropertyMapping mapping)
            {
                if (string.Equals(name, nameof(Saturation), StringComparison.Ordinal))
                {
                    index = 0;
                    mapping = GraphicsEffectPropertyMapping.Direct;
                    return 0;
                }
                index = 0;
                mapping = GraphicsEffectPropertyMapping.Unknown;
                return unchecked((int)0x80070057);
            }

            public int GetPropertyCount(out uint count)
            {
                count = 1;
                return 0;
            }

            public int GetProperty(uint index, out IntPtr value)
            {
                if (index != 0)
                {
                    value = IntPtr.Zero;
                    return unchecked((int)0x80070057);
                }
                return NativePropertyValueFactory.CreateSingle(Saturation, out value);
            }

            public int GetSource(uint index, out IGraphicsEffectSource source)
            {
                if (index != 0)
                {
                    source = null;
                    return unchecked((int)0x80070057);
                }
                source = Source;
                return 0;
            }

            public int GetSourceCount(out uint count)
            {
                count = 1;
                return 0;
            }
        }

        #endregion

        #region Native Interop

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct DispatcherQueueOptions
        {
            public int Size;
            public int ThreadType;
            public int ApartmentType;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPos
        {
            public IntPtr Hwnd;
            public IntPtr HwndInsertAfter;
            public int X;
            public int Y;
            public int Cx;
            public int Cy;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WndClassEx
        {
            public uint Size;
            public uint Style;
            public WndProcDelegate WndProc;
            public int ClsExtra;
            public int WndExtra;
            public IntPtr Instance;
            public IntPtr Icon;
            public IntPtr Cursor;
            public IntPtr Background;
            public string MenuName;
            public string ClassName;
            public IntPtr IconSm;
        }

        [DllImport("CoreMessaging.dll")]
        private static extern int CreateDispatcherQueueController(
            DispatcherQueueOptions options,
            [MarshalAs(UnmanagedType.IUnknown)] out object dispatcherQueueController);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string moduleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW(ref WndClassEx lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        #endregion
    }
}
