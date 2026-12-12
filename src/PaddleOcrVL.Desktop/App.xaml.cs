using Microsoft.Extensions.DependencyInjection;
using PaddleOcrVL.Desktop.ViewModels;

namespace PaddleOcrVL.Desktop;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        // Load App.xaml resources (Colors.xaml & Styles.xaml) BEFORE resolving MainPage
        InitializeComponent();
        _services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var mainPage = _services.GetRequiredService<MainPage>();
        var viewModel = _services.GetRequiredService<MainViewModel>();

        var window = new Window(mainPage)
        {
            Title = "PaddleOCR-VL 本地识图",
            Width = 1120,
            Height = 760,
            MinimumWidth = 860,
            MinimumHeight = 600
        };

        window.Destroying += (_, _) => viewModel.Shutdown();
        return window;
    }
}
