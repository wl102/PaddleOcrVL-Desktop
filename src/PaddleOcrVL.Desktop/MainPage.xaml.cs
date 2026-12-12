using System.ComponentModel;
using PaddleOcrVL.Desktop.Models;
using PaddleOcrVL.Desktop.ViewModels;

namespace PaddleOcrVL.Desktop;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;
    private bool _initialized;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateModeButtonVisuals();
        EmptyPreviewPlaceholder.IsVisible = !_viewModel.HasPreviewImage;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (!_initialized)
        {
            _initialized = true;
            await _viewModel.InitializeAsync();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedTaskMode))
        {
            MainThread.BeginInvokeOnMainThread(UpdateModeButtonVisuals);
        }
        else if (e.PropertyName == nameof(MainViewModel.HasPreviewImage))
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                EmptyPreviewPlaceholder.IsVisible = !_viewModel.HasPreviewImage;
            });
        }
    }

    private void OnModeButtonClicked(object? sender, EventArgs e)
    {
        if (sender is not Button btn || btn.CommandParameter is not string key)
        {
            return;
        }

        var mode = OcrTaskMode.All.FirstOrDefault(m => m.Key == key) ?? OcrTaskMode.Text;
        _viewModel.SelectTaskModeCommand.Execute(mode);
        UpdateModeButtonVisuals();
    }

    private void UpdateModeButtonVisuals()
    {
        var activeKey = _viewModel.SelectedTaskMode.Key;
        var map = new (Button Btn, string Key)[]
        {
            (BtnModeText, "text"),
            (BtnModeTable, "table"),
            (BtnModeFormula, "formula"),
            (BtnModeChart, "chart"),
            (BtnModeSeal, "seal")
        };

        foreach (var (btn, key) in map)
        {
            bool active = key == activeKey;
            btn.BackgroundColor = active ? Color.FromArgb("#2563EB") : Colors.White;
            btn.TextColor = active ? Colors.White : Color.FromArgb("#374151");
            btn.BorderColor = active ? Color.FromArgb("#2563EB") : Color.FromArgb("#E5E7EB");
        }
    }
}
