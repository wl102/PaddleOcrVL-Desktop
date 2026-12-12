using PaddleOcrVL.Desktop.Models;

namespace PaddleOcrVL.Desktop.Services;

public static class AppPaths
{
    public const string ModelFileName = "PaddleOCR-VL-1.8-GGUF.gguf";
    public const string QuantizedModelFileName = "PaddleOCR-VL-1.8-GGUF-Q4_K_M.gguf";
    public const string MmprojFileName = "PaddleOCR-VL-1.8-GGUF-mmproj.gguf";
    public const string LlamaServerExeName = "llama-server.exe";
    public const string LlamaQuantizeExeName = "llama-quantize.exe";

    public const long ExpectedModelSize = 935_768_736;
    public const long ExpectedMmprojSize = 881_770_560;

    public static string BaseDataDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PaddleOcrVL-Desktop");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SettingsFilePath => Path.Combine(BaseDataDir, "settings.json");

    public static string GetModelsDir(AppSettings settings)
    {
        var dir = string.IsNullOrWhiteSpace(settings.CustomModelDir)
            ? Path.Combine(BaseDataDir, "models")
            : settings.CustomModelDir;
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetEngineDir(ComputeBackend backend)
    {
        var folder = backend == ComputeBackend.VulkanGpu ? "engine-vulkan" : "engine-cpu";
        var dir = Path.Combine(BaseDataDir, folder);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetModelFilePath(AppSettings settings) =>
        Path.Combine(GetModelsDir(settings), ModelFileName);

    public static string GetQuantizedModelFilePath(AppSettings settings) =>
        Path.Combine(GetModelsDir(settings), QuantizedModelFileName);

    public static string GetMmprojFilePath(AppSettings settings) =>
        Path.Combine(GetModelsDir(settings), MmprojFileName);

    public static string GetLlamaServerPath(ComputeBackend backend) =>
        Path.Combine(GetEngineDir(backend), LlamaServerExeName);

    public static string GetLlamaQuantizePath(ComputeBackend backend) =>
        Path.Combine(GetEngineDir(backend), LlamaQuantizeExeName);
}
