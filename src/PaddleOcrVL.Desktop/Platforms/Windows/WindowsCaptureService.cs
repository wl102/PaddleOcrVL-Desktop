using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using PaddleOcrVL.Desktop.Models;
using PaddleOcrVL.Desktop.Services;
using WinRT.Interop;

namespace PaddleOcrVL.Desktop.Platforms.Windows;

public sealed class WindowsCaptureService : ICaptureService, IDisposable
{
    private readonly GlobalHotkeyManager _hotkeyManager = new();

    public bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public async Task<CaptureResult?> CaptureRegionAsync(bool hideAppWindow)
    {
        nint appHwnd = GetMainWindowHandle();
        if (hideAppWindow && appHwnd != nint.Zero)
        {
            NativeMethods.ShowWindow(appHwnd, NativeMethods.SW_HIDE);
            await Task.Delay(180);
        }

        try
        {
            return await Task.Run(() =>
            {
                var (bitmap, vx, vy) = CaptureVirtualScreen();
                using (bitmap)
                {
                    var selection = Win32CaptureOverlay.ShowRegionSelector(bitmap, vx, vy);
                    if (selection is null)
                    {
                        return null;
                    }

                    using var cropped = CropBitmap(bitmap, selection.X, selection.Y, selection.Width, selection.Height);
                    byte[] png = EncodePng(cropped);
                    return new CaptureResult(png, cropped.Width, cropped.Height, $"区域截图 ({cropped.Width}×{cropped.Height})");
                }
            });
        }
        finally
        {
            RestoreAppWindow(appHwnd, hideAppWindow);
        }
    }

    public async Task<CaptureResult?> CaptureWindowInteractiveAsync(bool hideAppWindow)
    {
        nint appHwnd = GetMainWindowHandle();
        if (hideAppWindow && appHwnd != nint.Zero)
        {
            NativeMethods.ShowWindow(appHwnd, NativeMethods.SW_HIDE);
            await Task.Delay(180);
        }

        try
        {
            return await Task.Run(() =>
            {
                var candidates = EnumerateVisibleWindows(appHwnd);
                var (bitmap, vx, vy) = CaptureVirtualScreen();
                using (bitmap)
                {
                    var picked = Win32CaptureOverlay.ShowWindowPicker(bitmap, vx, vy, candidates);
                    if (picked is null)
                    {
                        return null;
                    }

                    // Prefer PrintWindow (captures full unoccluded window), fallback to screen bitmap crop
                    using var windowBmp = TryCaptureWindowDirect(picked)
                        ?? CropScreenWindow(bitmap, vx, vy, picked);

                    if (windowBmp is null)
                    {
                        return null;
                    }

                    byte[] png = EncodePng(windowBmp);
                    return new CaptureResult(png, windowBmp.Width, windowBmp.Height, $"窗口: {picked.DisplayTitle}");
                }
            });
        }
        finally
        {
            RestoreAppWindow(appHwnd, hideAppWindow);
        }
    }

    public async Task<CaptureResult?> CaptureSpecificWindowAsync(nint hwnd, string label, bool hideAppWindow)
    {
        nint appHwnd = GetMainWindowHandle();
        if (hideAppWindow && appHwnd != nint.Zero)
        {
            NativeMethods.ShowWindow(appHwnd, NativeMethods.SW_HIDE);
            await Task.Delay(160);
        }

        try
        {
            return await Task.Run(() =>
            {
                if (NativeMethods.IsIconic(hwnd))
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                    Thread.Sleep(150);
                }

                var rect = GetAccurateWindowRect(hwnd);
                if (rect.Width < 10 || rect.Height < 10)
                {
                    return null;
                }

                var candidate = new WindowCandidate(hwnd, label, string.Empty, rect.Left, rect.Top, rect.Width, rect.Height);
                using var direct = TryCaptureWindowDirect(candidate);
                if (direct is not null)
                {
                    return new CaptureResult(EncodePng(direct), direct.Width, direct.Height, $"窗口: {label}");
                }

                // Fallback: bring to front and crop from virtual screen
                NativeMethods.SetForegroundWindow(hwnd);
                Thread.Sleep(150);
                var (screen, vx, vy) = CaptureVirtualScreen();
                using (screen)
                using (var cropped = CropScreenWindow(screen, vx, vy, candidate))
                {
                    return cropped is null
                        ? null
                        : new CaptureResult(EncodePng(cropped), cropped.Width, cropped.Height, $"窗口: {label}");
                }
            });
        }
        finally
        {
            RestoreAppWindow(appHwnd, hideAppWindow);
        }
    }

    public IReadOnlyList<WindowCandidate> ListOpenWindows() =>
        EnumerateVisibleWindows(GetMainWindowHandle());

    public Task<CaptureResult?> CaptureClipboardImageAsync()
    {
        return Task.Run<CaptureResult?>(() =>
        {
            if (!NativeMethods.OpenClipboard(nint.Zero))
            {
                return null;
            }

            try
            {
                uint pngFmt = NativeMethods.RegisterClipboardFormat("PNG");
                if (pngFmt != 0 && NativeMethods.IsClipboardFormatAvailable(pngFmt))
                {
                    nint hData = NativeMethods.GetClipboardData(pngFmt);
                    if (hData != nint.Zero)
                    {
                        nint ptr = NativeMethods.GlobalLock(hData);
                        if (ptr != nint.Zero)
                        {
                            try
                            {
                                int size = (int)NativeMethods.GlobalSize(hData);
                                if (size > 0)
                                {
                                    byte[] raw = new byte[size];
                                    Marshal.Copy(ptr, raw, 0, size);
                                    using var ms = new MemoryStream(raw);
                                    using var img = System.Drawing.Image.FromStream(ms);
                                    return new CaptureResult(raw, img.Width, img.Height, $"剪贴板图片 ({img.Width}×{img.Height})");
                                }
                            }
                            finally
                            {
                                NativeMethods.GlobalUnlock(hData);
                            }
                        }
                    }
                }

                if (NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_BITMAP))
                {
                    nint hBmp = NativeMethods.GetClipboardData(NativeMethods.CF_BITMAP);
                    if (hBmp != nint.Zero)
                    {
                        using var bmp = System.Drawing.Image.FromHbitmap(hBmp);
                        byte[] png = EncodePng(bmp);
                        return new CaptureResult(png, bmp.Width, bmp.Height, $"剪贴板图片 ({bmp.Width}×{bmp.Height})");
                    }
                }

                return null;
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        });
    }

    public void RegisterGlobalHotkeys(Action onRegionHotkey, Action onWindowHotkey)
    {
        nint hwnd = GetMainWindowHandle();
        if (hwnd != nint.Zero)
        {
            _hotkeyManager.Register(hwnd, onRegionHotkey, onWindowHotkey);
        }
    }

    public void UnregisterGlobalHotkeys() => _hotkeyManager.Unregister();

    public void Dispose() => _hotkeyManager.Dispose();

    private static nint GetMainWindowHandle()
    {
        try
        {
            var platformWindow = Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
            return platformWindow is null ? nint.Zero : WindowNative.GetWindowHandle(platformWindow);
        }
        catch
        {
            return nint.Zero;
        }
    }

    private static void RestoreAppWindow(nint appHwnd, bool wasHidden)
    {
        if (wasHidden && appHwnd != nint.Zero)
        {
            NativeMethods.ShowWindow(appHwnd, NativeMethods.SW_SHOW);
            NativeMethods.SetForegroundWindow(appHwnd);
        }
    }

    private static (Bitmap Bitmap, int VirtualX, int VirtualY) CaptureVirtualScreen()
    {
        int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        var bmp = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        nint destDc = g.GetHdc();
        nint srcDc = NativeMethods.GetDC(nint.Zero);
        try
        {
            NativeMethods.BitBlt(
                destDc, 0, 0, vw, vh,
                srcDc, vx, vy,
                NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT);
        }
        finally
        {
            NativeMethods.ReleaseDC(nint.Zero, srcDc);
            g.ReleaseHdc(destDc);
        }

        return (bmp, vx, vy);
    }

    private static List<WindowCandidate> EnumerateVisibleWindows(nint selfHwnd)
    {
        uint selfPid = (uint)Environment.ProcessId;
        var list = new List<WindowCandidate>();

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == selfHwnd || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
            {
                return true;
            }

            // Skip cloaked UWP / virtual desktop windows
            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            int titleLen = NativeMethods.GetWindowTextLength(hwnd);
            if (titleLen <= 0)
            {
                return true;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == selfPid)
            {
                return true;
            }

            var classSb = new StringBuilder(128);
            NativeMethods.GetClassName(hwnd, classSb, classSb.Capacity);
            string className = classSb.ToString();
            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow")
            {
                return true;
            }

            var rect = GetAccurateWindowRect(hwnd);
            if (rect.Width < 32 || rect.Height < 32)
            {
                return true;
            }

            var titleSb = new StringBuilder(titleLen + 1);
            NativeMethods.GetWindowText(hwnd, titleSb, titleSb.Capacity);
            string title = titleSb.ToString().Trim();
            if (string.IsNullOrEmpty(title))
            {
                return true;
            }

            string procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                // Ignore if process exited or protected
            }

            list.Add(new WindowCandidate(hwnd, title, procName, rect.Left, rect.Top, rect.Width, rect.Height));
            return true;
        }, nint.Zero);

        return list;
    }

    private static NativeMethods.RECT GetAccurateWindowRect(nint hwnd)
    {
        if (NativeMethods.DwmGetWindowAttribute(
                hwnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out NativeMethods.RECT dwmRect,
                Marshal.SizeOf<NativeMethods.RECT>()) == 0 &&
            dwmRect.Width > 0 && dwmRect.Height > 0)
        {
            return dwmRect;
        }

        NativeMethods.GetWindowRect(hwnd, out var rect);
        return rect;
    }

    private static Bitmap? TryCaptureWindowDirect(WindowCandidate win)
    {
        try
        {
            if (!NativeMethods.GetWindowRect(win.Handle, out var rawRect) || rawRect.Width <= 0 || rawRect.Height <= 0)
            {
                return null;
            }

            using var full = new Bitmap(rawRect.Width, rawRect.Height, PixelFormat.Format32bppArgb);
            bool ok;
            using (var g = Graphics.FromImage(full))
            {
                nint hdc = g.GetHdc();
                try
                {
                    ok = NativeMethods.PrintWindow(win.Handle, hdc, NativeMethods.PW_RENDERFULLCONTENT);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            if (!ok || IsMostlyBlank(full))
            {
                return null;
            }

            // Trim invisible DWM shadow margins using DWMWA_EXTENDED_FRAME_BOUNDS
            int cropX = Math.Clamp(win.Left - rawRect.Left, 0, Math.Max(0, full.Width - 1));
            int cropY = Math.Clamp(win.Top - rawRect.Top, 0, Math.Max(0, full.Height - 1));
            int cropW = Math.Clamp(win.Width, 1, full.Width - cropX);
            int cropH = Math.Clamp(win.Height, 1, full.Height - cropY);

            return CropBitmap(full, cropX, cropY, cropW, cropH);
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap? CropScreenWindow(Bitmap screen, int vx, int vy, WindowCandidate win)
    {
        int x = Math.Clamp(win.Left - vx, 0, screen.Width);
        int y = Math.Clamp(win.Top - vy, 0, screen.Height);
        int right = Math.Clamp(win.Left + win.Width - vx, 0, screen.Width);
        int bottom = Math.Clamp(win.Top + win.Height - vy, 0, screen.Height);
        if (right - x < 4 || bottom - y < 4)
        {
            return null;
        }

        return CropBitmap(screen, x, y, right - x, bottom - y);
    }

    private static Bitmap CropBitmap(Bitmap source, int x, int y, int width, int height)
    {
        var rect = new Rectangle(x, y, width, height);
        return source.Clone(rect, PixelFormat.Format32bppArgb);
    }

    private static bool IsMostlyBlank(Bitmap bmp)
    {
        // Quick 25-point grid sample to detect black/transparent PrintWindow failure
        int nonBlack = 0;
        for (int iy = 1; iy <= 5; iy++)
        {
            int py = Math.Clamp(bmp.Height * iy / 6, 0, bmp.Height - 1);
            for (int ix = 1; ix <= 5; ix++)
            {
                int px = Math.Clamp(bmp.Width * ix / 6, 0, bmp.Width - 1);
                var c = bmp.GetPixel(px, py);
                if (c.A > 0 && (c.R > 4 || c.G > 4 || c.B > 4))
                {
                    nonBlack++;
                }
            }
        }
        return nonBlack == 0;
    }

    private static byte[] EncodePng(System.Drawing.Image bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }
}
