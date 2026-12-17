using Noctera.Core.Sensors;
using System.IO;
using Noctera.App.Platform;
using Noctera.Core.Cleanup;
using Noctera.Core.Doctor;
using Noctera.Core.Hardware;
using Noctera.Core.Proof;
using Noctera.Core.Restore;
using Noctera.Core.Snapshots;
using Noctera.Core.WorkModes;

namespace Noctera.App;

/// <summary>The app's moving parts, wired once at start-up.</summary>
public sealed class AppServices
{
    public required IHardwareScanner Scanner { get; init; }
    public required DoctorEngine Doctor { get; init; }
    public required FixRunner Fixes { get; init; }
    public required Noctera.Core.Quiet.QuietWindows Quiet { get; init; }
    public required Noctera.Core.Quiet.LighterWindows Lighter { get; init; }
    public required RestorePointStore Store { get; init; }
    public required ICleaner Cleaner { get; init; }
    public required IRecycleBin RecycleBin { get; init; }
    public required ProofStore Proof { get; init; }
    public required IProofProbe ProofProbe { get; init; }
    public required WorkModeController WorkModes { get; init; }
    public required ProcessWatcher Watcher { get; init; }
    public required GameSessionService Sessions { get; init; }
    public required IWindowInfo Windows { get; init; }
    public required SnapshotService Snapshots { get; init; }
    public required ILeftoverCleaner Leftovers { get; init; }
    public required IStartupApps StartupApps { get; init; }
    /// <summary>Made on first use, off the UI thread: Windows' performance counters can take seconds to open.</summary>
    public required Func<IHeatSensors> HeatSensors { get; init; }
    public required HeatWatchService HeatWatch { get; init; }
    public required GameSettingsService Games { get; init; }
    public required IDriverUpdates Drivers { get; init; }
    public required INvidiaDrivers Nvidia { get; init; }
    public required INetworkProbe Network { get; init; }
    public required IHomeNetwork Home { get; init; }
    /// <summary>Demo mode shows a sample PC and changes nothing on this one.</summary>
    public bool IsDemo { get; init; }

    public static AppServices Create(bool demo)
    {
        var doctor = new DoctorEngine(RuleSet.BuiltIn());
        if (demo)
        {
            var folder = Path.Combine(Path.GetTempPath(), "Noctera-demo-" + Environment.ProcessId);
            var store = new RestorePointStore(folder);
            var demoRegistry = new Noctera.Core.Quiet.MemoryRegistry();
            demoRegistry.Protected.Add("TaskbarDa"); // shows how a refused switch looks
            var demoQuiet = new Noctera.Core.Quiet.QuietWindows(demoRegistry);
            var demoLighter = new Noctera.Core.Quiet.LighterWindows(demoRegistry, new Noctera.Core.Quiet.MemoryEffects());
            var sampleStartup = new SampleStartupApps();
            var demoGames = new GameSettingsService(demo: true, Path.Combine(folder, "Games"));
            var demoNetwork = new DemoNetworkProbe();
            return new AppServices
            {
                IsDemo = true,
                Scanner = new SampleScanner(),
                Doctor = doctor,
                Store = store,
                Fixes = new FixRunner([new DemoFix("set-refresh-rate", "Display refresh rate"), new StartupAppFix(sampleStartup), new GameSettingsService.Undo(demoGames), new Noctera.Core.Quiet.QuietWindowsFix(demoQuiet), new Noctera.Core.Quiet.LighterWindowsFix(demoLighter), new WifiPowerFix(demoNetwork), new RobloxBoostService.Undo(demoGames.Boost)], store),
                Quiet = demoQuiet,
                Lighter = demoLighter,
                Games = demoGames,
                Drivers = new DemoDriverUpdates(),
                Nvidia = new DemoNvidiaDrivers(),
                Network = demoNetwork,
                Home = new DemoHomeNetwork(),
                StartupApps = sampleStartup,
                HeatSensors = () => new DemoHeatSensors(),
                HeatWatch = new HeatWatchService(() => new DemoHeatSensors(), demo: true),
                Cleaner = new SampleCleaner(),
                RecycleBin = new DemoRecycleBin(),
                Proof = new ProofStore(Path.Combine(folder, "proof.json")),
                ProofProbe = new DemoProofProbe(),
                WorkModes = new WorkModeController(new DemoWorkModeSystem(), new WorkModeStore(folder)),
                Watcher = new ProcessWatcher(demo: true),
                Sessions = new GameSessionService(() => new DemoHeatSensors(), new GameSessionStore(Path.Combine(folder, "game-sessions.json")), new DemoFpsAccess(), demo: true, new FpsHistoryStore(Path.Combine(folder, "fps-history.json"))),
                Windows = new DemoWindowInfo(),
                Leftovers = new SampleLeftoverCleaner(),
                Snapshots = new SnapshotService(new SnapshotSettingsStore(Path.Combine(folder, "snapshot-settings.json")), demo: true, Path.Combine(folder, "Snapshots")),
            };
        }

        var realStore = new RestorePointStore(RestorePointStore.DefaultFolder);
        var userRegistry = new WindowsUserRegistry();
        var quiet = new Noctera.Core.Quiet.QuietWindows(userRegistry);
        var lighter = new Noctera.Core.Quiet.LighterWindows(userRegistry, new WindowsVisualEffects());
        var snapshots = new SnapshotService(new SnapshotSettingsStore(SnapshotSettingsStore.DefaultFile), demo: false, "");
        var startup = new WindowsStartupApps();
        var games = new GameSettingsService(demo: false, "");
        var network = new WindowsNetworkProbe();
        return new AppServices
        {
            Scanner = new WmiHardwareScanner(),
            Doctor = doctor,
            Store = realStore,
            Fixes = new FixRunner([new RefreshRateFix(), new StartupAppFix(startup), new GameSettingsService.Undo(games), new Noctera.Core.Quiet.QuietWindowsFix(quiet), new Noctera.Core.Quiet.LighterWindowsFix(lighter), new WifiPowerFix(network), new RobloxBoostService.Undo(games.Boost)], realStore),
            Quiet = quiet,
            Lighter = lighter,
            Games = games,
            Drivers = new WindowsDriverUpdates(),
            Nvidia = new WindowsNvidiaDrivers(),
            Network = network,
            Home = new WindowsHomeNetwork(),
            StartupApps = startup,
            HeatSensors = () => new WindowsHeatSensors(),
            HeatWatch = new HeatWatchService(() => new WindowsHeatSensors(), demo: false),
            Cleaner = new FileCleaner(CleanupCatalog.ForCurrentUser()),
            RecycleBin = new WindowsRecycleBin(),
            Proof = new ProofStore(ProofStore.DefaultFile),
            ProofProbe = new WindowsProofProbe(),
            WorkModes = new WorkModeController(new WindowsWorkModeSystem(), new WorkModeStore(WorkModeStore.DefaultFolder)),
            Watcher = new ProcessWatcher(demo: false),
            Sessions = new GameSessionService(() => new WindowsHeatSensors(), new GameSessionStore(GameSessionStore.DefaultFile), new WindowsFpsAccess(), demo: false, new FpsHistoryStore(FpsHistoryStore.DefaultFile)),
            Windows = new WindowsWindowInfo(),
            Snapshots = snapshots,
            Leftovers = new WindowsLeftoverCleaner(() => snapshots.Settings.Folders),
        };
    }

    private sealed class SampleScanner : IHardwareScanner
    {
        public async Task<HardwareProfile> ScanAsync(CancellationToken ct = default)
        {
            await Task.Delay(900, ct);
            return SampleProfiles.CreatorDesktop(DateTime.Today);
        }
    }

    /// <summary>Demo mode: sizes from a made-up PC; clearing only pretends.</summary>
    private sealed class SampleCleaner : ICleaner
    {
        private readonly Dictionary<string, (long Bytes, int Files)> _sizes = new()
        {
            ["adobe-media-cache"] = (7_301_444_403, 2_184),
            ["temp"] = (2_254_857_830, 11_920),
            ["browser"] = (1_503_238_553, 8_431),
            ["crash"] = (398_458_880, 37),
            ["shader"] = (1_181_116_006, 4_502),
        };

        public async Task<IReadOnlyList<CleanupEstimate>> EstimateAsync(CancellationToken ct = default)
        {
            await Task.Delay(700, ct);
            var root = @"C:\Users\you\AppData";
            return CleanupCatalog.ForWindows(root + @"\Local", root + @"\Roaming", root + @"\Local\Temp")
                .Select(c => new CleanupEstimate(c, [c.Roots[0].Replace("*", "Default")], _sizes[c.Id].Bytes, _sizes[c.Id].Files))
                .ToList();
        }

        public async Task<CleanupResult> CleanAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default)
        {
            await Task.Delay(1200, ct);
            var chosen = _sizes.Where(s => ids.Contains(s.Key)).ToList();
            var result = new CleanupResult(chosen.Sum(s => s.Value.Bytes), chosen.Sum(s => s.Value.Files), 0,
                CleanupCatalog.ForWindows("a", "b", "c").Where(c => ids.Contains(c.Id)).Select(c => c.Name).ToList());
            foreach (var (id, _) in chosen) _sizes[id] = (0, 0);
            return result;
        }
    }
}
