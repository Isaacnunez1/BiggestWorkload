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
        // CI: turns each Lighter Windows switch off and back on, on the real (throwaway) Windows.
        if (args.Any(a => a.Equals("--lighter-check", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(WindowsVisualEffects.RunCheck(args));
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

        ShowGrade(settings.Current.LastGrade);
        _main.Graded += (r, _, _) => ShowGrade(r.Grade);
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
        // Settings › "See an example": the card from the latest game, or a made-up one before any game was played.
        settings.PreviewCard = () => ShowCard(services.Sessions.History.MaxBy(s => s.Ended) is { } last
            ? GameCard(services, last)
            : Noctera.Core.Recap.SessionCards.Game(new Noctera.Core.Sensors.GameSession
            {
                Game = "Example game", Started = DateTimeOffset.Now.AddMinutes(-95), Ended = DateTimeOffset.Now, Readings = 1,
                GpuTempPeak = 71, Frames = new Noctera.Core.Sensors.FrameStats(141, 104, 0, 800_000, 5_700),
            }, [], 6));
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
        WatchSessions(services, settings);
        WatchUsage(settings);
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
        _recapTimer.Tick += async (_, _) => { await RecapIfDueAsync(settings); await GradeIfDueAsync(settings); await UsageIfDueAsync(settings); };
        _recapTimer.Start();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            await RecapIfDueAsync(settings);
            await UsageIfDueAsync(settings);
            await Task.Delay(TimeSpan.FromMinutes(2));
            await GradeIfDueAsync(settings);
        });
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(8));
            if (await settings.UpdateOnStartAsync(Quiet, reopenInTray: !_window.IsVisible)) return;
            await settings.CheckAsync();
        });
    }

    // The last Game mode that ended, for the after-game card's "apps kept quiet".
    private (Noctera.Core.WorkModes.WorkModeSession Session, DateTimeOffset At)? _lastGameMode;

    /// <summary>The cards after a game and after a work session.</summary>
    private void WatchSessions(AppServices services, SettingsViewModel settings)
    {
        services.WorkModes.Ended += (s, at) =>
        {
            if (s.Kind == Noctera.Core.WorkModes.WorkModeKind.Gaming) { _lastGameMode = (s, at); return; }
            if (!settings.Current.SessionCards || at - s.Since < Noctera.Core.Recap.SessionCards.ShortestWork) return;
            Dispatcher.BeginInvoke(async () => ShowCard(await WorkCardAsync(services, s, at)));
        };
        services.Sessions.Changed += done =>
        {
            if (done is null || done.Length < Noctera.Core.Recap.SessionCards.ShortestGame) return;
            Dispatcher.BeginInvoke(async () =>
            {
                var card = GameCard(services, done, remember: true);
                card = await WithSimilarAsync(settings, done, card);
                if (settings.Current.SessionCards) ShowCard(card);
            });
        };
        // Game watch: a game's update (or a reset) undid the settings Afina matched to this PC. One card per game, one click puts them back.
        _main!.Games.Drifted += games => Dispatcher.BeginInvoke(() =>
        {
            if (!settings.Current.GameWatch) return;
            foreach (var (game, count) in games)
                ShowCard(new Noctera.Core.Recap.SessionCard("GAME WATCH", game.Name, $"{count} settings no longer match this PC",
                    [], "A game update may have put them back to default, or you changed them in the game. Put back what suits this PC?", "games"),
                    ("PUT BACK", async () =>
                    {
                        var ok = await _main.Games.PutBackAsync(game);
                        _tray?.Note(ok ? $"{game.Name} matched to this PC again" : $"Couldn't change {game.Name}'s settings",
                            ok ? "To go back, use Tune-up › History › Undo changes." : "Close the game and try again from Play › Game settings.");
                    }));
        });
    }

    private Noctera.Core.Stats.INocteraStats? _stats;
    private Noctera.Core.Stats.INocteraStats Stats => _stats ??= _services?.IsDemo == true ? new DemoNocteraStats() : new HttpNocteraStats();

    private static string StatsInstall(SettingsViewModel settings)
    {
        if (settings.Current.StatsInstall is { } id) return id;
        id = Guid.NewGuid().ToString("N");
        settings.Save(settings.Current with { StatsInstall = id });
        return id;
    }

    /// <summary>Similar PCs (opt-in): sends this session's frame rates with the graphics card and resolution, and adds what
    /// other PCs with the same card get to the card and to the game's report.</summary>
    private async Task<Noctera.Core.Recap.SessionCard> WithSimilarAsync(SettingsViewModel settings, Noctera.Core.Sensors.GameSession done, Noctera.Core.Recap.SessionCard card)
    {
        if (!settings.Current.CompareFps || !Stats.IsReady || done.Frames is not { AvgFps: > 0 } f) return card;
        if (_main?.Overview.Profile?.PrimaryGpu is not { Name.Length: > 0 } gpu) return card;
        var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds;
        if (bounds is not { Width: > 0 } b) return card;
        var similar = await Stats.ShareFpsAsync(new(StatsInstall(settings), done.Game, gpu.Name, $"{b.Width}x{b.Height}", Math.Round(f.AvgFps, 1), Math.Round(f.LowFps, 1)));
        if (similar is null) return card;
        settings.Save(settings.Current with { SimilarFps = new(settings.Current.SimilarFps ?? [], StringComparer.OrdinalIgnoreCase) { [done.Game] = similar } });
        _main.Reports.Refresh();
        return Noctera.Core.Stats.SimilarCompare.Stat(f.AvgFps, similar) is { } stat ? card with { Stats = [.. card.Stats, stat] } : card;
    }

    // Usage counts (opt-in): days opened and page opens, kept on this PC and sent once a week.
    private Noctera.Core.Stats.UsageStore? _usageStore;
    private Noctera.Core.Stats.UsageLog _usage = new();

    private void WatchUsage(SettingsViewModel settings)
    {
        if (_services is null || _services.IsDemo) return;
        _usageStore = new Noctera.Core.Stats.UsageStore(Noctera.Core.Stats.UsageStore.DefaultFile);
        _usage = _usageStore.Load();
        _main!.Opened += key => { if (settings.Current.ShareUsage) _usage = _usage.Visited(key); };
    }

    private async Task UsageIfDueAsync(SettingsViewModel settings)
    {
        if (_usageStore is null || !settings.Current.ShareUsage) return;
        _usage = _usage.Opened(DateTime.Now);
        _usageStore.Save(_usage);
        if (!Stats.IsReady || !_usage.IsDue(DateTime.Now)) return;
        if (await Stats.SendUsageAsync(_usage.Week(StatsInstall(settings), AppInfo.Version.ToString(), DateTime.Now)))
        {
            _usage = _usage.Sent(DateTime.Now);
            _usageStore.Save(_usage);
        }
    }

    private static int Quieted(Noctera.Core.WorkModes.WorkModeSession s) =>
        s.Lowered.Select(c => c.ExeName).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    internal Noctera.Core.Recap.SessionCard GameCard(AppServices services, Noctera.Core.Sensors.GameSession done, bool remember = false)
    {
        var quieted = _lastGameMode is { } g && (g.At - done.Ended).Duration() < TimeSpan.FromMinutes(1) ? Quieted(g.Session) : 0;
        var first = false;
        if (remember && _main is { } m)
        {
            // Games seen before this one. The first time, every game already in the history counts as seen.
            var known = new HashSet<string>(m.Settings.Current.KnownGames
                ?? services.Sessions.History.Where(s => s.Ended != done.Ended).Select(s => s.Game), StringComparer.OrdinalIgnoreCase);
            first = known.Add(done.Game);
            m.Settings.Save(m.Settings.Current with { KnownGames = known.Order().ToArray() });
            first &= m.Settings.Current.GameWatch;
        }
        return Noctera.Core.Recap.SessionCards.Game(done, services.Sessions.FpsHistory.Load(), quieted, first);
    }

    internal static async Task<Noctera.Core.Recap.SessionCard> WorkCardAsync(AppServices services, Noctera.Core.WorkModes.WorkModeSession s, DateTimeOffset at)
    {
        var since = s.Since.LocalDateTime;
        var (copies, crash) = await Task.Run(() =>
        {
            static int Count(Noctera.Core.Snapshots.SnapshotStore store, DateTime since)
            {
                try { return store.List().Sum(f => f.Versions.Count(v => v.TakenAt >= since)); }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return 0; }
            }
            return (Count(services.Snapshots.Store, since), Count(services.Snapshots.CrashStore, since));
        });
        return Noctera.Core.Recap.SessionCards.Work(s.Trigger, at - s.Since, copies, crash, Quieted(s), services.Snapshots.Settings.Enabled);
    }

    /// <summary>
    /// Grade watch: once a day, while nothing is going on, a quiet checkup. Only a drop of a letter shows a card, saying what is new.
    /// It needs a first checkup the person ran themselves, so it never grades a PC nobody asked about.
    /// </summary>
    private async Task GradeIfDueAsync(SettingsViewModel settings)
    {
        if (_main is null || !settings.Current.GradeWatch || settings.Current.LastGrade is null || !Quiet()) return;
        if (settings.Current.GradeCheckedOn?.Date == DateTime.Today || _main.Checkup.Busy) return;
        settings.Save(settings.Current with { GradeCheckedOn = DateTime.Today });
        var before = (settings.Current.LastGrade, settings.Current.LastGradeReasons);
        await _main.Checkup.RunAsync();
        if (_main.Checkup.Result is not { } now || !settings.Current.SessionCards) return;
        if (Noctera.Core.Checkup.GradeWatch.Card(before.LastGrade, now, before.LastGradeReasons) is { } card)
            ShowCard(card, now.Reasons.Any(r => r.AfinaCanFix) ? ("FIX EVERYTHING", FixEverything) : null);
    }

    private void FixEverything()
    {
        ShowWindow();
        _main?.Navigate("checkup");
        if (_main?.Checkup.FixCommand is { } fix && fix.CanExecute(null)) fix.Execute(null);
    }

    private void ShowGrade(string? grade) =>
        _tray?.SetText(grade is null ? "Afina by Noctera" : $"Afina by Noctera · {Translator.T("Grade")} {grade}");

    private void ShowCard(Noctera.Core.Recap.SessionCard card, (string Label, Action Run)? action = null) =>
        Views.SessionCardWindow.Show(card, () => { ShowWindow(); _main?.Navigate(card.Link); }, action);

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
        if (_main?.Settings.Current.ShareUsage == true) _usageStore?.Save(_usage);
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
