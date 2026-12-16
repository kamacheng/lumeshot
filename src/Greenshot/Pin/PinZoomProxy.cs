using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Greenshot.Pin
{
    /// <summary>
    /// High-frame-rate Win32 atomic UpdateLayeredWindow zoom renderer for ImagePinWindow.
    /// Updates window position (X, Y), size (W, H), and bilinearly-resampled premultiplied BGRA pixels
    /// in a SINGLE atomic kernel transaction (~2-4ms/frame) — eliminating WPF/SetWindowPos 1-frame
    /// top-left teleports, right/bottom clipping flashes, and DropShadowEffect shader stalls during zoom.
    /// </summary>
    internal sealed unsafe class PinZoomProxy : IDisposable
    {
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsExTopMost = 0x00000008;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoActivate = 0x08000000;
        private const int SwHide = 0;
        private const int SwShowNa = 8;
        private const int UlwAlpha = 2;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);
        private static readonly IntPtr HwndNoTopMost = new IntPtr(-2);
        private const int MaxProxyDimension = 4096;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int Cx;
            public int Cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        // Pre-built 3-level premultiplied BGRA32 mipmap pyramid (eliminates downscale text shimmer)
        private uint[] _mip0;
        private int _m0w, _m0h;
        private uint[] _mip1;
        private int _m1w, _m1h;
        private uint[] _mip2;
        private int _m2w, _m2h;

        // Reusable Win32 layered HWND + DIBSection backbuffer
        private IntPtr _hwnd;
        private IntPtr _ownerHwnd;
        private IntPtr _memDc;
        private IntPtr _dib;
        private IntPtr _oldObj;
        private IntPtr _dibBits;
        private int _capW;
        private int _capH;
        private int[] _x0Lut;
        private uint[] _wxLut;
        private bool _visible;
        private bool _disposed;

        public bool IsVisible => _visible;
        public bool HasSource => _mip0 != null;

        public static bool CanRenderSize(int winW, int winH)
        {
            return winW > 0 && winH > 0 && winW <= MaxProxyDimension && winH <= MaxProxyDimension;
        }

        public void InvalidateSource()
        {
            _mip0 = null;
            _mip1 = null;
            _mip2 = null;
        }

        /// <summary>
        /// Releases temporary DIB buffers and mipmap arrays while idle so resting pins consume zero extra RAM.
        /// </summary>
        public void TrimMemory()
        {
            if (_visible) return;
            ReleaseDib();
            InvalidateSource();
            _x0Lut = null;
            _wxLut = null;
        }

        /// <summary>
        /// Captures a straight-ARGB Bitmap into a 3-level premultiplied BGRA32 mipmap pyramid (~3-9ms one-time cost).
        /// </summary>
        public void SetSourceBitmap(Bitmap source)
        {
            if (_disposed || source == null) return;
            int w = source.Width;
            int h = source.Height;
            if (w <= 0 || h <= 0) return;

            var mip0 = new uint[w * h];
            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                IntPtr scan0 = data.Scan0;
                int stride = data.Stride;
                fixed (uint* pDst = mip0)
                {
                    uint* dBase = pDst;
                    Parallel.For(0, h, y =>
                    {
                        byte* sRow = (byte*)scan0 + y * stride;
                        uint* dRow = dBase + y * w;
                        for (int x = 0; x < w; x++)
                        {
                            uint b = sRow[x * 4];
                            uint g = sRow[x * 4 + 1];
                            uint r = sRow[x * 4 + 2];
                            uint a = sRow[x * 4 + 3];
                            if (a == 255u)
                            {
                                dRow[x] = 0xFF000000u | (r << 16) | (g << 8) | b;
                            }
                            else if (a == 0u)
                            {
                                dRow[x] = 0u;
                            }
                            else
                            {
                                uint pb = (b * a + 127u) / 255u;
                                uint pg = (g * a + 127u) / 255u;
                                uint pr = (r * a + 127u) / 255u;
                                dRow[x] = (a << 24) | (pr << 16) | (pg << 8) | pb;
                            }
                        }
                    });
                }
            }
            finally
            {
                source.UnlockBits(data);
            }

            _mip0 = mip0;
            _m0w = w;
            _m0h = h;
            _mip1 = w >= 4 && h >= 4 ? BuildHalfMip(mip0, w, h, out _m1w, out _m1h) : null;
            _mip2 = _mip1 != null && _m1w >= 4 && _m1h >= 4 ? BuildHalfMip(_mip1, _m1w, _m1h, out _m2w, out _m2h) : null;
        }

        /// <summary>
        /// Renders one tear-free atomic frame at exact physical screen coordinates (winX, winY, imgW + pad*2, imgH + pad*2).
        /// </summary>
        public bool RenderFrame(
            IntPtr ownerHwnd,
            bool topmost,
            int winX,
            int winY,
            int imgW,
            int imgH,
            int padPx,
            bool showShadow,
            double opacity,
            double dpiScale,
            string hudText,
            uint rimArgb = 0x88FFFFFFu)
        {
            if (_disposed || _mip0 == null || imgW <= 0 || imgH <= 0) return false;

            int winW = imgW + padPx * 2;
            int winH = imgH + padPx * 2;
            if (!CanRenderSize(winW, winH)) return false;

            if (!EnsureWindow(ownerHwnd, topmost)) return false;
            if (!EnsureDib(winW, winH)) return false;

            // Choose mipmap level matching current downscale ratio (prevents text aliasing/shimmer!)
            double zoomRatio = (double)imgW / _m0w;
            uint[] src;
            int sw, sh;
            if (zoomRatio <= 0.30 && _mip2 != null)
            {
                src = _mip2; sw = _m2w; sh = _m2h;
            }
            else if (zoomRatio <= 0.56 && _mip1 != null)
            {
                src = _mip1; sw = _m1w; sh = _m1h;
            }
            else
            {
                src = _mip0; sw = _m0w; sh = _m0h;
            }

            uint* dst = (uint*)_dibBits;
            int stride = _capW;

            // 1. Render soft drop shadow (or clear transparent margins) ONLY on the thin padPx perimeter strips (~0.15ms)
            if (padPx > 0)
            {
                DrawPerimeterShadowOrClear(dst, stride, winW, winH, padPx, showShadow);
            }

            // 2. Multi-core SWAR bilinear resample of premultiplied image into (padPx, padPx, imgW, imgH) (~0.6ms)
            BlitBilinear(src, sw, sh, dst, stride, padPx, imgW, imgH);

            // 3. Crisp 1px optical rim matching ImagePinWindow's exact active/inactive/annotation/OCR border color
            DrawOpticalRim(dst, stride, padPx, imgW, imgH, rimArgb);
            DrawPinMark(_dibBits, stride, padPx, imgW, imgH, dpiScale);

            // 4. Keep the badge in sync with ImagePinWindow.MicroHud during the zoom handoff.
            if (!string.IsNullOrEmpty(hudText) && imgW >= (int)(66 * dpiScale) && imgH >= (int)(32 * dpiScale))
            {
                DrawMicroHudBadge(winX, winY, winW, winH, padPx, dpiScale, hudText);
            }

            // 5. Single atomic Win32 UpdateLayeredWindow: position + size + pixels in ONE DWM transaction!
            var ptDst = new POINT { X = winX, Y = winY };
            var szDst = new SIZE { Cx = winW, Cy = winH };
            var ptSrc = new POINT { X = 0, Y = 0 };
            byte alpha = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(opacity * 255.0)));
            var blend = new BLENDFUNCTION
            {
                BlendOp = 0,
                BlendFlags = 0,
                SourceConstantAlpha = alpha,
                AlphaFormat = 1 // AC_SRC_ALPHA
            };

            bool ok = UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref ptDst, ref szDst, _memDc, ref ptSrc, 0, ref blend, UlwAlpha);
            if (!_visible && ok)
            {
                SetWindowPos(_hwnd, topmost ? HwndTopMost : HwndNoTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
                ShowWindow(_hwnd, SwShowNa);
                _visible = true;
            }

            return ok;
        }

        public void Hide()
        {
            if (_visible && _hwnd != IntPtr.Zero)
            {
                ShowWindow(_hwnd, SwHide);
            }
            _visible = false;
        }

        private bool EnsureWindow(IntPtr ownerHwnd, bool topmost)
        {
            if (_hwnd != IntPtr.Zero && _ownerHwnd == ownerHwnd) return true;
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
                _visible = false;
            }

            _ownerHwnd = ownerHwnd;
            int exStyle = WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | (topmost ? WsExTopMost : 0);
            _hwnd = CreateWindowEx(exStyle, "STATIC", string.Empty, WsPopup, 0, 0, 1, 1, ownerHwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return _hwnd != IntPtr.Zero;
        }

        private bool EnsureDib(int reqW, int reqH)
        {
            if (_dib != IntPtr.Zero && _capW >= reqW && _capH >= reqH) return true;

            ReleaseDib();
            int newW = Math.Min(MaxProxyDimension, Math.Max(reqW, (int)(reqW * 1.25)));
            int newH = Math.Min(MaxProxyDimension, Math.Max(reqH, (int)(reqH * 1.25)));

            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                _memDc = CreateCompatibleDC(screenDc);
                if (_memDc == IntPtr.Zero) return false;
                var bmi = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = newW,
                    biHeight = -newH, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                };
                _dib = CreateDIBSection(screenDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
                if (_dib == IntPtr.Zero || _dibBits == IntPtr.Zero)
                {
                    ReleaseDib();
                    return false;
                }
                _oldObj = SelectObject(_memDc, _dib);
                _capW = newW;
                _capH = newH;
                return true;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ReleaseDib()
        {
            if (_memDc != IntPtr.Zero)
            {
                if (_oldObj != IntPtr.Zero)
                {
                    SelectObject(_memDc, _oldObj);
                    _oldObj = IntPtr.Zero;
                }
                DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            if (_dib != IntPtr.Zero)
            {
                DeleteObject(_dib);
                _dib = IntPtr.Zero;
            }
            _dibBits = IntPtr.Zero;
            _capW = 0;
            _capH = 0;
        }

        private static uint[] BuildHalfMip(uint[] src, int sw, int sh, out int dw, out int dh)
        {
            dw = Math.Max(1, sw / 2);
            dh = Math.Max(1, sh / 2);
            var dst = new uint[dw * dh];
            int dW = dw, dH = dh;
            fixed (uint* pSrc = src)
            fixed (uint* pDst = dst)
            {
                uint* sBase = pSrc;
                uint* dBase = pDst;
                Parallel.For(0, dH, y =>
                {
                    int sy = Math.Min(sh - 2, y * 2);
                    uint* r0 = sBase + sy * sw;
                    uint* r1 = r0 + sw;
                    uint* dr = dBase + y * dW;
                    for (int x = 0; x < dW; x++)
                    {
                        int sx = Math.Min(sw - 2, x * 2);
                        uint p00 = r0[sx], p10 = r0[sx + 1], p01 = r1[sx], p11 = r1[sx + 1];
                        uint rb = (((p00 & 0x00FF00FFu) + (p10 & 0x00FF00FFu) + (p01 & 0x00FF00FFu) + (p11 & 0x00FF00FFu) + 0x00020002u) >> 2) & 0x00FF00FFu;
                        uint ag = ((((p00 >> 8) & 0x00FF00FFu) + ((p10 >> 8) & 0x00FF00FFu) + ((p01 >> 8) & 0x00FF00FFu) + ((p11 >> 8) & 0x00FF00FFu) + 0x00020002u) >> 2) & 0x00FF00FFu;
                        dr[x] = rb | (ag << 8);
                    }
                });
            }
            return dst;
        }

        private void BlitBilinear(uint[] src, int sw, int sh, uint* dstBase, int dstStride, int pad, int imgW, int imgH)
        {
            if (_x0Lut == null || _x0Lut.Length < imgW)
            {
                _x0Lut = new int[imgW];
                _wxLut = new uint[imgW];
            }

            double scaleX = (double)sw / imgW;
            double scaleY = (double)sh / imgH;
            double maxFx = Math.Max(0.0, sw - 1.0001);
            double maxFy = Math.Max(0.0, sh - 1.0001);

            for (int x = 0; x < imgW; x++)
            {
                double fx = (x + 0.5) * scaleX - 0.5;
                if (fx < 0.0) fx = 0.0;
                else if (fx > maxFx) fx = maxFx;
                int ix = (int)fx;
                _x0Lut[x] = ix;
                _wxLut[x] = (uint)((fx - ix) * 256.0 + 0.5);
            }

            fixed (uint* pSrc = src)
            fixed (int* pX0 = _x0Lut)
            fixed (uint* pWx = _wxLut)
            {
                uint* sBase = pSrc;
                int* x0P = pX0;
                uint* wxP = pWx;

                Parallel.For(0, imgH, y =>
                {
                    double fy = (y + 0.5) * scaleY - 0.5;
                    if (fy < 0.0) fy = 0.0;
                    else if (fy > maxFy) fy = maxFy;
                    int iy = (int)fy;
                    uint wy = (uint)((fy - iy) * 256.0 + 0.5);
                    uint iwy = 256u - wy;

                    uint* r0 = sBase + iy * sw;
                    uint* r1 = (iy + 1 < sh) ? (r0 + sw) : r0;
                    uint* dr = dstBase + (y + pad) * dstStride + pad;

                    for (int x = 0; x < imgW; x++)
                    {
                        int ix = x0P[x];
                        uint wx = wxP[x];
                        uint iwx = 256u - wx;
                        int ix1 = (ix + 1 < sw) ? (ix + 1) : ix;

                        uint p00 = r0[ix], p10 = r0[ix1], p01 = r1[ix], p11 = r1[ix1];
                        uint w00 = (iwx * iwy) >> 8;
                        uint w10 = (wx * iwy) >> 8;
                        uint w01 = (iwx * wy) >> 8;
                        uint w11 = 256u - w00 - w10 - w01;

                        uint rb = ((p00 & 0x00FF00FFu) * w00 + (p10 & 0x00FF00FFu) * w10 + (p01 & 0x00FF00FFu) * w01 + (p11 & 0x00FF00FFu) * w11 + 0x00800080u) >> 8;
                        uint ag = (((p00 >> 8) & 0x00FF00FFu) * w00 + ((p10 >> 8) & 0x00FF00FFu) * w10 + ((p01 >> 8) & 0x00FF00FFu) * w01 + ((p11 >> 8) & 0x00FF00FFu) * w11 + 0x00800080u) >> 8;
                        dr[x] = (rb & 0x00FF00FFu) | ((ag & 0x00FF00FFu) << 8);
                    }
                });
            }
        }

        private static void DrawPerimeterShadowOrClear(uint* dst, int stride, int winW, int winH, int pad, bool showShadow)
        {
            int left = pad;
            int top = pad;
            int right = winW - pad - 1;
            int bottom = winH - pad - 1;
            double invPad = 1.0 / Math.Max(1, pad);
            // Match WPF DropShadowEffect (BlurRadius=16, ShadowDepth=3, Opacity=0.46) with slight downward bias
            double yShift = pad * 0.22;

            void FillRow(int y)
            {
                uint* row = dst + y * stride;
                if (!showShadow)
                {
                    if (y < top || y > bottom)
                    {
                        for (int x = 0; x < winW; x++) row[x] = 0u;
                    }
                    else
                    {
                        for (int x = 0; x < left; x++) row[x] = 0u;
                        for (int x = right + 1; x < winW; x++) row[x] = 0u;
                    }
                    return;
                }

                double dy = 0.0;
                if (y < top) dy = (top - y) + yShift;
                else if (y > bottom) dy = Math.Max(0.0, (y - bottom) - yShift);

                if (y < top || y > bottom)
                {
                    for (int x = 0; x < winW; x++)
                    {
                        double dx = x < left ? (left - x) : (x > right ? (x - right) : 0.0);
                        row[x] = ShadowPixel(dx, dy, invPad);
                    }
                }
                else
                {
                    for (int x = 0; x < left; x++)
                    {
                        row[x] = ShadowPixel(left - x, 0.0, invPad);
                    }
                    for (int x = right + 1; x < winW; x++)
                    {
                        row[x] = ShadowPixel(x - right, 0.0, invPad);
                    }
                }
            }

            for (int y = 0; y < top; y++) FillRow(y);
            for (int y = top; y <= bottom; y++) FillRow(y);
            for (int y = bottom + 1; y < winH; y++) FillRow(y);
        }

        // OuterGrid is hidden during wheel zoom. Paint the same corner on the output frame only.
        private static void DrawPinMark(IntPtr bits, int stride, int pad, int imageWidth, int imageHeight, double scale)
        {
            var (arm, stroke) = Styles.ViewfinderCorner.MeasurePixels(imageWidth, imageHeight, scale);
            for (int y = 0; y < arm + stroke; y++)
            {
                uint* row = (uint*)bits + (pad + y) * stride + pad;
                int end = y < stroke ? arm + stroke : stroke;
                for (int x = 0; x < end; x++) row[x] = 0xFFFF5031u;
            }
        }

        private static uint ShadowPixel(double dx, double dy, double invPad)
        {
            double t = Math.Sqrt(dx * dx + dy * dy) * invPad;
            if (t >= 1.0) return 0u;
            double falloff = 1.0 - t;
            uint a = (uint)(falloff * falloff * 88.0);
            return a << 24; // premultiplied black shadow (RGB=0, A=a)
        }

        private static void DrawOpticalRim(uint* dst, int stride, int pad, int imgW, int imgH, uint rimArgb)
        {
            uint rimAlpha = (rimArgb >> 24) & 0xFFu;
            if (imgW < 2 || imgH < 2 || rimAlpha == 0u) return;
            uint inv = 255u - rimAlpha;
            uint srcR = (((rimArgb >> 16) & 0xFFu) * rimAlpha + 127u) / 255u;
            uint srcG = (((rimArgb >> 8) & 0xFFu) * rimAlpha + 127u) / 255u;
            uint srcB = ((rimArgb & 0xFFu) * rimAlpha + 127u) / 255u;

            uint BlendRim(uint px)
            {
                uint b = ((px & 0xFFu) * inv) / 255u + srcB;
                uint g = (((px >> 8) & 0xFFu) * inv) / 255u + srcG;
                uint r = (((px >> 16) & 0xFFu) * inv) / 255u + srcR;
                uint a = (((px >> 24) & 0xFFu) * inv) / 255u + rimAlpha;
                if (b > 255u) b = 255u;
                if (g > 255u) g = 255u;
                if (r > 255u) r = 255u;
                if (a > 255u) a = 255u;
                return (a << 24) | (r << 16) | (g << 8) | b;
            }

            uint* topRow = dst + pad * stride + pad;
            uint* botRow = dst + (pad + imgH - 1) * stride + pad;
            for (int x = 0; x < imgW; x++)
            {
                topRow[x] = BlendRim(topRow[x]);
                botRow[x] = BlendRim(botRow[x]);
            }
            for (int y = 1; y < imgH - 1; y++)
            {
                uint* row = dst + (pad + y) * stride + pad;
                row[0] = BlendRim(row[0]);
                row[imgW - 1] = BlendRim(row[imgW - 1]);
            }
        }

        // Both renderers anchor the HUD to the visible portion of the same monitor.
        internal static Point GetHudOffset(int x, int y, int width, int height, int pad)
        {
            var center = new Point(x + width / 2, y + height / 2);
            var work = System.Windows.Forms.Screen.FromPoint(center).WorkingArea;
            return new Point(Math.Max(0, work.Left - x - pad), Math.Max(0, work.Top - y - pad));
        }

        private void DrawMicroHudBadge(int winX, int winY, int winW, int winH, int pad, double dpiScale, string text)
        {
            try
            {
                using var bmp = new Bitmap(_capW, _capH, _capW * 4, PixelFormat.Format32bppPArgb, _dibBits);
                using var g = Graphics.FromImage(bmp);
                g.CompositingMode = CompositingMode.SourceOver;
                g.CompositingQuality = CompositingQuality.HighSpeed;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                float fontSizePx = (float)(12.0 * dpiScale);
                using var font = new Font("Consolas", fontSizePx, FontStyle.Bold, GraphicsUnit.Pixel);
                var measured = g.MeasureString(text, font, 200, StringFormat.GenericTypographic);

                int padX = (int)Math.Round(7.0 * dpiScale);
                int padY = (int)Math.Round(3.0 * dpiScale);
                var offset = GetHudOffset(winX, winY, winW, winH, pad);
                int bx = pad + offset.X + (int)Math.Round(8.0 * dpiScale);
                int by = pad + offset.Y + (int)Math.Round(8.0 * dpiScale);
                int bw = (int)Math.Ceiling(measured.Width) + padX * 2;
                int bh = (int)Math.Ceiling(measured.Height) + padY * 2;
                if (bx + bw >= winW - pad || by + bh >= winH - pad) return;

                var badge = new Rectangle(bx, by, bw, bh);
                using (var bg = new SolidBrush(Color.FromArgb(0xFF, 0x1A, 0x1B, 0x1D)))
                {
                    g.FillRectangle(bg, badge);
                }
                using (var pen = new Pen(Color.FromArgb(0xFF, 0x45, 0x46, 0x48), 1f))
                {
                    g.DrawRectangle(pen, bx, by, bw - 1, bh - 1);
                }
                using (var fg = new SolidBrush(Color.FromArgb(0xFF, 0xF7, 0xF6, 0xF1)))
                {
                    g.DrawString(text, font, fg, bx + padX, by + padY, StringFormat.GenericTypographic);
                }
            }
            catch
            {
                // Non-fatal cosmetic badge draw
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Hide();
            ReleaseDib();
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
            InvalidateSource();
        }
    }
}
