using Microsoft.UI.Xaml;

namespace Rdr2Save.App;

public partial class App : Application
{
    Window? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv = Environment.GetCommandLineArgs();
        window = new MainWindow(argv.Length > 1 && !string.IsNullOrWhiteSpace(argv[1]) ? argv[1] : null);
        window.Activate();
    }
}
