using Microsoft.UI.Xaml;
using UPSM.App.Services;

namespace UPSM.App;

public partial class App : Application
{
    public static AppSession Session { get; } = new();
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();
    }
}
