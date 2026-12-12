namespace PaddleOcrVL.Desktop;

public partial class AppShell : Shell
{
    public AppShell(MainPage mainPage)
    {
        InitializeComponent();
        Items.Add(new ShellContent
        {
            Title = "PaddleOCR-VL 本地识图",
            Content = mainPage
        });
    }
}
