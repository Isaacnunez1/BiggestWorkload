using Noctera.Core.Localization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Noctera.App.Platform;
using Noctera.App.ViewModels;
using Noctera.Core.Settings;

namespace Noctera.App;

public partial class App : Application
{
    private AppServices? _services;
    private SingleInstance? _instance;
    private Tray? _tray;
    private MainWindow? _window;
    private MainViewModel? _main;
    private DispatcherTimer? _nvidiaTimer;
    private DispatcherTimer? _updateTimer;
    private DispatcherTimer? _recapTimer;
    private volatile bool _creativeOpen;
    private bool _updateNoted;

    /// <summary>Nothing an update would interrupt: no game, work mode, reading or clean up under way.</summary>
    private bool Quiet() => _services is { } s && _main is { } m
        && s.Sessions.Playing is null && s.WorkModes.Session is null && !m.Proof.IsRunning && !m.Cleanup.IsCleaning;
    private bool _quitting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        var args = Elevation.Args(e.Args);

        // The installer and uninstaller, as administrator: the task that opens Noctera with administrator rights.
        if (args.Any(a => a.Equals("--register-elevation", StringComparison.OrdinalIgnoreCase))) { Shutdown(Elevation.Register()); return; }
        if (args.Any(a => a.Equals("--unregister-elevation", StringComparison.OrdinalIgnoreCase))) { RhinoPlugIn.Uninstall(); Shutdown(Elevation.Unregister()); return; }

        // The administrator copy that installs chosen drivers, started by Tune-up › Health › Drivers: no window, just the work.
        // The administrator copy that installs an NVIDIA driver downloaded by Tune-up › Health › Drivers.
        if (args.Any(a => a.Equals("--install-nvidia", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(WindowsNvidiaDrivers.RunInstaller(args));
            return;
        }
        // CI: asks NVIDIA's driver service for real and writes what it said.
        if (args.Any(a => a.Equals("--nvidia-check", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(WindowsNvidiaDrivers.RunCheck(args));
            return;
        }
        // CI: reads Windows' real antivirus and Defender status and writes what Guardian makes of it.
        if (args.Any(a => a.Equals("--guardian-check", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(WindowsSecurityStatus.RunCheck(args));
            return;
        }
        // CI: reads the real crash logs and writes what the Crash explainer makes of them.
        if (args.Any(a => a.Equals("--crash-log-check", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(WindowsCrashLog.RunCheck(args));
            return;
        }
        if (args.Any(a => a.Equals("--install-drivers", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(WindowsDriverUpdates.RunInstaller(args));
            return;
        }

        // "Noctera.exe --demo" shows a sample PC and changes nothing on this one.
        var demo = args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
        // "--background" is how Windows starts it at sign-in: straight to the tray.
        var background = args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

        // Opened without administrator rights (Start menu, sign-in): the installed copy opens again with them, no prompt.
        if (!demo && Elevation.Relaunch(args)) { Shutdown(); return; }

        if (args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase)))
        {
            SingleInstance.QuitRunning();
            Shutdown();
            return;
        }

        if (!demo)
        {
            _instance = SingleInstance.Claim(() => Dispatcher.BeginInvoke(ShowWindow), () => Dispatcher.BeginInvoke(Quit));
            if (_instance is null) { Shutdown(); return; } // the copy already running comes to the front instead
        }

        ViewModels.MainViewModel.ForceWhatsNew = args.Any(a => a.Equals("--show-whats-new", StringComparison.OrdinalIgnoreCase));
        var services = AppServices.Create(demo);
        _services = services;
        services.WorkModes.Recover(); // puts back anything a work mode left if Noctera did not close normally

        var settings = new SettingsViewModel(new AppSettingsStore(demo
            ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Noctera-demo-{Environment.ProcessId}", "settings.json")
            : AppSettingsStore.DefaultFile), demo);
        ScreenTranslator.Install();
        Translator.SetLanguage(settings.Current.Language);
        _main = new MainViewModel(services, settings);
        _window = new MainWindow { DataContext = _main };
        _window.Closing += OnWindowClosing;
        ScreenTranslator.Watch(_window);
        MainWindow = _window;

        _tray = new Tray(ShowWindow,
            () => services.WorkModes.Settings.Games || services.WorkModes.Settings.Creative,
            on => services.WorkModes.UpdateSettings(services.WorkModes.Settings with { Games = on, Creative = on }),
            Quit);

        _main.Priority.Asked += q =>
        {
            if (_window.IsVisible && _window.WindowState != WindowState.Minimized) return;
            _tray.Note(q.Title, Translator.T("Open Noctera to choose which goes first, or to share priority."), ShowWindow);
        };

        _main.TuneUp.CreativeAppOpen = () => _creativeOpen;
        _main.TuneUp.Done += summary => _tray.Note("Weekly tune-up done", Translator.T(summary) + Translator.T(". Details in Noctera."));
        _main.Games.AutoMatched += names => _tray.Note(
            $"{string.Join(", ", names)} matched to this PC",
            "Noctera set the game's own settings for this PC. To go back, use Tune-up › History › Undo changes.");

        if (!background) _window.Show();
        _ = _main.Suggestions.FlushAsync(); // anything written while offline
        var overlay = new FpsOverlay(services.Sessions, () => settings.Current.FpsOverlay,
            () => Enum.TryParse<OverlayCorner>(settings.Current.OverlayCorner, out var c) ? c : OverlayCorner.TopLeft,
            () => Enum.TryParse<OverlaySize>(settings.Current.OverlaySize, out var z) ? z : OverlaySize.Medium);
        _main.Reports.PreviewOverlay = overlay.Preview;
        _ = FirstLookAsync(background);
        services.Watcher.OnBackground = running =>
        {
            services.WorkModes.Tick(running, DateTimeOffset.Now, services.IsDemo ? null : FullScreen.Pid());
            _creativeOpen = running.Any(r => Noctera.Core.Hardware.AppCatalog.ByExe(r.ExeName) is { Category: not Noctera.Core.Hardware.AppCategory.Gaming });
            // The demo's Roblox is only there for the work mode choice: it isn't played, so no session is recorded for it.
            services.Sessions.Tick(services.IsDemo ? running.Where(r => r.Pid != ProcessWatcher.DemoGamePid).ToList() : running);
            // Steady Wi-Fi: only while a game is being played, and only when the person turned it on.
            services.Network.SteadyWifi(settings.Current.SteadyWifi && services.Sessions.Playing is not null);
            // Crash guard: a copy of the work when a creative app looks like it may crash.
            services.Snapshots.Watch(running, services.HeatWatch.Latest is { Level: >= Noctera.Core.Sensors.HeatLevel.Throttling } h && DateTimeOffset.Now - h.At < TimeSpan.FromMinutes(2));
        };
        services.Watcher.Start();
        // Heat alerts: one note when the PC gets too hot, another only if it gets clearly worse. Clicking it opens Heat check.
        services.HeatWatch.Enabled = () => settings.Current.HeatAlerts;
        services.HeatWatch.Alert += alert => Dispatcher.BeginInvoke(() =>
        {
            _main.Heat.Refresh();
            _tray?.Note(alert.Title, Translator.T(alert.Message) + " " + Translator.T("Click for what to do."), () => { ShowWindow(); _main.Navigate("heat"); });
        });
        services.HeatWatch.Start();
        services.Snapshots.Start();
        SessionEnding += (_, _) => EndWorkMode();

        // As it starts: installs a new version on its own when "Update automatically" is on and nothing is going on.
        // While it keeps running (all day, say), it checks a few times a day and offers a new version with one note.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _updateTimer.Tick += async (_, _) =>
        {
            await settings.CheckAsync();
            if (settings.HasUpdate && !_updateNoted && _tray is not null)
            {
                _updateNoted = true;
                _tray.Note("A new version of Noctera is ready", "Restart Noctera to update, or install it now from Settings.");
            }
        };
        _updateTimer.Start();

        // A new NVIDIA driver: one note by the clock per version, a few minutes after start and every 6 hours after.
        if (!services.IsDemo)
        {
            _nvidiaTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
            _nvidiaTimer.Tick += async (_, _) =>
            {
                _nvidiaTimer.Interval = TimeSpan.FromHours(6);
                var release = await _main.Drivers.CheckNvidiaAsync();
                if (release is null || settings.Current.NvidiaNoted == release.Version || _tray is null) return;
                settings.Save(settings.Current with { NvidiaNoted = release.Version });
                _tray.Note($"NVIDIA driver {release.Version} is out",
                    Translator.T("One click in Tune-up › Health › Drivers downloads and installs it."), () => { ShowWindow(); _main.Navigate("drivers"); });
            };
            _nvidiaTimer.Start();
        }

        // Sunday from 6 pm (or the first start after): one note with the week. Checked every half hour while running.
        _recapTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _recapTimer.Tick += async (_, _) => await RecapIfDueAsync(settings);
        _recapTimer.Start();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            await RecapIfDueAsync(settings);
        });
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(8));
            if (await settings.UpdateOnStartAsync(Quiet, reopenInTray: !_window.IsVisible)) return;
            await settings.CheckAsync();
        });
    }

    /// <summary>Scans the PC; the first time Noctera opens on it, also measures where it starts (Before and after).</summary>
    private async Task RecapIfDueAsync(SettingsViewModel settings)
    {
        if (_tray is null || _main is null || _services is null || !settings.Current.WeeklyRecap) return;
        if (!Noctera.Core.Recap.RecapSchedule.IsDue(DateTime.Now, settings.Current.LastRecapShown)) return;
        settings.Save(settings.Current with { LastRecapShown = DateTime.Now });
        var week = await Recaps.BuildAsync(_services);
        if (week.IsEmpty) return;
        _tray.Note("Your week on this PC", Recaps.Note(week), () =>
        {
            ShowWindow();
            _main.Navigate("home");
            _ = _main.Overview.ShowWeekAsync();
        });
    }

    private async Task FirstLookAsync(bool background)
    {
        await _main!.Overview.ScanAsync();
        if (!background) await BaselineAsync();
    }

    private Task BaselineAsync() => _main?.Overview.Profile is null || _services is null
        ? Task.CompletedTask
        : _main.Proof.TakeBaselineIfNeededAsync(gameRunning: _services.Sessions.Playing is not null);

    private void ShowWindow()
    {
        if (_window is null) return;
        _ = BaselineAsync();
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;  // bring it in front of whatever is open,
        _window.Topmost = false; // without keeping it there
    }

    /// <summary>Closing the window hides it to the tray when that is chosen, so work modes keep working.</summary>
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        var settings = _main!.Settings;
        if (_quitting || !settings.CloseToTray || _tray is null)
        {
            Quit();
            return;
        }
        e.Cancel = true;
        _window!.Hide();
        if (!settings.Current.TrayNoteShown)
        {
            _tray.Note("Noctera is still running", "It keeps work modes going from here, by the clock. Right-click the icon to quit.");
            settings.Save(settings.Current with { TrayNoteShown = true });
        }
    }

    private void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        EndWorkMode();
        _services?.Snapshots.Dispose();
        _services?.Sessions.Dispose();
        _services?.HeatWatch.Dispose();
        _tray?.Dispose();
        _instance?.Dispose();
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
            Translator.T("Something went wrong, and Noctera stopped what it was doing. Nothing was changed without a restore point.") + "\n\n" + e.Exception.Message,
            "Afina by Noctera", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
