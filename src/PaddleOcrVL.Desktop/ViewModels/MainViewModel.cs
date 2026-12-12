using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PaddleOcrVL.Desktop.Models;
using PaddleOcrVL.Desktop.Services;

namespace PaddleOcrVL.Desktop.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ModelDownloadService _downloadService;
    private readonly LlamaServerService _serverService;
    private readonly PaddleOcrClient _ocrClient;
    private readonly ICaptureService _captureService;

    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _ocrCts;
    private byte[]? _currentImageBytes;

    public ObservableCollection<OcrTaskMode> TaskModes { get; } = new(OcrTaskMode.All);

    public List<string> DownloadSourceNames { get; } =
    [
        "ModelScope 魔搭（国内推荐）",
        "HF-Mirror（镜像）",
        "HuggingFace 官方"
    ];

    public List<string> BackendNames { get; } =
    [
        "Vulkan GPU 加速（推荐 · 39MB）",
        "CPU 通用模式（无独显 · 26MB）"
    ];

    [ObservableProperty]
    public partial OcrTaskMode SelectedTaskMode { get; set; }

    [ObservableProperty]
    public partial int SelectedDownloadSourceIndex { get; set; }

    [ObservableProperty]
    public partial int SelectedBackendIndex { get; set; }

    [ObservableProperty]
    public partial bool UseFastQuantizedModel { get; set; }

    [ObservableProperty]
    public partial bool AutoCopyResult { get; set; }

    [ObservableProperty]
    public partial bool HideWindowDuringCapture { get; set; }

    [ObservableProperty]
    public partial bool IsElevated { get; set; }

    [ObservableProperty]
    public partial bool IsSetupPanelVisible { get; set; }

    [ObservableProperty]
    public partial bool IsAllAssetsReady { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotDownloading))]
    public partial bool IsDownloading { get; set; }

    public bool IsNotDownloading => !IsDownloading;

    [ObservableProperty]
    public partial double DownloadProgress { get; set; }

    [ObservableProperty]
    public partial string DownloadStatusText { get; set; }

    [ObservableProperty]
    public partial string EngineComponentBadge { get; set; }

    [ObservableProperty]
    public partial string ModelComponentBadge { get; set; }

    [ObservableProperty]
    public partial string MmprojComponentBadge { get; set; }

    [ObservableProperty]
    public partial bool IsEngineReady { get; set; }

    [ObservableProperty]
    public partial bool IsEngineStarting { get; set; }

    [ObservableProperty]
    public partial string EngineStatusText { get; set; }

    [ObservableProperty]
    public partial Color EngineStatusColor { get; set; }

    [ObservableProperty]
    public partial bool IsRecognizing { get; set; }

    [ObservableProperty]
    public partial ImageSource? PreviewImage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyPreview))]
    public partial bool HasPreviewImage { get; set; }

    public bool ShowEmptyPreview => !HasPreviewImage;

    [ObservableProperty]
    public partial string CaptureInfoText { get; set; }

    [ObservableProperty]
    public partial string OcrResultText { get; set; }

    [ObservableProperty]
    public partial string ResultMetaText { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; }

    public MainViewModel(
        SettingsService settingsService,
        ModelDownloadService downloadService,
        LlamaServerService serverService,
        PaddleOcrClient ocrClient,
        ICaptureService captureService)
    {
        _settingsService = settingsService;
        _downloadService = downloadService;
        _serverService = serverService;
        _ocrClient = ocrClient;
        _captureService = captureService;

        SelectedTaskMode = OcrTaskMode.Text;
        DownloadStatusText = "尚未下载本地模型与推理引擎（安装包不包含模型文件，需在线下载约 1.7 GB）";
        EngineComponentBadge = "未下载";
        ModelComponentBadge = "未下载";
        MmprojComponentBadge = "未下载";
        EngineStatusText = "等待下载模型";
        EngineStatusColor = Color.FromArgb("#EF4444");
        CaptureInfoText = "点击上方「区域截图」或「选择窗口」开始识别，支持全局快捷键 Alt+A / Alt+W";
        OcrResultText = string.Empty;
        ResultMetaText = "等待识别";
        StatusMessage = "就绪";

        var s = _settingsService.Current;
        SelectedDownloadSourceIndex = (int)s.ModelDownloadSource;
        SelectedBackendIndex = (int)s.ComputeBackend;
        UseFastQuantizedModel = s.UseFastQuantizedModel;
        AutoCopyResult = s.AutoCopyResult;
        HideWindowDuringCapture = s.HideWindowDuringCapture;
        IsElevated = _captureService.IsElevated;

        RefreshAssetStatus();
        IsSetupPanelVisible = !IsAllAssetsReady;
    }

    partial void OnSelectedDownloadSourceIndexChanged(int value)
    {
        _settingsService.Current.ModelDownloadSource = (DownloadSource)Math.Clamp(value, 0, 2);
        _settingsService.Save();
    }

    partial void OnSelectedBackendIndexChanged(int value)
    {
        var newBackend = (ComputeBackend)Math.Clamp(value, 0, 1);
        if (_settingsService.Current.ComputeBackend == newBackend)
        {
            return;
        }

        _settingsService.Current.ComputeBackend = newBackend;
        _settingsService.Save();

        _serverService.Stop();
        IsEngineReady = false;
        RefreshAssetStatus();

        if (IsAllAssetsReady)
        {
            _ = StartEngineAsync();
        }
        else
        {
            IsSetupPanelVisible = true;
            UpdateEngineStatus("需下载对应后端引擎", "#F59E0B");
        }
    }

    partial void OnUseFastQuantizedModelChanged(bool value)
    {
        if (_settingsService.Current.UseFastQuantizedModel == value)
        {
            return;
        }

        _settingsService.Current.UseFastQuantizedModel = value;
        _settingsService.Save();

        if (IsAllAssetsReady)
        {
            _serverService.Stop();
            IsEngineReady = false;
            _ = StartEngineAsync();
        }
    }

    partial void OnAutoCopyResultChanged(bool value)
    {
        _settingsService.Current.AutoCopyResult = value;
        _settingsService.Save();
    }

    partial void OnHideWindowDuringCaptureChanged(bool value)
    {
        _settingsService.Current.HideWindowDuringCapture = value;
        _settingsService.Save();
    }

    public async Task InitializeAsync()
    {
        _captureService.RegisterGlobalHotkeys(
            onRegionHotkey: () => MainThread.BeginInvokeOnMainThread(() => _ = CaptureRegionAsync()),
            onWindowHotkey: () => MainThread.BeginInvokeOnMainThread(() => _ = CaptureWindowInteractiveAsync()));

        RefreshAssetStatus();
        if (IsAllAssetsReady)
        {
            await StartEngineAsync();
        }
        else
        {
            IsSetupPanelVisible = true;
            UpdateEngineStatus("未下载模型", "#EF4444");
        }
    }

    public void Shutdown()
    {
        _downloadCts?.Cancel();
        _ocrCts?.Cancel();
        _captureService.UnregisterGlobalHotkeys();
        _serverService.Stop();
    }

    public void RefreshAssetStatus()
    {
        var (engineReady, modelReady, mmprojReady) = _downloadService.GetComponentStatus(_settingsService.Current);
        EngineComponentBadge = engineReady ? "已就绪" : "待下载 (~39MB)";
        ModelComponentBadge = modelReady ? "已就绪" : "待下载 (~892MB)";
        MmprojComponentBadge = mmprojReady ? "已就绪" : "待下载 (~841MB)";
        IsAllAssetsReady = engineReady && modelReady && mmprojReady;

        if (IsAllAssetsReady && !IsDownloading)
        {
            DownloadProgress = 1.0;
            DownloadStatusText = $"模型已就绪，存放目录：{AppPaths.GetModelsDir(_settingsService.Current)}";
        }
    }

    [RelayCommand]
    private void SelectTaskMode(OcrTaskMode mode)
    {
        SelectedTaskMode = mode;
        StatusMessage = $"已切换识别模式：{mode.DisplayName}（{mode.Hint}）";
    }

    [RelayCommand]
    private void ToggleSetupPanel()
    {
        RefreshAssetStatus();
        IsSetupPanelVisible = !IsSetupPanelVisible;
    }

    [RelayCommand]
    private async Task StartDownloadAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        IsDownloading = true;
        DownloadProgress = 0;
        _downloadCts = new CancellationTokenSource();

        var progress = new Progress<DownloadProgressInfo>(info =>
        {
            DownloadProgress = info.OverallProgress;
            DownloadStatusText = info.StatusText;
            StatusMessage = info.StatusText;
            RefreshAssetStatus();
        });

        try
        {
            UpdateEngineStatus("正在下载模型...", "#F59E0B");
            await _downloadService.DownloadAllAsync(_settingsService.Current, progress, _downloadCts.Token);
            RefreshAssetStatus();

            if (IsAllAssetsReady)
            {
                StatusMessage = "下载完成，正在启动本地推理引擎...";
                await StartEngineAsync();
                if (IsEngineReady)
                {
                    IsSetupPanelVisible = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            DownloadStatusText = "下载已暂停（支持断点续传，点击「一键下载」可继续）";
            StatusMessage = "已暂停下载";
            UpdateEngineStatus("下载已暂停", "#F59E0B");
        }
        catch (Exception ex)
        {
            DownloadStatusText = $"下载失败：{ex.Message}";
            StatusMessage = "下载失败，可切换下载源后重试";
            UpdateEngineStatus("下载失败", "#EF4444");
        }
        finally
        {
            IsDownloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            RefreshAssetStatus();
        }
    }

    [RelayCommand]
    private void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    [RelayCommand]
    private async Task StartEngineAsync()
    {
        if (IsEngineStarting)
        {
            return;
        }

        RefreshAssetStatus();
        if (!IsAllAssetsReady)
        {
            IsSetupPanelVisible = true;
            StatusMessage = "请先下载推理引擎与 PaddleOCR-VL-1.8 模型";
            return;
        }

        IsEngineStarting = true;
        IsEngineReady = false;
        UpdateEngineStatus("引擎启动中...", "#F59E0B");

        var progress = new Progress<string>(msg =>
        {
            StatusMessage = msg;
            EngineStatusText = msg;
        });

        try
        {
            await _serverService.EnsureStartedAsync(_settingsService.Current, progress);
            IsEngineReady = true;
            string backendLabel = _settingsService.Current.ComputeBackend == ComputeBackend.VulkanGpu ? "Vulkan GPU" : "CPU";
            string quantLabel = _serverService.IsUsingQuantizedModel ? "Q4极速" : "BF16";
            UpdateEngineStatus($"就绪 ({backendLabel}·{quantLabel})", "#10B981");
            StatusMessage = $"本地 PaddleOCR-VL-1.8 已就绪（{backendLabel} · {quantLabel} · 端口 {_serverService.ActivePort}），按 Alt+A / Alt+W 即可识别";
        }
        catch (Exception ex)
        {
            IsEngineReady = false;
            UpdateEngineStatus("引擎启动失败", "#EF4444");
            StatusMessage = ex.Message;
            IsSetupPanelVisible = true;
        }
        finally
        {
            IsEngineStarting = false;
        }
    }

    [RelayCommand]
    private async Task CaptureRegionAsync()
    {
        if (IsRecognizing)
        {
            return;
        }

        StatusMessage = "请拖动鼠标框选要识别的区域（ESC 或右键取消）...";
        var capture = await _captureService.CaptureRegionAsync(HideWindowDuringCapture);
        if (capture is null)
        {
            StatusMessage = "已取消区域截图";
            return;
        }

        await HandleCapturedImageAsync(capture);
    }

    [RelayCommand]
    private async Task CaptureWindowInteractiveAsync()
    {
        if (IsRecognizing)
        {
            return;
        }

        StatusMessage = "请将鼠标移至目标窗口并点击左键（ESC 或右键取消）...";
        var capture = await _captureService.CaptureWindowInteractiveAsync(HideWindowDuringCapture);
        if (capture is null)
        {
            StatusMessage = "已取消窗口选择";
            return;
        }

        await HandleCapturedImageAsync(capture);
    }

    [RelayCommand]
    private async Task PickWindowFromListAsync()
    {
        if (IsRecognizing)
        {
            return;
        }

        var windows = _captureService.ListOpenWindows();
        if (windows.Count == 0)
        {
            StatusMessage = "未检测到其他可捕获窗口";
            return;
        }

        var page = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (page is null)
        {
            return;
        }

        string[] labels = windows.Select((w, i) => $"{i + 1}. {w.DisplayTitle} ({w.Width}×{w.Height})").ToArray();
        string? choice = await page.DisplayActionSheet("选择要直接 OCR 识别的窗口", "取消", null, labels);
        if (string.IsNullOrEmpty(choice) || choice == "取消")
        {
            return;
        }

        int idx = Array.IndexOf(labels, choice);
        if (idx < 0 || idx >= windows.Count)
        {
            return;
        }

        var selected = windows[idx];
        var capture = await _captureService.CaptureSpecificWindowAsync(
            selected.Handle,
            selected.DisplayTitle,
            HideWindowDuringCapture);

        if (capture is not null)
        {
            await HandleCapturedImageAsync(capture);
        }
    }

    [RelayCommand]
    private async Task PasteClipboardAsync()
    {
        if (IsRecognizing)
        {
            return;
        }

        var capture = await _captureService.CaptureClipboardImageAsync();
        if (capture is null)
        {
            StatusMessage = "剪贴板中未找到图片";
            return;
        }

        await HandleCapturedImageAsync(capture);
    }

    [RelayCommand]
    private async Task OpenImageFileAsync()
    {
        if (IsRecognizing)
        {
            return;
        }

        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "选择要识别的图片",
                FileTypes = FilePickerFileType.Images
            });

            if (result is null)
            {
                return;
            }

            byte[] bytes = await File.ReadAllBytesAsync(result.FullPath);
            using var ms = new MemoryStream(bytes);
            using var img = System.Drawing.Image.FromStream(ms);
            var capture = new CaptureResult(bytes, img.Width, img.Height, $"本地图片: {result.FileName} ({img.Width}×{img.Height})");
            await HandleCapturedImageAsync(capture);
        }
        catch (Exception ex)
        {
            StatusMessage = $"打开图片失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void CancelOcr()
    {
        _ocrCts?.Cancel();
    }

    [RelayCommand]
    private async Task ReRunOcrAsync()
    {
        if (_currentImageBytes is null || IsRecognizing)
        {
            return;
        }

        await RecognizeCurrentImageAsync();
    }

    [RelayCommand]
    private async Task CopyResultAsync()
    {
        if (string.IsNullOrEmpty(OcrResultText))
        {
            StatusMessage = "当前没有可复制的识别结果";
            return;
        }

        await Clipboard.Default.SetTextAsync(OcrResultText);
        StatusMessage = $"已复制 {OcrResultText.Length} 个字符到剪贴板";
    }

    [RelayCommand]
    private async Task ExportResultAsync()
    {
        if (string.IsNullOrEmpty(OcrResultText))
        {
            StatusMessage = "当前没有可导出的识别结果";
            return;
        }

        try
        {
            string ext = SelectedTaskMode.Key == OcrTaskMode.Table.Key ? "md" : "txt";
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PaddleOcrVL-Exports");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"OCR_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}");
            await File.WriteAllTextAsync(file, OcrResultText);
            StatusMessage = $"已导出到：{file}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"导出失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void ClearResult()
    {
        OcrResultText = string.Empty;
        ResultMetaText = "已清空";
        StatusMessage = "已清空识别结果";
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AppPaths.BaseDataDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"无法打开目录：{ex.Message}";
        }
    }

    private async Task HandleCapturedImageAsync(CaptureResult capture)
    {
        _currentImageBytes = capture.PngBytes;
        PreviewImage = ImageSource.FromStream(() => new MemoryStream(capture.PngBytes));
        HasPreviewImage = true;
        CaptureInfoText = capture.SourceLabel;

        await RecognizeCurrentImageAsync();
    }

    private async Task RecognizeCurrentImageAsync()
    {
        if (_currentImageBytes is null)
        {
            return;
        }

        if (!IsAllAssetsReady)
        {
            IsSetupPanelVisible = true;
            StatusMessage = "已捕获图片！请先点击上方「一键下载」完成模型下载后即可识别。";
            ResultMetaText = "等待下载模型";
            return;
        }

        if (!IsEngineReady)
        {
            await StartEngineAsync();
            if (!IsEngineReady)
            {
                return;
            }
        }

        _ocrCts?.Cancel();
        _ocrCts = new CancellationTokenSource();
        IsRecognizing = true;
        OcrResultText = string.Empty;
        ResultMetaText = $"正在识别（{SelectedTaskMode.DisplayName}模式）...";
        StatusMessage = ResultMetaText;

        try
        {
            var result = await _ocrClient.RecognizeStreamAsync(
                _serverService.BaseUrl,
                _currentImageBytes,
                SelectedTaskMode,
                _settingsService.Current,
                onPartialText: partial => MainThread.BeginInvokeOnMainThread(() =>
                {
                    OcrResultText = partial;
                    ResultMetaText = $"流式识别中... 已输出 {partial.Length} 字符";
                }),
                _ocrCts.Token);

            OcrResultText = result.Text;
            string guardNote = result.StoppedByRepetitionGuard ? " · 已自动防复读截断" : string.Empty;
            ResultMetaText = $"首字 {result.FirstTokenLatency.TotalSeconds:0.00}s · 总耗时 {result.Elapsed.TotalSeconds:0.00}s · {result.Text.Length} 字符{guardNote}";

            if (AutoCopyResult && !string.IsNullOrWhiteSpace(result.Text))
            {
                await Clipboard.Default.SetTextAsync(result.Text);
                StatusMessage = $"识别完成（{result.Elapsed.TotalSeconds:0.00}s），结果已自动复制到剪贴板";
            }
            else
            {
                StatusMessage = $"识别完成（{result.Elapsed.TotalSeconds:0.00}s）";
            }
        }
        catch (OperationCanceledException)
        {
            ResultMetaText = $"已手动停止 · 当前保留 {OcrResultText.Length} 字符";
            StatusMessage = "已停止识别";
        }
        catch (Exception ex)
        {
            ResultMetaText = "识别出错";
            StatusMessage = $"识别失败：{ex.Message}";
        }
        finally
        {
            IsRecognizing = false;
        }
    }

    private void UpdateEngineStatus(string text, string hexColor)
    {
        EngineStatusText = text;
        EngineStatusColor = Color.FromArgb(hexColor);
    }
}
