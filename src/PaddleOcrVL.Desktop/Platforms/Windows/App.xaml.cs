using Microsoft.UI.Xaml;
using PaddleOcrVL.Desktop.Services;

namespace PaddleOcrVL.Desktop.WinUI;

public partial class App : MauiWinUIApplication
{
    public App()
    {
        InitializeComponent();

        UnhandledException += (_, args) =>
        {
            WriteCrashLog("WinUI.UnhandledException", args.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            WriteCrashLog("AppDomain.UnhandledException", args.ExceptionObject as Exception);
        };
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    private static void WriteCrashLog(string source, Exception? ex)
    {
        try
        {
            string logPath = Path.Combine(AppPaths.BaseDataDir, "crash.log");
            string content = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}{Environment.NewLine}{ex}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            File.AppendAllText(logPath, content);
        }
        catch
        {
            // Ignore logging failures during crash
        }
    }
}
