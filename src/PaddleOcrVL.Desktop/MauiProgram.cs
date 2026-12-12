using Microsoft.Extensions.Logging;
using PaddleOcrVL.Desktop.Services;
using PaddleOcrVL.Desktop.ViewModels;
#if WINDOWS
using PaddleOcrVL.Desktop.Platforms.Windows;
#endif

namespace PaddleOcrVL.Desktop;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>();

        builder.Services.AddSingleton<SettingsService>();
        builder.Services.AddSingleton<ModelDownloadService>();
        builder.Services.AddSingleton<LlamaServerService>();
        builder.Services.AddSingleton<PaddleOcrClient>();

#if WINDOWS
        builder.Services.AddSingleton<ICaptureService, WindowsCaptureService>();
#endif

        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
