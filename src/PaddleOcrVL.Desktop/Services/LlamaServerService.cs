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
    private readonly HttpClient _healthClient = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly object _logLock = new();
    private readonly Queue<string> _recentLogs = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private Process? _process;
    private ComputeBackend? _runningBackend;

    public int ActivePort { get; private set; }
    public bool IsRunning => _process is { HasExited: false };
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
            if (IsRunning && _runningBackend == settings.ComputeBackend)
            {
                if (await CheckHealthAsync(cancellationToken))
                {
                    return;
                }
            }

            StopInternal();

            string exePath = AppPaths.GetLlamaServerPath(settings.ComputeBackend);
            string modelPath = AppPaths.GetModelFilePath(settings);
            string mmprojPath = AppPaths.GetMmprojFilePath(settings);

            if (!File.Exists(exePath))
            {
                throw new FileNotFoundException("推理引擎尚未下载，请先点击一键下载。", exePath);
            }

            if (!File.Exists(modelPath) || !File.Exists(mmprojPath))
            {
                throw new FileNotFoundException("PaddleOCR-VL-1.8 模型文件不完整，请先完成在线下载。");
            }

            ActivePort = FindAvailablePort(settings.ServerPort);
            int gpuLayers = settings.ComputeBackend == ComputeBackend.VulkanGpu ? 99 : 0;

            string arguments =
                $"--model \"{modelPath}\" " +
                $"--mmproj \"{mmprojPath}\" " +
                $"--alias PaddleOCR-VL-1.8-0.9B " +
                $"--n-gpu-layers {gpuLayers} " +
                $"--host 127.0.0.1 " +
                $"--port {ActivePort} " +
                $"--ctx-size 8192 " +
                $"--parallel 1";

            statusProgress?.Report($"正在启动本地引擎（{(gpuLayers > 0 ? "Vulkan GPU" : "CPU")} · 端口 {ActivePort}）...");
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

            // Wait up to 90s for model loading to finish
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
                    statusProgress?.Report($"引擎已就绪（{(gpuLayers > 0 ? "Vulkan GPU" : "CPU")}）");
                    return;
                }

                await Task.Delay(350, cancellationToken);
            }

            StopInternal();
            throw new TimeoutException("等待本地推理引擎加载模型超时，请查看日志或切换 CPU 模式重试。");
        }
        finally
        {
            _lifecycleLock.Release();
        }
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
