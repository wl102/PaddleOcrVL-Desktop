using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using PaddleOcrVL.Desktop.Models;

namespace PaddleOcrVL.Desktop.Services;

public sealed class ModelDownloadService
{
    private const string LlamaCppTag = "b13171";

    private readonly HttpClient _httpClient;

    public ModelDownloadService()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            UseProxy = true
        };
        _httpClient = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PaddleOcrVL-Desktop/1.0");
    }

    public bool IsEngineReady(ComputeBackend backend) =>
        File.Exists(AppPaths.GetLlamaServerPath(backend));

    public bool IsModelReady(AppSettings settings) =>
        IsFileComplete(AppPaths.GetModelFilePath(settings), AppPaths.ExpectedModelSize) &&
        IsFileComplete(AppPaths.GetMmprojFilePath(settings), AppPaths.ExpectedMmprojSize);

    public bool IsAllReady(AppSettings settings) =>
        IsEngineReady(settings.ComputeBackend) && IsModelReady(settings);

    public (bool EngineReady, bool ModelReady, bool MmprojReady) GetComponentStatus(AppSettings settings) =>
    (
        IsEngineReady(settings.ComputeBackend),
        IsFileComplete(AppPaths.GetModelFilePath(settings), AppPaths.ExpectedModelSize),
        IsFileComplete(AppPaths.GetMmprojFilePath(settings), AppPaths.ExpectedMmprojSize)
    );

    public async Task DownloadAllAsync(
        AppSettings settings,
        IProgress<DownloadProgressInfo> progress,
        CancellationToken cancellationToken)
    {
        const int totalSteps = 3;

        // Step 1: Download & extract llama.cpp Windows runtime
        if (!IsEngineReady(settings.ComputeBackend))
        {
            await DownloadEngineAsync(settings, progress, 1, totalSteps, cancellationToken);
        }

        // Step 2: Download PaddleOCR-VL-1.8 GGUF main weights
        var modelPath = AppPaths.GetModelFilePath(settings);
        if (!IsFileComplete(modelPath, AppPaths.ExpectedModelSize))
        {
            var urls = GetModelUrls(settings.ModelDownloadSource, AppPaths.ModelFileName);
            await DownloadWithFallbackAsync(
                urls,
                modelPath,
                AppPaths.ModelFileName,
                AppPaths.ExpectedModelSize,
                stepIndex: 2,
                totalSteps: totalSteps,
                progress,
                cancellationToken);
        }

        // Step 3: Download PaddleOCR-VL-1.8 visual projector (mmproj)
        var mmprojPath = AppPaths.GetMmprojFilePath(settings);
        if (!IsFileComplete(mmprojPath, AppPaths.ExpectedMmprojSize))
        {
            var urls = GetModelUrls(settings.ModelDownloadSource, AppPaths.MmprojFileName);
            await DownloadWithFallbackAsync(
                urls,
                mmprojPath,
                AppPaths.MmprojFileName,
                AppPaths.ExpectedMmprojSize,
                stepIndex: 3,
                totalSteps: totalSteps,
                progress,
                cancellationToken);
        }

        progress.Report(new DownloadProgressInfo
        {
            CurrentFileName = "全部完成",
            StepIndex = totalSteps,
            TotalSteps = totalSteps,
            OverallProgress = 1.0,
            StatusText = "推理引擎与 PaddleOCR-VL-1.8 模型均已就绪"
        });
    }

    private async Task DownloadEngineAsync(
        AppSettings settings,
        IProgress<DownloadProgressInfo> progress,
        int stepIndex,
        int totalSteps,
        CancellationToken cancellationToken)
    {
        string assetName = settings.ComputeBackend == ComputeBackend.VulkanGpu
            ? $"llama-{LlamaCppTag}-bin-win-vulkan-x64.zip"
            : $"llama-{LlamaCppTag}-bin-win-cpu-x64.zip";

        string directUrl = $"https://github.com/ggml-org/llama.cpp/releases/download/{LlamaCppTag}/{assetName}";
        string[] candidateUrls = settings.ModelDownloadSource == DownloadSource.ModelScope
            ?
            [
                directUrl,
                $"https://ghfast.top/{directUrl}",
                $"https://gh-proxy.com/{directUrl}"
            ]
            :
            [
                directUrl,
                $"https://ghfast.top/{directUrl}"
            ];

        string engineDir = AppPaths.GetEngineDir(settings.ComputeBackend);
        string zipPath = Path.Combine(engineDir, assetName);

        await DownloadWithFallbackAsync(
            candidateUrls,
            zipPath,
            assetName,
            expectedBytes: 0,
            stepIndex,
            totalSteps,
            progress,
            cancellationToken);

        progress.Report(new DownloadProgressInfo
        {
            CurrentFileName = assetName,
            StepIndex = stepIndex,
            TotalSteps = totalSteps,
            OverallProgress = (stepIndex - 0.1) / totalSteps,
            StatusText = "正在解压推理引擎..."
        });

        await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                // Flatten binaries into engineDir so llama-server.exe finds all sibling DLLs cleanly
                string destPath = Path.Combine(engineDir, entry.Name);
                entry.ExtractToFile(destPath, overwrite: true);
            }
        }, cancellationToken);

        try { File.Delete(zipPath); } catch { /* ignore cleanup error */ }

        if (!File.Exists(AppPaths.GetLlamaServerPath(settings.ComputeBackend)))
        {
            throw new InvalidOperationException("引擎压缩包解压后未找到 llama-server.exe，请重试下载。");
        }
    }

    private static string[] GetModelUrls(DownloadSource preferred, string fileName)
    {
        string ms = $"https://www.modelscope.cn/models/PaddlePaddle/PaddleOCR-VL-1.8-GGUF/resolve/master/{fileName}";
        string hfMirror = $"https://hf-mirror.com/PaddlePaddle/PaddleOCR-VL-1.8-GGUF/resolve/main/{fileName}";
        string hf = $"https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8-GGUF/resolve/main/{fileName}";

        return preferred switch
        {
            DownloadSource.ModelScope => [ms, hfMirror, hf],
            DownloadSource.HfMirror => [hfMirror, ms, hf],
            _ => [hf, hfMirror, ms]
        };
    }

    private async Task DownloadWithFallbackAsync(
        string[] urls,
        string destinationPath,
        string displayName,
        long expectedBytes,
        int stepIndex,
        int totalSteps,
        IProgress<DownloadProgressInfo> progress,
        CancellationToken cancellationToken)
    {
        Exception? lastException = null;

        foreach (var url in urls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await DownloadFileResumableAsync(
                    url,
                    destinationPath,
                    displayName,
                    expectedBytes,
                    stepIndex,
                    totalSteps,
                    progress,
                    cancellationToken);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastException = ex;
            }
        }

        throw new IOException($"下载 {displayName} 失败（已尝试所有镜像源）：{lastException?.Message}", lastException);
    }

    private async Task DownloadFileResumableAsync(
        string url,
        string destinationPath,
        string displayName,
        long expectedBytes,
        int stepIndex,
        int totalSteps,
        IProgress<DownloadProgressInfo> progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        string partPath = destinationPath + ".part";

        long existingBytes = 0;
        if (File.Exists(partPath))
        {
            existingBytes = new FileInfo(partPath).Length;
            if (expectedBytes > 0 && existingBytes > expectedBytes)
            {
                File.Delete(partPath);
                existingBytes = 0;
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existingBytes > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existingBytes, null);
        }

        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        // If server doesn't support range or range is invalid, restart from 0
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
        {
            File.Delete(partPath);
            existingBytes = 0;
            await DownloadFileResumableAsync(
                url, destinationPath, displayName, expectedBytes, stepIndex, totalSteps, progress, cancellationToken);
            return;
        }

        response.EnsureSuccessStatusCode();

        bool isPartial = response.StatusCode == HttpStatusCode.PartialContent;
        long startOffset = isPartial ? existingBytes : 0;
        long? contentLength = response.Content.Headers.ContentLength;
        long totalBytes = contentLength.HasValue
            ? startOffset + contentLength.Value
            : expectedBytes;

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using (var fileStream = new FileStream(
            partPath,
            isPartial ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 128 * 1024,
            useAsync: true))
        {
            byte[] buffer = new byte[128 * 1024];
            long downloaded = startOffset;
            long windowBytes = 0;
            var sw = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;
            double smoothedSpeed = 0;

            while (true)
            {
                int read = await sourceStream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                downloaded += read;
                windowBytes += read;

                var elapsed = sw.Elapsed;
                if ((elapsed - lastReport).TotalMilliseconds >= 180)
                {
                    double dt = (elapsed - lastReport).TotalSeconds;
                    double instantSpeed = dt > 0 ? windowBytes / dt : 0;
                    smoothedSpeed = smoothedSpeed == 0 ? instantSpeed : smoothedSpeed * 0.7 + instantSpeed * 0.3;

                    double fileProgress = totalBytes > 0 ? Math.Clamp((double)downloaded / totalBytes, 0, 1) : 0;
                    double overall = ((stepIndex - 1) + fileProgress) / totalSteps;

                    progress.Report(new DownloadProgressInfo
                    {
                        CurrentFileName = displayName,
                        StepIndex = stepIndex,
                        TotalSteps = totalSteps,
                        BytesDownloaded = downloaded,
                        TotalBytes = totalBytes,
                        SpeedBytesPerSecond = smoothedSpeed,
                        OverallProgress = overall,
                        StatusText = $"[{stepIndex}/{totalSteps}] 正在下载 {displayName} ({FormatBytes(downloaded)} / {FormatBytes(totalBytes)} · {FormatBytes((long)smoothedSpeed)}/s)"
                    });

                    windowBytes = 0;
                    lastReport = elapsed;
                }
            }
        }

        if (expectedBytes > 0)
        {
            long finalLen = new FileInfo(partPath).Length;
            if (finalLen < expectedBytes * 0.99)
            {
                throw new IOException($"文件大小不完整（{FormatBytes(finalLen)} / {FormatBytes(expectedBytes)}），请重试。");
            }
        }

        if (File.Exists(destinationPath))
        {
            File.Delete(destinationPath);
        }

        File.Move(partPath, destinationPath);
    }

    private static bool IsFileComplete(string path, long expectedMinSize)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        long length = new FileInfo(path).Length;
        return expectedMinSize <= 0 || length >= expectedMinSize * 0.99;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return $"{value:0.0} {units[idx]}";
    }
}
