using System.Text.Json;
using Noctera.Core.Hardware;

namespace Noctera.Core.WorkModes;

public enum ProcessPriority { Idle, BelowNormal, Normal, AboveNormal, High, RealTime }

/// <summary>A program running at one moment.</summary>
public sealed record RunningProcess(int Pid, string ExeName, string? Path = null);

/// <summary>Which of the two work modes: Gaming starts only for games, Creative only for creative apps.</summary>
public enum WorkModeKind { Gaming, Creative }

/// <summary>What the person chose on the two Work mode pages. Both modes are on from the start and switch themselves on and off.</summary>
public sealed record WorkModeSettings
{
    /// <summary>The Creative work mode: starts by itself when a creative app opens (Rhino, Blender, Roblox Studio, Unreal Editor…).</summary>
    public bool Creative { get; init; } = true;
    /// <summary>Creative apps the person turned off. Every other detected creative app starts the Creative work mode.</summary>
    public HashSet<string> ExcludedApps { get; init; } = [];
    /// <summary>The Gaming work mode: starts by itself when a game runs, never for creative apps, Discord, OBS or browsers.</summary>
    public bool Games { get; init; } = true;
    public bool RaisePriority { get; init; } = true;
    public bool PowerPlan { get; init; } = true;
    public bool QuietBackground { get; init; } = true;
    /// <summary>
    /// What goes first when several apps that start a work mode are open together (Rhino and Roblox, say): for each such
    /// group (its apps' names, sorted, joined with "|"), the app or apps the person chose. Several means they share priority.
    /// </summary>
    public Dictionary<string, List<string>> PriorityChoices { get; init; } = [];
}

/// <summary>Several apps that each start a work mode are open: the person picks which goes first, or shares it between them.</summary>
public sealed record PriorityQuestion(string Key, IReadOnlyList<string> Apps)
{
    public static string KeyFor(IEnumerable<string> apps) => string.Join("|", apps.OrderBy(a => a, StringComparer.OrdinalIgnoreCase));
    public string Title => Apps.Count == 2 ? $"{Apps[0]} and {Apps[1]} are both open" : $"{string.Join(", ", Apps.Take(Apps.Count - 1))} and {Apps[^1]} are open";
    public string Text => "Which one goes first? Or share priority between them. Noctera remembers your answer for these apps.";
}

/// <summary>Everything a work mode changed, so all of it can be put back, even after a crash.</summary>
public sealed record WorkModeSession
{
    public string Trigger { get; init; } = "";
    public WorkModeKind Kind { get; init; } = WorkModeKind.Creative;
    /// <summary>Every kind among the apps that share priority (both, when a creative app and a game share it).</summary>
    public List<WorkModeKind> Kinds { get; init; } = [];
    /// <summary>The apps that share priority, when the person chose to share it; empty when one app goes first.</summary>
    public List<string> Sharing { get; init; } = [];
    public DateTimeOffset Since { get; init; } = DateTimeOffset.Now;
    /// <summary>The plan that was active before, when Noctera switched it; null when it did not.</summary>
    public string? PreviousPlan { get; init; }
    public string? PreviousPlanName { get; init; }
    public string? SetPlan { get; init; }
    public string? SetPlanName { get; init; }
    public List<PriorityChange> Raised { get; init; } = [];
    public List<PriorityChange> Lowered { get; init; } = [];
    /// <summary>The app's own programs right now: one per open file for apps such as Rhino.</summary>
    public List<RunningProcess> AppProcesses { get; init; } = [];
    /// <summary>The one window the person chose to focus on, when they did.</summary>
    public int? FocusPid { get; init; }
    /// <summary>The app's other windows, slowed while one is focused.</summary>
    public List<PriorityChange> Demoted { get; init; } = [];
    /// <summary>The app's other windows put in efficiency mode while one is focused.</summary>
    public List<RunningProcess> Throttled { get; init; } = [];
}

public sealed record PriorityChange(int Pid, string ExeName, ProcessPriority From, ProcessPriority To);

public sealed record WorkModeHistoryEntry(string Trigger, DateTimeOffset Started, DateTimeOffset Ended, WorkModeKind Kind = WorkModeKind.Creative);

/// <summary>The parts of Windows a work mode touches.</summary>
public interface IWorkModeSystem
{
    bool OnBattery { get; }
    /// <summary>Id and name of the active power plan.</summary>
    (string Id, string Name)? ActivePowerPlan();
    /// <summary>The fastest plan this PC has (Ultimate or High performance), or null when it has neither.</summary>
    (string Id, string Name)? FastPowerPlan();
    bool SetPowerPlan(string id);
    /// <summary>Priority of a process, or null if it has exited or is no longer that program.</summary>
    ProcessPriority? GetPriority(int pid, string exeName);
    bool SetPriority(int pid, string exeName, ProcessPriority priority);
    /// <summary>
    /// Windows' efficiency mode (as in Task Manager): the program runs on the efficiency cores
    /// of hybrid processors such as Intel 12th gen and later. Null if it has exited or is not that program.
    /// </summary>
    bool? GetEfficiencyMode(int pid, string exeName);
    bool SetEfficiencyMode(int pid, string exeName, bool on);
}

/// <summary>Sync and backup apps that can wait while you work or play. They are slowed, never closed.</summary>
public static class BackgroundApps
{
    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["OneDrive.exe"] = "OneDrive",
        ["Dropbox.exe"] = "Dropbox",
        ["GoogleDriveFS.exe"] = "Google Drive",
        ["CoreSync.exe"] = "Creative Cloud sync",
        ["iCloudDrive.exe"] = "iCloud Drive",
        ["iCloudPhotos.exe"] = "iCloud Photos",
        ["MEGAsync.exe"] = "MEGA",
        ["pCloud.exe"] = "pCloud",
        ["SearchProtocolHost.exe"] = "Windows Search",
    };
}

/// <summary>Recognises games started from the usual game libraries, by where the program lives.</summary>
public static class GameDetector
{
    private static readonly string[] Libraries =
        [@"\steamapps\common\", @"\epic games\", @"\gog galaxy\games\", @"\ea games\", @"\xboxgames\", @"\riot games\", @"\ubisoft game launcher\games\"];

    private static readonly string[] NotGames =
        ["launcher", "crash", "redist", "setup", "installer", "unins", "helper", "report", "easyanticheat", "battleye", "updater", "vc_redist", "dxsetup"];

    /// <summary>Popular games that install outside the stores' library folders, by program name.</summary>
    private static readonly Dictionary<string, string> Standalone = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RobloxPlayerBeta.exe"] = "Roblox",
        ["Minecraft.Windows.exe"] = "Minecraft",
        ["Overwatch.exe"] = "Overwatch 2",
        ["Diablo IV.exe"] = "Diablo IV",
        ["Diablo III64.exe"] = "Diablo III",
        ["cod.exe"] = "Call of Duty",
        ["Wow.exe"] = "World of Warcraft",
        ["Hearthstone.exe"] = "Hearthstone",
        ["StarCraft II.exe"] = "StarCraft II",
        ["League of Legends.exe"] = "League of Legends",
        ["VALORANT-Win64-Shipping.exe"] = "Valorant",
        ["GTA5.exe"] = "Grand Theft Auto V",
        ["GTA5_Enhanced.exe"] = "Grand Theft Auto V",
        ["RDR2.exe"] = "Red Dead Redemption 2",
        ["FortniteClient-Win64-Shipping.exe"] = "Fortnite",
        ["GenshinImpact.exe"] = "Genshin Impact",
        ["osu!.exe"] = "osu!",
        ["RocketLeague.exe"] = "Rocket League",
        ["r5apex.exe"] = "Apex Legends",
        ["cs2.exe"] = "Counter-Strike 2",
        ["dota2.exe"] = "Dota 2",
    };

    /// <summary>Programs that go full screen without being games: these never count as one.</summary>
    private static readonly HashSet<string> NotFullScreenGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "Noctera.exe", "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe", "vivaldi.exe",
        "vlc.exe", "mpc-hc64.exe", "mpc-be64.exe", "PotPlayerMini64.exe", "Video.UI.exe", "Microsoft.Media.Player.exe",
        "POWERPNT.EXE", "Teams.exe", "ms-teams.exe", "Zoom.exe", "obs64.exe", "ApplicationFrameHost.exe", "LockApp.exe",
        "ScreenClippingHost.exe", "SnippingTool.exe", "Netflix.exe", "Spotify.exe", "Discord.exe",
    };

    public static bool IsGame(RunningProcess p)
    {
        if (Standalone.ContainsKey(p.ExeName) || IsMinecraftJava(p)) return true;
        if (p.Path is not { } path) return false;
        var lower = path.Replace('/', '\\').ToLowerInvariant();
        if (!Libraries.Any(lower.Contains)) return false;
        var exe = p.ExeName.ToLowerInvariant();
        return !NotGames.Any(exe.Contains) && AppCatalog.ByExe(exe) is null;
    }

    /// <summary>
    /// A program filling the screen, as games do: counts as a game unless it is a browser, a video player,
    /// a presentation or a creative app (those have their own work mode).
    /// </summary>
    public static bool IsFullScreenGame(RunningProcess p) =>
        !NotFullScreenGames.Contains(p.ExeName) && AppCatalog.ByExe(p.ExeName) is null
        && !(p.Path ?? "").Replace('/', '\\').Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase);

    // Minecraft Java runs as Java, from the launcher's own runtime folder.
    // Where launchers keep the Java that runs Minecraft: the official one, and clients such as Lunar, Badlion, Feather, Prism and CurseForge.
    private static readonly string[] MinecraftJavaFolders =
    [
        @"\.minecraft\", @"\minecraft launcher\", @"\minecraft\runtime\", @"\.lunarclient\", @"\badlion client\", @"\.badlion\",
        @"\.feather\", @"\feather launcher\", @"\prismlauncher\", @"\multimc\", @"\curseforge\minecraft\", @"\modrinthapp\",
        @"\com.modrinth.theseus\", @"\.tlauncher\", @"\atlauncher\", @"\gdlauncher", @"\salwyrr", @"\labymod",
    ];

    public static bool IsMinecraftJava(RunningProcess p) =>
        (p.ExeName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) || p.ExeName.Equals("java.exe", StringComparison.OrdinalIgnoreCase))
        && p.Path is { } path && MinecraftJavaFolders.Any(f => path.Replace('/', '\\').Contains(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>"Cyberpunk2077.exe" → "Cyberpunk2077"; the folder under the library is often nicer, e.g. "Cyberpunk 2077".</summary>
    public static string NameOf(RunningProcess p)
    {
        if (Standalone.TryGetValue(p.ExeName, out var known)) return known;
        if (IsMinecraftJava(p)) return "Minecraft";
        var path = (p.Path ?? "").Replace('/', '\\');
        var lower = path.ToLowerInvariant();
        foreach (var lib in Libraries)
        {
            var i = lower.IndexOf(lib, StringComparison.Ordinal);
            if (i < 0) continue;
            var rest = path[(i + lib.Length)..];
            var cut = rest.IndexOf('\\');
            if (cut > 0) return rest[..cut];
        }
        return Path.GetFileNameWithoutExtension(p.ExeName);
    }
}

/// <summary>Small JSON files for settings, the session in progress, and the history.</summary>
public sealed class WorkModeStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera");

    private string SettingsFile => Path.Combine(folder, "workmode-settings.json");
    private string SessionFile => Path.Combine(folder, "workmode-session.json");
    private string HistoryFile => Path.Combine(folder, "workmode-history.json");

    public WorkModeSettings LoadSettings() => Read<WorkModeSettings>(SettingsFile) ?? new WorkModeSettings();
    public void SaveSettings(WorkModeSettings s) => Write(SettingsFile, s);

    public WorkModeSession? LoadSession() => Read<WorkModeSession>(SessionFile);
    public void SaveSession(WorkModeSession s) => Write(SessionFile, s);
    public void ClearSession() { if (File.Exists(SessionFile)) File.Delete(SessionFile); }

    public IReadOnlyList<WorkModeHistoryEntry> LoadHistory() => Read<List<WorkModeHistoryEntry>>(HistoryFile) ?? [];
    public void AddHistory(WorkModeHistoryEntry e)
    {
        Write(HistoryFile, LoadHistory().Prepend(e).Take(20).ToList());
        new Recap.YearStatsStore(folder).Add(e); // the year's totals, for Noctera Wrapped
    }

    private static T? Read<T>(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) : default; }
        catch (JsonException) { return default; }
    }

    private void Write<T>(string file, T value)
    {
        Directory.CreateDirectory(folder);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, file, overwrite: true);
    }
}

/// <summary>
/// Starts a work mode when a chosen app or a game opens and puts everything back when it closes.
/// Only ever changes things that were at their normal setting, and only puts back what is still
/// as Noctera left it: a change the person made themselves in the meantime is kept.
/// </summary>
public sealed class WorkModeController
{
    private readonly IWorkModeSystem _system;
    private readonly WorkModeStore _store;
    private readonly object _gate = new();
    private WorkModeSession? _session;

    public WorkModeController(IWorkModeSystem system, WorkModeStore store)
    {
        _system = system;
        _store = store;
        Settings = store.LoadSettings();
    }

    public WorkModeSettings Settings { get; private set; }
    public IReadOnlyList<WorkModeHistoryEntry> History => _store.LoadHistory();
    public WorkModeSession? Session { get { lock (_gate) return _session; } }
    /// <summary>Several qualifying apps are open and the person hasn't said which goes first; null otherwise.</summary>
    public PriorityQuestion? Question { get { lock (_gate) return _question; } }
    /// <summary>The apps open now that could start a work mode, when more than one is: for the "which goes first" choice.</summary>
    public IReadOnlyList<string> Contenders { get { lock (_gate) return _contenders; } }
    private PriorityQuestion? _question;
    private IReadOnlyList<string> _contenders = [];
    private IReadOnlyList<RunningProcess> _lastRunning = [];
    private int? _lastFullScreen;
    private DateTimeOffset _lastTick;

    /// <summary>
    /// Records which of the open apps go first, for this group of apps (one name: it goes first; several: they share).
    /// Applied straight away, and every time the same apps are open together again.
    /// </summary>
    public void Choose(IReadOnlyList<string> apps, IReadOnlyList<string> first)
    {
        var key = PriorityQuestion.KeyFor(apps);
        var choices = new Dictionary<string, List<string>>(Settings.PriorityChoices) { [key] = first.ToList() };
        UpdateSettings(Settings with { PriorityChoices = choices });
        Tick(_lastRunning, _lastTick == default ? DateTimeOffset.Now : _lastTick, _lastFullScreen);
    }

    /// <summary>Forgets the choice for the apps open now, so the question comes back.</summary>
    public void AskAgain()
    {
        if (Contenders.Count < 2) return;
        var choices = new Dictionary<string, List<string>>(Settings.PriorityChoices);
        choices.Remove(PriorityQuestion.KeyFor(Contenders));
        UpdateSettings(Settings with { PriorityChoices = choices });
        Tick(_lastRunning, _lastTick == default ? DateTimeOffset.Now : _lastTick, _lastFullScreen);
    }

    /// <summary>
    /// What goes first among everything open that could start a work mode: the only one; the one or ones the person chose
    /// for this group; or, until they choose, the first (creative apps before games). Null when nothing qualifies.
    /// </summary>
    public static (string Name, IReadOnlyList<RunningProcess> Processes, WorkModeKind Kind, List<WorkModeKind> Kinds, List<string> Sharing)? Pick(
        WorkModeSettings s, IReadOnlyList<RunningProcess> running, int? fullScreenPid, out IReadOnlyList<string> contenders, out bool asked)
    {
        var all = Candidates(s, running, fullScreenPid).ToList();
        contenders = all.Count > 1 ? all.Select(c => c.Name).ToList() : [];
        asked = true;
        if (all.Count == 0) return null;
        var chosen = all.Take(1).ToList();
        if (all.Count > 1)
        {
            if (s.PriorityChoices.TryGetValue(PriorityQuestion.KeyFor(contenders), out var pick) && all.Where(c => pick.Contains(c.Name)).ToList() is { Count: > 0 } picked)
                chosen = picked;
            else asked = false;
        }
        var sharing = chosen.Count > 1 ? chosen.Select(c => c.Name).ToList() : [];
        var name = chosen.Count > 1 ? string.Join(" + ", sharing) : chosen[0].Name;
        return (name, chosen.SelectMany(c => c.Processes).ToList(), chosen[0].Kind, chosen.Select(c => c.Kind).Distinct().ToList(), sharing);
    }
    public event Action? Changed;
    /// <summary>A work mode that just ended on its own (the app or game closed), with when. Raised after Changed, outside the lock.</summary>
    public event Action<WorkModeSession, DateTimeOffset>? Ended;
    private (WorkModeSession Session, DateTimeOffset At)? _ended;

    /// <summary>Puts back what a work mode left behind when Noctera last closed without finishing it.</summary>
    public bool Recover()
    {
        lock (_gate)
        {
            if (_store.LoadSession() is not { } left) return false;
            _session = left;
            End(DateTimeOffset.Now);
        }
        Changed?.Invoke();
        return true;
    }

    public void UpdateSettings(WorkModeSettings settings)
    {
        lock (_gate)
        {
            Settings = settings;
            _store.SaveSettings(settings);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Which creative app or game should start a work mode, from what is running now. Creative apps only ever start the
    /// Creative mode and games only the Gaming mode; launchers, Discord, OBS and browsers start neither.
    /// </summary>
    public static (string Name, IReadOnlyList<RunningProcess> Processes, WorkModeKind Kind)? FindTrigger(
        WorkModeSettings s, IReadOnlyList<RunningProcess> running, int? fullScreenPid = null) =>
        Candidates(s, running, fullScreenPid).FirstOrDefault() is { Name: not null } c ? c : null;

    /// <summary>Every app or game that could start a work mode now, creative apps first.</summary>
    public static IEnumerable<(string Name, IReadOnlyList<RunningProcess> Processes, WorkModeKind Kind)> Candidates(
        WorkModeSettings s, IReadOnlyList<RunningProcess> running, int? fullScreenPid = null)
    {
        if (s.Creative)
            foreach (var group in running.GroupBy(p => AppCatalog.ByExe(p.ExeName)).Where(g => g.Key is not null))
            {
                var app = group.Key!;
                if (app.Category == AppCategory.Gaming || s.ExcludedApps.Contains(app.Name)) continue;
                yield return (app.Name, group.ToList(), WorkModeKind.Creative);
            }
        if (!s.Games) yield break;
        var games = running.Where(GameDetector.IsGame).ToList();
        foreach (var name in games.Select(GameDetector.NameOf).Distinct())
            yield return (name, games.Where(g => GameDetector.NameOf(g) == name).ToList(), WorkModeKind.Gaming);
        // Any other program filling the screen, as games do.
        if (games.Count == 0 && running.FirstOrDefault(p => p.Pid == fullScreenPid) is { } full && GameDetector.IsFullScreenGame(full))
            yield return (GameDetector.NameOf(full), running.Where(p => p.ExeName.Equals(full.ExeName, StringComparison.OrdinalIgnoreCase)).ToList(), WorkModeKind.Gaming);
    }

    /// <summary>Called every few seconds with what is running.</summary>
    // Programs that went full screen like a game: they stay the game until they close, so alt-tabbing out does not end the mode.
    private readonly HashSet<string> _fullScreenGames = new(StringComparer.OrdinalIgnoreCase);

    public void Tick(IReadOnlyList<RunningProcess> running, DateTimeOffset now, int? fullScreenPid = null)
    {
        var changed = false;
        lock (_gate)
        {
            if (running.FirstOrDefault(p => p.Pid == fullScreenPid) is { } full && GameDetector.IsFullScreenGame(full))
                _fullScreenGames.Add(full.ExeName);
            _fullScreenGames.RemoveWhere(exe => running.All(p => !p.ExeName.Equals(exe, StringComparison.OrdinalIgnoreCase)));
            if (fullScreenPid is null || running.All(p => p.Pid != fullScreenPid))
                fullScreenPid = running.FirstOrDefault(p => _fullScreenGames.Contains(p.ExeName))?.Pid;
            _lastRunning = running;
            _lastFullScreen = fullScreenPid;
            _lastTick = now;
            var trigger = Pick(Settings, running, fullScreenPid, out var contenders, out var asked);
            var question = asked ? null : new PriorityQuestion(PriorityQuestion.KeyFor(contenders), contenders);
            if (question != _question || !contenders.SequenceEqual(_contenders)) changed = true;
            _question = question;
            _contenders = contenders;
            if (trigger is null)
            {
                if (_session is not null) { _ended = (_session, now); End(now); changed = true; }
            }
            else if (_session is null || _session.Kind != trigger.Value.Kind)
            {
                // A different mode (a game after a creative app closed, say): the first ends and puts everything back, then the other starts.
                if (_session is not null) { _ended = (_session, now); End(now); }
                Start(trigger.Value.Name, trigger.Value.Kind, trigger.Value.Processes, running, now);
                _session = _session! with { Kinds = trigger.Value.Kinds, Sharing = trigger.Value.Sharing };
                _store.SaveSession(_session);
                changed = true;
            }
            else
            {
                // Same mode, perhaps a new app or new windows of it: raise those too, and catch new background apps.
                var app = trigger.Value.Processes;
                if (_session.Trigger != trigger.Value.Name || (_session.FocusPid is { } f && app.All(p => p.Pid != f)))
                {
                    Unfocus(_session); // another app, or the focused file was closed
                    changed = true;
                }
                var s = _session with
                {
                    Trigger = trigger.Value.Name, Kind = trigger.Value.Kind, Kinds = trigger.Value.Kinds, Sharing = trigger.Value.Sharing,
                    AppProcesses = app.ToList(), FocusPid = _session.FocusPid,
                };
                changed |= s.Trigger != _session.Trigger || !s.AppProcesses.Select(p => p.Pid).SequenceEqual(_session.AppProcesses.Select(p => p.Pid));
                changed |= Unraise(s, app) | Raise(s, app) | Quiet(s, running);
                if (s.FocusPid is not null) changed |= Demote(s, app);
                _session = s;
                if (changed) _store.SaveSession(s);
            }
        }
        if (changed) Changed?.Invoke();
        (WorkModeSession Session, DateTimeOffset At)? ended;
        lock (_gate) { ended = _ended; _ended = null; }
        if (ended is { } e) Ended?.Invoke(e.Session, e.At);
    }

    /// <summary>
    /// Puts one of the app's windows first: it gets above-normal priority, and the app's other
    /// windows drop to below normal and efficiency mode, until released, that file closes, or the work mode ends.
    /// </summary>
    public bool Focus(int pid)
    {
        lock (_gate)
        {
            if (_session is not { } s || s.AppProcesses.FirstOrDefault(p => p.Pid == pid) is not { } target) return false;
            if (s.FocusPid is not null) Unfocus(s);
            s = _session!;
            if (_system.GetPriority(target.Pid, target.ExeName) == ProcessPriority.Normal &&
                _system.SetPriority(target.Pid, target.ExeName, ProcessPriority.AboveNormal))
                s.Raised.Add(new PriorityChange(target.Pid, target.ExeName, ProcessPriority.Normal, ProcessPriority.AboveNormal));
            s = s with { FocusPid = pid };
            Demote(s, s.AppProcesses);
            _session = s;
            _store.SaveSession(s);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Gives every window of the app the same footing again.</summary>
    public void Release()
    {
        lock (_gate)
        {
            if (_session is not { FocusPid: not null }) return;
            Unfocus(_session);
            _store.SaveSession(_session!);
        }
        Changed?.Invoke();
    }

    private bool Demote(WorkModeSession s, IReadOnlyList<RunningProcess> app)
    {
        var any = false;
        foreach (var p in app.Where(p => p.Pid != s.FocusPid))
        {
            if (s.Demoted.All(d => d.Pid != p.Pid) &&
                _system.GetPriority(p.Pid, p.ExeName) is { } now and (ProcessPriority.Normal or ProcessPriority.AboveNormal) &&
                _system.SetPriority(p.Pid, p.ExeName, ProcessPriority.BelowNormal))
            {
                s.Demoted.Add(new PriorityChange(p.Pid, p.ExeName, now, ProcessPriority.BelowNormal));
                any = true;
            }
            if (s.Throttled.All(t => t.Pid != p.Pid) &&
                _system.GetEfficiencyMode(p.Pid, p.ExeName) == false &&
                _system.SetEfficiencyMode(p.Pid, p.ExeName, true))
            {
                s.Throttled.Add(p);
                any = true;
            }
        }
        return any;
    }

    private void Unfocus(WorkModeSession s)
    {
        foreach (var d in s.Demoted)
            if (_system.GetPriority(d.Pid, d.ExeName) == d.To)
                _system.SetPriority(d.Pid, d.ExeName, d.From);
        foreach (var t in s.Throttled)
            if (_system.GetEfficiencyMode(t.Pid, t.ExeName) is not false)
                _system.SetEfficiencyMode(t.Pid, t.ExeName, false);
        _session = s with { FocusPid = null, Demoted = [], Throttled = [] };
    }

    /// <summary>Ends any work mode now, for when Noctera closes or work modes are turned off.</summary>
    public void Stop()
    {
        bool had;
        lock (_gate)
        {
            had = _session is not null;
            if (had) End(DateTimeOffset.Now);
        }
        if (had) Changed?.Invoke();
    }

    /// <summary>
    /// Only Balanced and Power saver are switched away from. Ultimate, High performance and makers' own
    /// gaming plans are already fast, and someone chose them.
    /// </summary>
    public static bool IsSlowPlan((string Id, string Name) plan) =>
        plan.Id.Equals("381b4222-f694-41f0-9685-ff5bb260df2e", StringComparison.OrdinalIgnoreCase)      // Balanced
        || plan.Id.Equals("a1841308-3541-4fab-bc81-f71556f20b4a", StringComparison.OrdinalIgnoreCase)   // Power saver
        || plan.Name.Equals("Balanced", StringComparison.OrdinalIgnoreCase)
        || plan.Name.Equals("Power saver", StringComparison.OrdinalIgnoreCase);

    private void Start(string name, WorkModeKind kind, IReadOnlyList<RunningProcess> app, IReadOnlyList<RunningProcess> running, DateTimeOffset now)
    {
        var s = new WorkModeSession { Trigger = name, Kind = kind, Since = now, AppProcesses = app.ToList() };
        if (Settings.PowerPlan && !_system.OnBattery && _system.ActivePowerPlan() is { } current && IsSlowPlan(current)
            && _system.FastPowerPlan() is { } fast && !string.Equals(current.Id, fast.Id, StringComparison.OrdinalIgnoreCase))
        {
            // Saved before switching, so a crash in between still leaves a way back.
            s = s with { PreviousPlan = current.Id, PreviousPlanName = current.Name, SetPlan = fast.Id, SetPlanName = fast.Name };
            _store.SaveSession(s);
            if (!_system.SetPowerPlan(fast.Id))
                s = s with { PreviousPlan = null, PreviousPlanName = null, SetPlan = null, SetPlanName = null };
        }
        Raise(s, app);
        Quiet(s, running);
        _session = s;
        _store.SaveSession(s);
    }

    private bool Raise(WorkModeSession s, IReadOnlyList<RunningProcess> app)
    {
        if (!Settings.RaisePriority) return false;
        var any = false;
        foreach (var p in app.Where(p => s.Raised.All(r => r.Pid != p.Pid)))
            if (_system.GetPriority(p.Pid, p.ExeName) == ProcessPriority.Normal &&
                _system.SetPriority(p.Pid, p.ExeName, ProcessPriority.AboveNormal))
            {
                s.Raised.Add(new PriorityChange(p.Pid, p.ExeName, ProcessPriority.Normal, ProcessPriority.AboveNormal));
                any = true;
            }
        return any;
    }

    /// <summary>Puts back apps that no longer go first: another app was chosen instead, or they closed.</summary>
    private bool Unraise(WorkModeSession s, IReadOnlyList<RunningProcess> app)
    {
        var gone = s.Raised.Where(r => app.All(p => p.Pid != r.Pid)).ToList();
        foreach (var r in gone)
        {
            if (_system.GetPriority(r.Pid, r.ExeName) == r.To) _system.SetPriority(r.Pid, r.ExeName, r.From);
            s.Raised.Remove(r);
        }
        return gone.Count > 0;
    }

    private bool Quiet(WorkModeSession s, IReadOnlyList<RunningProcess> running)
    {
        if (!Settings.QuietBackground) return false;
        var any = false;
        foreach (var p in running.Where(p => BackgroundApps.Known.ContainsKey(p.ExeName) && s.Lowered.All(l => l.Pid != p.Pid)))
            if (_system.GetPriority(p.Pid, p.ExeName) == ProcessPriority.Normal &&
                _system.SetPriority(p.Pid, p.ExeName, ProcessPriority.BelowNormal))
            {
                s.Lowered.Add(new PriorityChange(p.Pid, p.ExeName, ProcessPriority.Normal, ProcessPriority.BelowNormal));
                any = true;
            }
        return any;
    }

    private void End(DateTimeOffset now)
    {
        Unfocus(_session!);
        var s = _session!;
        if (s.PreviousPlan is { } previous &&
            string.Equals(_system.ActivePowerPlan()?.Id, s.SetPlan, StringComparison.OrdinalIgnoreCase))
            _system.SetPowerPlan(previous);
        foreach (var c in s.Raised.Concat(s.Lowered))
            if (_system.GetPriority(c.Pid, c.ExeName) == c.To)
                _system.SetPriority(c.Pid, c.ExeName, c.From);
        _store.AddHistory(new WorkModeHistoryEntry(s.Trigger, s.Since, now, s.Kind));
        _store.ClearSession();
        _session = null;
    }
}
