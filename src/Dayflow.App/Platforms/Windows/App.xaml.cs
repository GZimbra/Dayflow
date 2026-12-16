namespace Dayflow.App.WinUI;

/// <summary>Ponto de entrada WinUI 3 (Windows 10 1809+). Todo o app é o mesmo código MAUI do Android.</summary>
public partial class App : MauiWinUIApplication
{
    public App() => InitializeComponent();

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
