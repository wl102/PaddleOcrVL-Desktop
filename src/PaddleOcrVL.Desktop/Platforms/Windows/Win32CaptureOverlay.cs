using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PaddleOcrVL.Desktop.Models;

namespace PaddleOcrVL.Desktop.Platforms.Windows;

/// <summary>
/// Full-virtual-screen native Win32 double-buffered overlay supporting:
/// 1) Freeform rectangular region screenshot capture
/// 2) Interactive hover-to-highlight window picker capture
/// </summary>
internal static class Win32CaptureOverlay
{
    public sealed record RegionSelection(int X, int Y, int Width, int Height);

    public static RegionSelection? ShowRegionSelector(Bitmap fullScreenBitmap, int virtualX, int virtualY)
    {
        RegionSelection? result = null;

        RunOnStaThread(() =>
        {
            using var session = new OverlaySession(
                fullScreenBitmap,
                virtualX,
                virtualY,
                isWindowPicker: false,
                windowCandidates: Array.Empty<WindowCandidate>());

            session.Run();
            result = session.SelectedRegion;
        });

        return result;
    }

    public static WindowCandidate? ShowWindowPicker(
        Bitmap fullScreenBitmap,
        int virtualX,
        int virtualY,
        IReadOnlyList<WindowCandidate> candidates)
    {
        WindowCandidate? result = null;

        RunOnStaThread(() =>
        {
            using var session = new OverlaySession(
                fullScreenBitmap,
                virtualX,
                virtualY,
                isWindowPicker: true,
                windowCandidates: candidates);

            session.Run();
            result = session.SelectedWindow;
        });

        return result;
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            throw captured;
        }
    }

    private sealed class OverlaySession : IDisposable
    {
        private readonly Bitmap _originalBitmap;
        private readonly Bitmap _dimmedBitmap;
        private readonly int _virtualX;
        private readonly int _virtualY;
        private readonly int _width;
        private readonly int _height;
        private readonly bool _isWindowPicker;
        private readonly IReadOnlyList<WindowCandidate> _candidates;
        private readonly string _className;
        private readonly NativeMethods.WndProc _wndProc;

        private nint _hInstance;
        private nint _hwnd;
        private nint _cursor;
        private nint _origDc;
        private nint _origBmp;
        private nint _origOld;
        private nint _dimDc;
        private nint _dimBmp;
        private nint _dimOld;
        private nint _backDc;
        private nint _backBmp;
        private nint _backOld;
        private nint _font;

        private bool _dragging;
        private int _startX;
        private int _startY;
        private int _currX;
        private int _currY;
        private WindowCandidate? _hoveredWindow;

        public RegionSelection? SelectedRegion { get; private set; }
        public WindowCandidate? SelectedWindow { get; private set; }

        public OverlaySession(
            Bitmap originalBitmap,
            int virtualX,
            int virtualY,
            bool isWindowPicker,
            IReadOnlyList<WindowCandidate> windowCandidates)
        {
            _originalBitmap = originalBitmap;
            _dimmedBitmap = CreateDimmedCopy(originalBitmap);
            _virtualX = virtualX;
            _virtualY = virtualY;
            _width = originalBitmap.Width;
            _height = originalBitmap.Height;
            _isWindowPicker = isWindowPicker;
            _candidates = windowCandidates;
            _className = $"PaddleOcrVLOverlay_{Guid.NewGuid():N}";
            _wndProc = WindowProc;
        }

        public void Run()
        {
            _hInstance = NativeMethods.GetModuleHandle(null);
            _cursor = NativeMethods.LoadCursor(nint.Zero, _isWindowPicker ? NativeMethods.IDC_HAND : NativeMethods.IDC_CROSS);

            PrepareGdiResources();

            var wc = new NativeMethods.WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
                lpfnWndProc = _wndProc,
                hInstance = _hInstance,
                hCursor = _cursor,
                lpszClassName = _className
            };

            ushort atom = NativeMethods.RegisterClassEx(ref wc);
            if (atom == 0)
            {
                return;
            }

            try
            {
                _hwnd = NativeMethods.CreateWindowEx(
                    NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW,
                    _className,
                    "PaddleOCR-VL Capture Overlay",
                    NativeMethods.WS_POPUP | NativeMethods.WS_VISIBLE,
                    _virtualX,
                    _virtualY,
                    _width,
                    _height,
                    nint.Zero,
                    nint.Zero,
                    _hInstance,
                    nint.Zero);

                if (_hwnd == nint.Zero)
                {
                    return;
                }

                NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOW);
                NativeMethods.SetForegroundWindow(_hwnd);

                while (NativeMethods.GetMessage(out var msg, nint.Zero, 0, 0) > 0)
                {
                    NativeMethods.TranslateMessage(ref msg);
                    NativeMethods.DispatchMessage(ref msg);
                }
            }
            finally
            {
                NativeMethods.UnregisterClass(_className, _hInstance);
            }
        }

        private void PrepareGdiResources()
        {
            nint screenDc = NativeMethods.GetDC(nint.Zero);
            try
            {
                _origDc = NativeMethods.CreateCompatibleDC(screenDc);
                _origBmp = _originalBitmap.GetHbitmap();
                _origOld = NativeMethods.SelectObject(_origDc, _origBmp);

                _dimDc = NativeMethods.CreateCompatibleDC(screenDc);
                _dimBmp = _dimmedBitmap.GetHbitmap();
                _dimOld = NativeMethods.SelectObject(_dimDc, _dimBmp);

                _backDc = NativeMethods.CreateCompatibleDC(screenDc);
                _backBmp = NativeMethods.CreateCompatibleBitmap(screenDc, _width, _height);
                _backOld = NativeMethods.SelectObject(_backDc, _backBmp);

                _font = NativeMethods.CreateFont(
                    -16, 0, 0, 0, 600,
                    0, 0, 0, 1, 0, 0, 5, 0,
                    "Microsoft YaHei UI");
            }
            finally
            {
                NativeMethods.ReleaseDC(nint.Zero, screenDc);
            }
        }

        private nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
        {
            switch (msg)
            {
                case NativeMethods.WM_ERASEBKGND:
                    return 1;

                case NativeMethods.WM_SETCURSOR:
                    NativeMethods.SetCursor(_cursor);
                    return 1;

                case NativeMethods.WM_KEYDOWN:
                    if ((int)wParam == NativeMethods.VK_ESCAPE)
                    {
                        NativeMethods.DestroyWindow(hWnd);
                        return nint.Zero;
                    }
                    break;

                case NativeMethods.WM_RBUTTONDOWN:
                    NativeMethods.DestroyWindow(hWnd);
                    return nint.Zero;

                case NativeMethods.WM_LBUTTONDOWN:
                    HandleLeftButtonDown(hWnd, lParam);
                    return nint.Zero;

                case NativeMethods.WM_MOUSEMOVE:
                    HandleMouseMove(hWnd, lParam);
                    return nint.Zero;

                case NativeMethods.WM_LBUTTONUP:
                    HandleLeftButtonUp(hWnd, lParam);
                    return nint.Zero;

                case NativeMethods.WM_PAINT:
                    HandlePaint(hWnd);
                    return nint.Zero;

                case NativeMethods.WM_DESTROY:
                    NativeMethods.PostQuitMessage(0);
                    return nint.Zero;
            }

            return NativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void HandleLeftButtonDown(nint hWnd, nint lParam)
        {
            var (x, y) = ExtractCoords(lParam);

            if (_isWindowPicker)
            {
                UpdateHoveredWindow(x, y);
                if (_hoveredWindow is not null)
                {
                    SelectedWindow = _hoveredWindow;
                    NativeMethods.DestroyWindow(hWnd);
                }
                return;
            }

            _dragging = true;
            _startX = _currX = x;
            _startY = _currY = y;
            NativeMethods.SetCapture(hWnd);
            NativeMethods.InvalidateRect(hWnd, nint.Zero, false);
        }

        private void HandleMouseMove(nint hWnd, nint lParam)
        {
            var (x, y) = ExtractCoords(lParam);

            if (_isWindowPicker)
            {
                var prev = _hoveredWindow;
                UpdateHoveredWindow(x, y);
                if (!ReferenceEquals(prev, _hoveredWindow))
                {
                    NativeMethods.InvalidateRect(hWnd, nint.Zero, false);
                }
                return;
            }

            if (_dragging)
            {
                _currX = x;
                _currY = y;
                NativeMethods.InvalidateRect(hWnd, nint.Zero, false);
            }
        }

        private void HandleLeftButtonUp(nint hWnd, nint lParam)
        {
            if (_isWindowPicker || !_dragging)
            {
                return;
            }

            NativeMethods.ReleaseCapture();
            _dragging = false;

            var (x, y) = ExtractCoords(lParam);
            _currX = x;
            _currY = y;

            int left = Math.Clamp(Math.Min(_startX, _currX), 0, _width);
            int top = Math.Clamp(Math.Min(_startY, _currY), 0, _height);
            int right = Math.Clamp(Math.Max(_startX, _currX), 0, _width);
            int bottom = Math.Clamp(Math.Max(_startY, _currY), 0, _height);

            if (right - left >= 8 && bottom - top >= 8)
            {
                SelectedRegion = new RegionSelection(left, top, right - left, bottom - top);
            }

            NativeMethods.DestroyWindow(hWnd);
        }

        private void UpdateHoveredWindow(int localX, int localY)
        {
            int screenX = localX + _virtualX;
            int screenY = localY + _virtualY;

            WindowCandidate? hit = null;
            foreach (var win in _candidates)
            {
                if (screenX >= win.Left && screenX < win.Left + win.Width &&
                    screenY >= win.Top && screenY < win.Top + win.Height)
                {
                    hit = win;
                    break;
                }
            }

            _hoveredWindow = hit;
        }

        private void HandlePaint(nint hWnd)
        {
            nint hdc = NativeMethods.BeginPaint(hWnd, out var ps);
            try
            {
                // 1. Copy dimmed background to back buffer
                NativeMethods.BitBlt(_backDc, 0, 0, _width, _height, _dimDc, 0, 0, NativeMethods.SRCCOPY);

                if (_isWindowPicker)
                {
                    if (_hoveredWindow is not null)
                    {
                        int left = Math.Clamp(_hoveredWindow.Left - _virtualX, 0, _width);
                        int top = Math.Clamp(_hoveredWindow.Top - _virtualY, 0, _height);
                        int right = Math.Clamp(_hoveredWindow.Left + _hoveredWindow.Width - _virtualX, 0, _width);
                        int bottom = Math.Clamp(_hoveredWindow.Top + _hoveredWindow.Height - _virtualY, 0, _height);

                        if (right > left && bottom > top)
                        {
                            // Reveal bright window area
                            NativeMethods.BitBlt(_backDc, left, top, right - left, bottom - top, _origDc, left, top, NativeMethods.SRCCOPY);
                            DrawBorder(_backDc, left, top, right, bottom, NativeMethods.Rgb(16, 185, 129), 3);
                            DrawBadge(
                                _backDc,
                                left + 8,
                                Math.Max(8, top - 34),
                                $"窗口: {Truncate(_hoveredWindow.DisplayTitle, 44)} ({_hoveredWindow.Width}×{_hoveredWindow.Height})  |  左键识别 · 右键/ESC 取消",
                                NativeMethods.Rgb(6, 95, 70));
                        }
                    }
                    else
                    {
                        DrawTopBanner(_backDc, "移动鼠标悬停到目标窗口，左键点击立即 OCR 识别（右键或 ESC 取消）", NativeMethods.Rgb(6, 95, 70));
                    }
                }
                else
                {
                    if (_dragging)
                    {
                        int left = Math.Clamp(Math.Min(_startX, _currX), 0, _width);
                        int top = Math.Clamp(Math.Min(_startY, _currY), 0, _height);
                        int right = Math.Clamp(Math.Max(_startX, _currX), 0, _width);
                        int bottom = Math.Clamp(Math.Max(_startY, _currY), 0, _height);

                        if (right > left && bottom > top)
                        {
                            NativeMethods.BitBlt(_backDc, left, top, right - left, bottom - top, _origDc, left, top, NativeMethods.SRCCOPY);
                            DrawBorder(_backDc, left, top, right, bottom, NativeMethods.Rgb(37, 99, 235), 2);
                            DrawBadge(
                                _backDc,
                                left,
                                top >= 36 ? top - 34 : bottom + 6,
                                $"{right - left} × {bottom - top} px  |  松开左键识别",
                                NativeMethods.Rgb(30, 64, 175));
                        }
                    }
                    else
                    {
                        DrawTopBanner(_backDc, "按住鼠标左键拖动框选 OCR 区域（右键或 ESC 取消）", NativeMethods.Rgb(30, 64, 175));
                    }
                }

                // Present back buffer
                NativeMethods.BitBlt(hdc, 0, 0, _width, _height, _backDc, 0, 0, NativeMethods.SRCCOPY);
            }
            finally
            {
                NativeMethods.EndPaint(hWnd, ref ps);
            }
        }

        private void DrawTopBanner(nint dc, string text, uint bgColor)
        {
            int x = Math.Max(20, (_width - 560) / 2);
            DrawBadge(dc, x, 24, text, bgColor);
        }

        private void DrawBorder(nint dc, int left, int top, int right, int bottom, uint color, int thickness)
        {
            nint pen = NativeMethods.CreatePen(NativeMethods.PS_SOLID, thickness, color);
            nint oldPen = NativeMethods.SelectObject(dc, pen);
            nint oldBrush = NativeMethods.SelectObject(dc, NativeMethods.GetStockObject(NativeMethods.NULL_BRUSH));
            try
            {
                NativeMethods.Rectangle(dc, left, top, right, bottom);
            }
            finally
            {
                NativeMethods.SelectObject(dc, oldBrush);
                NativeMethods.SelectObject(dc, oldPen);
                NativeMethods.DeleteObject(pen);
            }
        }

        private void DrawBadge(nint dc, int x, int y, string text, uint bgColor)
        {
            nint oldFont = NativeMethods.SelectObject(dc, _font != nint.Zero ? _font : NativeMethods.GetStockObject(NativeMethods.DEFAULT_GUI_FONT));
            try
            {
                var measureRect = new NativeMethods.RECT { Left = 0, Top = 0, Right = 0, Bottom = 0 };
                // DT_CALCRECT = 0x0400 | DT_SINGLELINE = 0x0020
                NativeMethods.DrawText(dc, text, -1, ref measureRect, 0x0420);

                int padX = 12;
                int padY = 6;
                int w = measureRect.Width + padX * 2;
                int h = measureRect.Height + padY * 2;

                int clampedX = Math.Clamp(x, 8, Math.Max(8, _width - w - 8));
                int clampedY = Math.Clamp(y, 8, Math.Max(8, _height - h - 8));

                var bgRect = new NativeMethods.RECT
                {
                    Left = clampedX,
                    Top = clampedY,
                    Right = clampedX + w,
                    Bottom = clampedY + h
                };

                nint brush = NativeMethods.CreateSolidBrush(bgColor);
                try
                {
                    NativeMethods.FillRect(dc, ref bgRect, brush);
                }
                finally
                {
                    NativeMethods.DeleteObject(brush);
                }

                NativeMethods.SetBkMode(dc, NativeMethods.TRANSPARENT);
                NativeMethods.SetTextColor(dc, NativeMethods.Rgb(255, 255, 255));

                var textRect = new NativeMethods.RECT
                {
                    Left = clampedX + padX,
                    Top = clampedY + padY,
                    Right = clampedX + w - padX,
                    Bottom = clampedY + h - padY
                };
                NativeMethods.DrawText(dc, text, -1, ref textRect, 0x0020);
            }
            finally
            {
                NativeMethods.SelectObject(dc, oldFont);
            }
        }

        private static (int X, int Y) ExtractCoords(nint lParam)
        {
            int raw = unchecked((int)lParam.ToInt64());
            int x = (short)(raw & 0xFFFF);
            int y = (short)((raw >> 16) & 0xFFFF);
            return (x, y);
        }

        private static string Truncate(string text, int maxLen) =>
            text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";

        private static Bitmap CreateDimmedCopy(Bitmap source)
        {
            var dimmed = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(dimmed);
            g.DrawImage(source, 0, 0, source.Width, source.Height);
            using var brush = new SolidBrush(System.Drawing.Color.FromArgb(120, 0, 0, 0));
            g.FillRectangle(brush, 0, 0, source.Width, source.Height);
            return dimmed;
        }

        public void Dispose()
        {
            if (_origDc != nint.Zero)
            {
                NativeMethods.SelectObject(_origDc, _origOld);
                NativeMethods.DeleteObject(_origBmp);
                NativeMethods.DeleteDC(_origDc);
            }
            if (_dimDc != nint.Zero)
            {
                NativeMethods.SelectObject(_dimDc, _dimOld);
                NativeMethods.DeleteObject(_dimBmp);
                NativeMethods.DeleteDC(_dimDc);
            }
            if (_backDc != nint.Zero)
            {
                NativeMethods.SelectObject(_backDc, _backOld);
                NativeMethods.DeleteObject(_backBmp);
                NativeMethods.DeleteDC(_backDc);
            }
            if (_font != nint.Zero)
            {
                NativeMethods.DeleteObject(_font);
            }

            _dimmedBitmap.Dispose();
        }
    }
}
