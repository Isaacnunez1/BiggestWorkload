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
        _services = services;
        services.WorkModes.Recover(); // puts back anything a work mode left if Noctera did not close normally
        var main = new MainViewModel(services);
        var window = new MainWindow { DataContext = main };
        MainWindow = window;
        window.Show();
        _ = main.Overview.ScanAsync();
        services.Watcher.OnBackground = running => services.WorkModes.Tick(running, DateTimeOffset.Now);
        services.Watcher.Start();
        SessionEnding += (_, _) => EndWorkMode();
    }

    private AppServices? _services;

    protected override void OnExit(ExitEventArgs e)
    {
        EndWorkMode();
        base.OnExit(e);
    }

    /// <summary>Closing Noctera ends any work mode and puts everything back.</summary>
    private void EndWorkMode()
    {
        if (_services is null) return;
        _services.Watcher.Stop();
        try { _services.WorkModes.Stop(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Could not end work mode: {ex.Message}"); }
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            "Something went wrong, and Noctera stopped what it was doing. Nothing was changed without a restore point.\n\n" + e.Exception.Message,
            "Noctera", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
