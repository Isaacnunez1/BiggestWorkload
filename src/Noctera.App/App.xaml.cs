using System.Windows;
using System.Windows.Threading;
using Noctera.App.ViewModels;

namespace Noctera.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // "Noctera.exe --demo" shows a sample PC and changes nothing on this one.
        var demo = e.Args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
        var services = AppServices.Create(demo);
        var main = new MainViewModel(services);
        var window = new MainWindow { DataContext = main };
        MainWindow = window;
        window.Show();
        _ = main.Overview.ScanAsync();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            "Something went wrong, and Noctera stopped what it was doing. Nothing was changed without a restore point.\n\n" + e.Exception.Message,
            "Noctera", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
