using Noctera.Core.WorkModes;
using Xunit;

namespace Noctera.Core.Tests;

public class WorkModeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "noctera-wm-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSystem _pc = new();
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 14, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private sealed class FakeSystem : IWorkModeSystem
    {
        public const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
        public const string High = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        public string Plan = Balanced;
        public bool HasFastPlan = true;
        public bool OnBattery { get; set; }
        public readonly Dictionary<int, (string Exe, ProcessPriority Priority)> Processes = [];

        public string? PlanName;
        public (string Id, string Name)? ActivePowerPlan() => (Plan, PlanName ?? (Plan == High ? "High performance" : "Balanced"));
        public (string Id, string Name)? FastPowerPlan() => HasFastPlan ? (High, "High performance") : null;
        public bool SetPowerPlan(string id) { Plan = id; return true; }
        public ProcessPriority? GetPriority(int pid, string exe) =>
            Processes.TryGetValue(pid, out var p) && p.Exe == exe ? p.Priority : null;
        public bool SetPriority(int pid, string exe, ProcessPriority priority)
        {
            if (GetPriority(pid, exe) is null) return false;
            Processes[pid] = (exe, priority);
            return true;
        }

        public readonly HashSet<int> Efficient = [];
        public bool? GetEfficiencyMode(int pid, string exe) => GetPriority(pid, exe) is null ? null : Efficient.Contains(pid);
        public bool SetEfficiencyMode(int pid, string exe, bool on)
        {
            if (GetPriority(pid, exe) is null) return false;
            if (on) Efficient.Add(pid); else Efficient.Remove(pid);
            return true;
        }

        public RunningProcess Run(int pid, string exe, string? path = null, ProcessPriority priority = ProcessPriority.Normal)
        {
            Processes[pid] = (exe, priority);
            return new RunningProcess(pid, exe, path);
        }
    }

    private WorkModeController Controller(bool enabled = true)
    {
        var c = new WorkModeController(_pc, new WorkModeStore(_folder));
        c.UpdateSettings(c.Settings with { Creative = enabled, Games = enabled });
        return c;
    }

    [Fact]
    public void Opening_a_creative_app_starts_a_work_mode_and_closing_it_puts_everything_back()
    {
        var c = Controller();
        var zbrush = _pc.Run(10, "ZBrush.exe");
        var onedrive = _pc.Run(20, "OneDrive.exe");
        var browser = _pc.Run(30, "chrome.exe");

        c.Tick([zbrush, onedrive, browser], T0);
        Assert.Equal("ZBrush", c.Session!.Trigger);
        Assert.Equal(FakeSystem.High, _pc.Plan);
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[10].Priority);
        Assert.Equal(ProcessPriority.BelowNormal, _pc.Processes[20].Priority);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[30].Priority);

        c.Tick([onedrive, browser], T0.AddMinutes(40));
        Assert.Null(c.Session);
        Assert.Equal(FakeSystem.Balanced, _pc.Plan);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[20].Priority);
        Assert.Equal("ZBrush", Assert.Single(new WorkModeStore(_folder).LoadHistory()).Trigger);
    }

    [Fact]
    public void Nothing_happens_while_work_modes_are_off()
    {
        var c = Controller(enabled: false);
        c.Tick([_pc.Run(10, "Rhino.exe"), _pc.Run(20, "Dropbox.exe")], T0);
        Assert.Null(c.Session);
        Assert.Equal(FakeSystem.Balanced, _pc.Plan);
        Assert.All(_pc.Processes.Values, p => Assert.Equal(ProcessPriority.Normal, p.Priority));
    }

    [Fact]
    public void Turned_off_apps_and_game_launchers_do_not_start_one()
    {
        var c = Controller();
        c.UpdateSettings(c.Settings with { ExcludedApps = ["Rhino"] });
        c.Tick([_pc.Run(10, "Rhino.exe"), _pc.Run(11, "steam.exe")], T0);
        Assert.Null(c.Session);
    }

    [Fact]
    public void Games_from_a_library_start_one_and_their_helpers_do_not()
    {
        var c = Controller();
        c.Tick([_pc.Run(5, "UnityCrashHandler64.exe", @"D:\SteamLibrary\steamapps\common\Some Game\UnityCrashHandler64.exe")], T0);
        Assert.Null(c.Session);
        c.Tick([_pc.Run(6, "Cyberpunk2077.exe", @"C:\Program Files (x86)\Steam\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe")], T0);
        Assert.Equal("Cyberpunk 2077", c.Session!.Trigger);
    }

    [Fact]
    public void Settings_the_person_changed_meanwhile_are_kept()
    {
        var c = Controller();
        var rhino = _pc.Run(10, "Rhino.exe");
        var dropbox = _pc.Run(20, "Dropbox.exe");
        c.Tick([rhino, dropbox], T0);

        _pc.Plan = "my-own-plan";                                   // they picked another plan
        _pc.Processes[20] = ("Dropbox.exe", ProcessPriority.High);  // and raised Dropbox by hand
        c.Tick([dropbox], T0.AddMinutes(5));

        Assert.Equal("my-own-plan", _pc.Plan);
        Assert.Equal(ProcessPriority.High, _pc.Processes[20].Priority);
    }

    [Fact]
    public void Programs_not_at_normal_priority_are_left_alone()
    {
        var c = Controller();
        c.Tick([_pc.Run(10, "blender.exe", priority: ProcessPriority.High), _pc.Run(20, "OneDrive.exe", priority: ProcessPriority.Idle)], T0);
        Assert.NotNull(c.Session);
        Assert.Equal(ProcessPriority.High, _pc.Processes[10].Priority);
        Assert.Equal(ProcessPriority.Idle, _pc.Processes[20].Priority);
        Assert.Empty(c.Session!.Raised);
        Assert.Empty(c.Session.Lowered);
    }

    [Fact]
    public void On_battery_the_power_plan_is_not_touched()
    {
        _pc.OnBattery = true;
        var c = Controller();
        c.Tick([_pc.Run(10, "Maya.exe")], T0);
        Assert.NotNull(c.Session);
        Assert.Equal(FakeSystem.Balanced, _pc.Plan);
        Assert.Null(c.Session!.PreviousPlan);
    }

    [Fact]
    public void A_work_mode_left_by_a_crash_is_put_back_on_the_next_start()
    {
        var c = Controller();
        c.Tick([_pc.Run(10, "ZBrush.exe"), _pc.Run(20, "OneDrive.exe")], T0);
        Assert.Equal(FakeSystem.High, _pc.Plan);
        // Noctera is killed here: no Stop(). Next launch:
        var next = new WorkModeController(_pc, new WorkModeStore(_folder));
        Assert.True(next.Recover());
        Assert.Equal(FakeSystem.Balanced, _pc.Plan);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[10].Priority);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[20].Priority);
        Assert.False(new WorkModeController(_pc, new WorkModeStore(_folder)).Recover());
    }

    [Fact]
    public void Switching_apps_keeps_the_mode_and_raises_the_new_app()
    {
        var c = Controller();
        c.Tick([_pc.Run(10, "ZBrush.exe")], T0);
        var rhino = _pc.Run(11, "Rhino.exe");
        c.Tick([rhino], T0.AddMinutes(1));
        Assert.Equal("Rhino", c.Session!.Trigger);
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[11].Priority);
        Assert.Equal(FakeSystem.High, _pc.Plan);
    }

    [Fact]
    public void Stop_puts_everything_back()
    {
        var c = Controller();
        c.Tick([_pc.Run(10, "ZBrush.exe")], T0);
        c.Stop();
        Assert.Null(c.Session);
        Assert.Equal(FakeSystem.Balanced, _pc.Plan);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[10].Priority);
    }

    [Fact]
    public void Focusing_one_rhino_file_slows_the_others_until_released()
    {
        var c = Controller();
        var chair = _pc.Run(10, "Rhino.exe");
        var facade = _pc.Run(11, "Rhino.exe");
        var site = _pc.Run(12, "Rhino.exe");
        c.Tick([chair, facade, site], T0);
        Assert.All(new[] { 10, 11, 12 }, pid => Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[pid].Priority));

        Assert.True(c.Focus(11));
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[11].Priority);
        Assert.Equal(ProcessPriority.BelowNormal, _pc.Processes[10].Priority);
        Assert.Equal(ProcessPriority.BelowNormal, _pc.Processes[12].Priority);
        Assert.Equal([10, 12], _pc.Efficient.Order());

        c.Release();
        Assert.Null(c.Session!.FocusPid);
        Assert.All(new[] { 10, 11, 12 }, pid => Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[pid].Priority));
        Assert.Empty(_pc.Efficient);
    }

    [Fact]
    public void Closing_the_focused_file_gives_the_others_their_speed_back()
    {
        var c = Controller();
        var a = _pc.Run(10, "Rhino.exe");
        var b = _pc.Run(11, "Rhino.exe");
        c.Tick([a, b], T0);
        c.Focus(10);
        _pc.Processes.Remove(10);
        c.Tick([b], T0.AddMinutes(2));
        Assert.Null(c.Session!.FocusPid);
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[11].Priority);
        Assert.Empty(_pc.Efficient);
    }

    [Fact]
    public void A_file_opened_while_focused_waits_behind_the_focused_one()
    {
        var c = Controller();
        var a = _pc.Run(10, "Rhino.exe");
        c.Tick([a], T0);
        c.Focus(10);
        var late = _pc.Run(13, "Rhino.exe");
        c.Tick([a, late], T0.AddMinutes(1));
        Assert.Equal(ProcessPriority.BelowNormal, _pc.Processes[13].Priority);
        Assert.Contains(13, _pc.Efficient);
    }

    [Fact]
    public void Ending_the_work_mode_while_focused_puts_everything_back_to_normal()
    {
        var c = Controller();
        var a = _pc.Run(10, "Rhino.exe");
        var b = _pc.Run(11, "Rhino.exe");
        c.Tick([a, b], T0);
        c.Focus(10);
        c.Stop();
        Assert.All(new[] { 10, 11 }, pid => Assert.Equal(ProcessPriority.Normal, _pc.Processes[pid].Priority));
        Assert.Empty(_pc.Efficient);
        Assert.Equal(FakeSystem.Balanced, _pc.Plan);
    }

    [Fact]
    public void Only_the_apps_own_windows_can_be_focused()
    {
        var c = Controller();
        c.Tick([_pc.Run(10, "Rhino.exe"), _pc.Run(20, "OneDrive.exe")], T0);
        Assert.False(c.Focus(20));
        Assert.False(c.Focus(999));
        Assert.Null(c.Session!.FocusPid);
    }

    [Fact]
    public void Efficiency_mode_the_person_set_themselves_is_left_alone()
    {
        var c = Controller();
        var a = _pc.Run(10, "Rhino.exe");
        var b = _pc.Run(11, "Rhino.exe");
        _pc.Efficient.Add(11);   // they had put this one in efficiency mode already
        c.Tick([a, b], T0);
        c.Focus(10);
        c.Release();
        Assert.Contains(11, _pc.Efficient);
    }

    private static readonly WorkModeSettings GamesOn = new() { Creative = false, Games = true };

    [Theory]
    [InlineData("RobloxPlayerBeta.exe", @"C:\Users\isaac\AppData\Local\Roblox\Versions\version-1a2b\RobloxPlayerBeta.exe", "Roblox")]
    [InlineData("Overwatch.exe", @"C:\Program Files (x86)\Overwatch\_retail_\Overwatch.exe", "Overwatch 2")]
    [InlineData("javaw.exe", @"C:\Users\isaac\AppData\Roaming\.minecraft\runtime\java-runtime-delta\bin\javaw.exe", "Minecraft")]
    [InlineData("Cyberpunk2077.exe", @"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "Cyberpunk 2077")]
    public void Games_outside_the_stores_are_found_too(string exe, string path, string name)
    {
        var t = WorkModeController.FindTrigger(GamesOn, [new RunningProcess(42, exe, path)]);
        Assert.Equal(name, t?.Name);
    }

    [Fact]
    public void Other_java_programs_are_not_minecraft() =>
        Assert.Null(WorkModeController.FindTrigger(GamesOn, [new RunningProcess(42, "javaw.exe", @"C:\Program Files\Java\bin\javaw.exe")]));

    [Fact]
    public void Any_program_filling_the_screen_counts_as_a_game()
    {
        RunningProcess[] running = [new(7, "IndieThing.exe", @"E:\Games\IndieThing\IndieThing.exe"), new(8, "chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe")];
        Assert.Equal("IndieThing", WorkModeController.FindTrigger(GamesOn, running, fullScreenPid: 7)?.Name);
        Assert.Null(WorkModeController.FindTrigger(GamesOn, running, fullScreenPid: 8));   // a full-screen video
        Assert.Null(WorkModeController.FindTrigger(GamesOn, running));                     // not full screen
        Assert.Null(WorkModeController.FindTrigger(GamesOn with { Games = false }, running, fullScreenPid: 7));
    }

    [Fact]
    public void A_full_screen_game_stays_the_game_while_you_alt_tab_until_it_closes()
    {
        var c = Controller();
        c.UpdateSettings(c.Settings with { Games = true });
        RunningProcess game = new(7, "IndieThing.exe", @"E:\Games\IndieThing\IndieThing.exe");
        c.Tick([game], T0, fullScreenPid: 7);
        Assert.Equal("IndieThing", c.Session?.Trigger);
        c.Tick([game], T0.AddSeconds(3));                 // alt-tabbed to Discord
        Assert.Equal("IndieThing", c.Session?.Trigger);
        c.Tick([], T0.AddSeconds(6));                     // closed
        Assert.Null(c.Session);
        c.Tick([game with { Pid = 9 }], T0.AddSeconds(9)); // opened again, in a window this time
        Assert.Null(c.Session);
    }

    [Fact]
    public void A_pc_already_on_ultimate_performance_keeps_it()
    {
        _pc.Plan = "5d1f3c2a-0000-4000-8000-123456789abc";   // Ultimate, added with its own id
        _pc.PlanName = "Ultimate Performance";
        var c = Controller();
        c.UpdateSettings(c.Settings with { Games = true });
        c.Tick([new RunningProcess(7, "RobloxPlayerBeta.exe", @"C:\Users\i\AppData\Local\Roblox\Versions\v\RobloxPlayerBeta.exe")], T0);
        Assert.Equal("Roblox", c.Session?.Trigger);
        Assert.Null(c.Session?.SetPlan);
        Assert.Equal("5d1f3c2a-0000-4000-8000-123456789abc", _pc.Plan);
    }

    [Theory]
    [InlineData("RobloxStudioBeta.exe", "Roblox Studio", WorkModeKind.Creative)]
    [InlineData("UnrealEditor.exe", "Unreal Engine", WorkModeKind.Creative)]
    [InlineData("Unity.exe", "Unity", WorkModeKind.Creative)]
    [InlineData("Rhino.exe", "Rhino", WorkModeKind.Creative)]
    [InlineData("RobloxPlayerBeta.exe", "Roblox", WorkModeKind.Gaming)]
    [InlineData("cs2.exe", "Counter-Strike 2", WorkModeKind.Gaming)]
    public void Each_app_starts_only_its_own_work_mode(string exe, string name, WorkModeKind kind)
    {
        var both = new WorkModeSettings();
        Assert.Equal((name, kind), WorkModeController.FindTrigger(both, [new RunningProcess(1, exe)]) is { } t ? (t.Name, t.Kind) : default);
        // With that mode off, the app starts nothing, not even the other mode.
        var off = kind == WorkModeKind.Creative ? both with { Creative = false } : both with { Games = false };
        Assert.Null(WorkModeController.FindTrigger(off, [new RunningProcess(1, exe)]));
    }

    [Theory]
    [InlineData("Discord.exe")]
    [InlineData("obs64.exe")]
    [InlineData("chrome.exe")]
    [InlineData("msedge.exe")]
    [InlineData("steam.exe")]
    public void Discord_obs_browsers_and_launchers_start_neither_mode(string exe) =>
        Assert.Null(WorkModeController.FindTrigger(new WorkModeSettings(), [new RunningProcess(1, exe)], fullScreenPid: 1));

    [Fact]
    public void Both_modes_are_on_from_the_start()
    {
        var s = new WorkModeSettings();
        Assert.True(s.Creative);
        Assert.True(s.Games);
    }

    [Fact]
    public void Moving_from_a_creative_app_to_a_game_ends_one_mode_and_starts_the_other()
    {
        var c = Controller();
        var rhino = _pc.Run(10, "Rhino.exe");
        var roblox = _pc.Run(40, "RobloxPlayerBeta.exe");
        c.Tick([rhino], T0);
        Assert.Equal(WorkModeKind.Creative, c.Session?.Kind);
        c.Tick([roblox], T0.AddMinutes(5));
        Assert.Equal(WorkModeKind.Gaming, c.Session?.Kind);
        Assert.Equal("Roblox", c.Session?.Trigger);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[10].Priority);
        var h = Assert.Single(c.History);
        Assert.Equal(("Rhino", WorkModeKind.Creative), (h.Trigger, h.Kind));
    }

    [Theory]
    [InlineData(@"C:\Users\isaac\.lunarclient\jre\zulu17\bin\javaw.exe", true)]
    [InlineData(@"C:\Users\isaac\AppData\Roaming\PrismLauncher\java\bin\javaw.exe", true)]
    [InlineData(@"C:\Users\isaac\curseforge\minecraft\Install\runtime\java-runtime-gamma\bin\javaw.exe", true)]
    [InlineData(@"C:\Program Files\Java\jdk-21\bin\javaw.exe", false)]
    public void Minecraft_is_recognised_from_other_launchers(string path, bool minecraft)
    {
        var p = new RunningProcess(1, "javaw.exe", path);
        Assert.Equal(minecraft, GameDetector.IsGame(p));
        if (minecraft) Assert.Equal("Minecraft", GameDetector.NameOf(p));
    }

    [Fact]
    public void With_rhino_and_roblox_open_the_person_picks_which_goes_first_and_it_is_remembered()
    {
        var c = Controller();
        var rhino = _pc.Run(10, "Rhino.exe");
        var roblox = _pc.Run(40, "RobloxPlayerBeta.exe");
        c.Tick([rhino, roblox], T0);
        // Until they choose, the creative app goes first and the question waits.
        Assert.Equal("Rhino", c.Session?.Trigger);
        Assert.Equal(new[] { "Rhino", "Roblox" }, c.Question?.Apps);
        Assert.Equal("Rhino and Roblox are both open", c.Question?.Title);

        c.Choose(["Rhino", "Roblox"], ["Roblox"]);
        Assert.Null(c.Question);
        Assert.Equal(("Roblox", WorkModeKind.Gaming), (c.Session?.Trigger, c.Session!.Kind));
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[40].Priority);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[10].Priority);

        // Remembered: the next time both are open, Roblox goes first without asking.
        c.Tick([], T0.AddMinutes(30));
        c.Tick([rhino, roblox], T0.AddMinutes(40));
        Assert.Null(c.Question);
        Assert.Equal("Roblox", c.Session?.Trigger);
    }

    [Fact]
    public void Priority_can_be_shared_between_two_or_more_apps_and_changed_later()
    {
        var c = Controller();
        var rhino = _pc.Run(10, "Rhino.exe");
        var blender = _pc.Run(20, "blender.exe");
        var roblox = _pc.Run(40, "RobloxPlayerBeta.exe");
        c.Tick([rhino, blender, roblox], T0);
        Assert.Equal("Rhino, Blender and Roblox are open", c.Question?.Title);

        c.Choose(["Rhino", "Blender", "Roblox"], ["Rhino", "Roblox"]);
        var s = c.Session!;
        Assert.Equal("Rhino + Roblox", s.Trigger);
        Assert.Equal(new[] { "Rhino", "Roblox" }, s.Sharing);
        Assert.Equal(new[] { WorkModeKind.Creative, WorkModeKind.Gaming }, s.Kinds);
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[10].Priority);
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[40].Priority);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[20].Priority);

        // Asking again brings the question back; choosing Rhino alone puts Roblox back to normal.
        c.AskAgain();
        Assert.NotNull(c.Question);
        c.Choose(["Rhino", "Blender", "Roblox"], ["Rhino"]);
        Assert.Equal("Rhino", c.Session?.Trigger);
        Assert.Equal(ProcessPriority.Normal, _pc.Processes[40].Priority);
        Assert.Equal(ProcessPriority.AboveNormal, _pc.Processes[10].Priority);
    }

    [Fact]
    public void One_app_alone_asks_nothing()
    {
        var c = Controller();
        c.Tick([_pc.Run(10, "Rhino.exe")], T0);
        Assert.Null(c.Question);
        Assert.Empty(c.Contenders);
    }
}
