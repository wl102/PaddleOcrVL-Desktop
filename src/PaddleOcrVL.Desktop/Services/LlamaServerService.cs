using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PaddleOcrVL.Desktop.Models;
#if WINDOWS
using PaddleOcrVL.Desktop.Platforms.Windows;
#endif

namespace PaddleOcrVL.Desktop.Services;

public sealed class LlamaServerService : IDisposable
{
    private readonly HttpClient _healthClient = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(2)
    };
    private readonly object _logLock = new();
    private readonly Queue<string> _recentLogs = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private Process? _process;
    private ComputeBackend? _runningBackend;
    private bool _runningQuantized;

    public int ActivePort { get; private set; }
    public bool IsRunning => _process is { HasExited: false };
    public bool IsUsingQuantizedModel => _runningQuantized;
    public string BaseUrl => $"http://127.0.0.1:{ActivePort}";

    public event Action<string>? LogReceived;

    public string GetRecentLogs()
    {
        lock (_logLock)
        {
            return string.Join(Environment.NewLine, _recentLogs);
        }
    }

    public async Task EnsureStartedAsync(
        AppSettings settings,
        IProgress<string>? statusProgress = null,
        CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (IsRunning &&
                _runningBackend == settings.ComputeBackend &&
                _runningQuantized == settings.UseFastQuantizedModel)
            {
                if (await CheckHealthAsync(cancellationToken))
                {
                    return;
                }
            }

            StopInternal();

            string exePath = AppPaths.GetLlamaServerPath(settings.ComputeBackend);
            string baseModelPath = AppPaths.GetModelFilePath(settings);
            string mmprojPath = AppPaths.GetMmprojFilePath(settings);

            if (!File.Exists(exePath))
            {
                throw new FileNotFoundException("推理引擎尚未下载，请先点击一键下载。", exePath);
            }

            if (!File.Exists(baseModelPath) || !File.Exists(mmprojPath))
            {
                throw new FileNotFoundException("PaddleOCR-VL-1.8 模型文件不完整，请先完成在线下载。");
            }

            string activeModelPath = baseModelPath;
            bool usingQuantized = false;

            if (settings.UseFastQuantizedModel)
            {
                string quantizedPath = await EnsureQuantizedModelAsync(settings, baseModelPath, statusProgress, cancellationToken);
                if (!string.IsNullOrEmpty(quantizedPath) && File.Exists(quantizedPath))
                {
                    activeModelPath = quantizedPath;
                    usingQuantized = true;
                }
            }

            ActivePort = FindAvailablePort(settings.ServerPort);
            int gpuLayers = settings.ComputeBackend == ComputeBackend.VulkanGpu ? 99 : 0;

            string arguments =
                $"--model \"{activeModelPath}\" " +
                $"--mmproj \"{mmprojPath}\" " +
                $"--alias PaddleOCR-VL-1.8-0.9B " +
                $"--n-gpu-layers {gpuLayers} " +
                $"--host 127.0.0.1 " +
                $"--port {ActivePort} " +
                $"--ctx-size 4096 " +
                $"--parallel 1";

            string modeTag = usingQuantized ? "极速 Q4_K_M" : "原版 BF16";
            statusProgress?.Report($"正在启动本地引擎（{(gpuLayers > 0 ? "Vulkan GPU" : "CPU")} · {modeTag}）...");
            AppendLog($"Starting: {exePath} {arguments}");

            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(exePath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AppendLog(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AppendLog(e.Data); };

            if (!process.Start())
            {
                throw new InvalidOperationException("无法启动 llama-server 进程。");
            }

#if WINDOWS
            ProcessJobTracker.AddProcess(process);
#endif

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            _process = process;
            _runningBackend = settings.ComputeBackend;
            _runningQuantized = usingQuantized;

            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (process.HasExited)
                {
                    string tail = GetRecentLogs();
                    throw new InvalidOperationException(
                        $"本地推理引擎异常退出（代码 {process.ExitCode}）。若当前设备不支持 Vulkan，可在设置中切换为 CPU 模式。\n{tail}");
                }

                if (await CheckHealthAsync(cancellationToken))
                {
                    statusProgress?.Report($"引擎已就绪（{(gpuLayers > 0 ? "Vulkan GPU" : "CPU")} · {modeTag}）");
                    return;
                }

                await Task.Delay(250, cancellationToken);
            }

            StopInternal();
            throw new TimeoutException("等待本地推理引擎加载模型超时，请查看日志或切换 CPU 模式重试。");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<string> EnsureQuantizedModelAsync(
        AppSettings settings,
        string baseModelPath,
        IProgress<string>? statusProgress,
        CancellationToken cancellationToken)
    {
        string targetPath = AppPaths.GetQuantizedModelFilePath(settings);
        if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 200_000_000)
        {
            return targetPath;
        }

        string quantizeExe = AppPaths.GetLlamaQuantizePath(settings.ComputeBackend);
        if (!File.Exists(quantizeExe))
        {
            return string.Empty;
        }

        string tempPath = targetPath + ".tmp";
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            statusProgress?.Report("首次启用极速模式：正在本地生成 Q4_K_M 量化模型（约 5 秒）...");
            AppendLog($"Quantizing BF16 -> Q4_K_M: {quantizeExe}");

            var psi = new ProcessStartInfo
            {
                FileName = quantizeExe,
                Arguments = $"\"{baseModelPath}\" \"{tempPath}\" Q4_K_M",
                WorkingDirectory = Path.GetDirectoryName(quantizeExe)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return string.Empty;
            }

            await proc.WaitForExitAsync(cancellationToken);

            if (proc.ExitCode == 0 && File.Exists(tempPath) && new FileInfo(tempPath).Length > 200_000_000)
            {
                if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                }
                File.Move(tempPath, targetPath);
                AppendLog($"Quantization finished: {targetPath}");
                return targetPath;
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Quantization skipped: {ex.Message}");
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }

        return string.Empty;
    }

    public async Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        if (!IsRunning || ActivePort <= 0)
        {
            return false;
        }

        try
        {
            using var resp = await _healthClient.GetAsync($"{BaseUrl}/health", cancellationToken);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public void Stop()
    {
        _lifecycleLock.Wait();
        try
        {
            StopInternal();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void StopInternal()
    {
        if (_process is null)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch
        {
            // Ignore shutdown errors
        }
        finally
        {
            _process.Dispose();
            _process = null;
            _runningBackend = null;
            _runningQuantized = false;
        }
    }

    private void AppendLog(string line)
    {
        lock (_logLock)
        {
            _recentLogs.Enqueue(line);
            while (_recentLogs.Count > 60)
            {
                _recentLogs.Dequeue();
            }
        }

        LogReceived?.Invoke(line);
    }

    private static int FindAvailablePort(int preferredPort)
    {
        if (preferredPort is >= 1024 and <= 65535 && IsPortFree(preferredPort))
        {
            return preferredPort;
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        StopInternal();
        _healthClient.Dispose();
        _lifecycleLock.Dispose();
    }
}
