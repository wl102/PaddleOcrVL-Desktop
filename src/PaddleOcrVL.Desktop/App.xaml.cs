using PaddleOcrVL.Desktop.ViewModels;

namespace PaddleOcrVL.Desktop;

public partial class App : Application
{
    private readonly MainPage _mainPage;
    private readonly MainViewModel _viewModel;

    public App(MainPage mainPage, MainViewModel viewModel)
    {
        InitializeComponent();
        _mainPage = mainPage;
        _viewModel = viewModel;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new AppShell(_mainPage))
        {
            Title = "PaddleOCR-VL 本地识图",
            Width = 1120,
            Height = 760,
            MinimumWidth = 860,
            MinimumHeight = 600
        };

        window.Destroying += (_, _) => _viewModel.Shutdown();
        return window;
    }
}
