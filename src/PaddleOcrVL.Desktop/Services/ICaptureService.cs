using PaddleOcrVL.Desktop.Models;

namespace PaddleOcrVL.Desktop.Services;

public interface ICaptureService
{
    bool IsElevated { get; }
    Task<CaptureResult?> CaptureRegionAsync(bool hideAppWindow);
    Task<CaptureResult?> CaptureWindowInteractiveAsync(bool hideAppWindow);
    Task<CaptureResult?> CaptureClipboardImageAsync();
    Task<CaptureResult?> CaptureSpecificWindowAsync(nint hwnd, string label, bool hideAppWindow);
    IReadOnlyList<WindowCandidate> ListOpenWindows();
    void RegisterGlobalHotkeys(Action onRegionHotkey, Action onWindowHotkey);
    void UnregisterGlobalHotkeys();
}
