using System.Collections.ObjectModel;
using System.Windows;
using Noctera.Core.Hardware;
using Noctera.Core.WorkModes;

namespace Noctera.App.ViewModels;

/// <summary>The Work modes page: one switch, which apps start it, what it does, and what it is doing now.</summary>
public sealed class WorkModesViewModel : ObservableObject
{
    private readonly WorkModeController _controller;
    private readonly Func<HardwareProfile?> _profile;
    private readonly bool _demo;

    public WorkModesViewModel(AppServices services, Func<HardwareProfile?> profile)
    {
        _controller = services.WorkModes;
        _profile = profile;
        _demo = services.IsDemo;
        _controller.Changed += () => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        Refresh();
    }

    private WorkModeSettings S => _controller.Settings;

    public bool Enabled
    {
        get => S.Enabled;
        set
        {
            _controller.UpdateSettings(S with { Enabled = value });
            if (!value) _ = Task.Run(_controller.Stop); // puts everything back straight away
        }
    }

    public bool Games { get => S.Games; set => _controller.UpdateSettings(S with { Games = value }); }
    public bool RaisePriority { get => S.RaisePriority; set => _controller.UpdateSettings(S with { RaisePriority = value }); }
    public bool PowerPlan { get => S.PowerPlan; set => _controller.UpdateSettings(S with { PowerPlan = value }); }
    public bool QuietBackground { get => S.QuietBackground; set => _controller.UpdateSettings(S with { QuietBackground = value }); }

    public ObservableCollection<WorkModeAppItem> Apps { get; } = [];
    public ObservableCollection<string> Details { get; } = [];
    public ObservableCollection<WorkModeHistoryItem> History { get; } = [];

    public bool IsActive => _controller.Session is not null;
    public bool HasApps => Apps.Count > 0;
    public bool HasHistory => History.Count > 0;
    public string SwitchText => Enabled ? "ON" : "OFF";
    public string BackgroundList => string.Join(", ", BackgroundApps.Known.Values.Distinct());

    public string Status
    {
        get
        {
            if (_controller.Session is { } s) return $"Active for {s.Trigger} since {s.Since.LocalDateTime:HH:mm}.";
            if (!Enabled) return "Off. Nothing changes when your apps open.";
            var names = Apps.Where(a => a.IsOn).Select(a => a.Name).Take(3).ToList();
            var what = names.Count == 0 ? (Games ? "a game" : "an app you choose below")
                : string.Join(", ", names) + (Games ? " or a game" : "");
            return $"On. Waiting for {what}.";
        }
    }

    /// <summary>Refreshes the list of apps when the page opens, in case a scan found new ones.</summary>
    public void Open() => Refresh();

    private void Refresh()
    {
        var found = (_profile()?.Apps ?? []).Where(a => a.Category != AppCategory.Gaming).Select(a => a.Name).ToList();
        if (!found.SequenceEqual(Apps.Select(a => a.Name)))
        {
            Apps.Clear();
            foreach (var name in found) Apps.Add(new WorkModeAppItem(name, !S.ExcludedApps.Contains(name), SetApp));
        }

        Details.Clear();
        if (_controller.Session is { } s)
        {
            if (s.Raised.Count > 0) Details.Add($"{s.Trigger} runs ahead of your other programs (above-normal priority).");
            Details.Add(s.SetPlanName is { } plan
                ? $"Power plan set to {plan}, from {s.PreviousPlanName}."
                : S.PowerPlan ? "Power plan left as it was: already the fastest, on battery, or this PC has no faster plan." : "Power plan left as it was.");
            var quiet = s.Lowered.Select(l => BackgroundApps.Known.GetValueOrDefault(l.ExeName, l.ExeName)).Distinct().ToList();
            if (quiet.Count > 0) Details.Add($"Stepped aside: {string.Join(", ", quiet)}. Still running, just after your app.");
        }

        History.Clear();
        foreach (var h in new WorkModeHistoryReader(_controller).Read()) History.Add(h);

        foreach (var n in new[] { nameof(Enabled), nameof(Games), nameof(RaisePriority), nameof(PowerPlan), nameof(QuietBackground),
                     nameof(IsActive), nameof(HasApps), nameof(HasHistory), nameof(SwitchText), nameof(Status) })
            Raise(n);
    }

    private void SetApp(string name, bool on)
    {
        var excluded = new HashSet<string>(S.ExcludedApps);
        if (on) excluded.Remove(name); else excluded.Add(name);
        _controller.UpdateSettings(S with { ExcludedApps = excluded });
    }
}

public sealed class WorkModeAppItem(string name, bool isOn, Action<string, bool> changed) : ObservableObject
{
    private bool _isOn = isOn;
    public string Name { get; } = name;
    public bool IsOn { get => _isOn; set { if (Set(ref _isOn, value)) changed(Name, value); } }
}

public sealed record WorkModeHistoryItem(string Trigger, string When, string Length);

internal sealed class WorkModeHistoryReader(WorkModeController controller)
{
    public IEnumerable<WorkModeHistoryItem> Read() => controller.History.Take(8).Select(h =>
    {
        var span = h.Ended - h.Started;
        var length = span.TotalMinutes < 1 ? "under a minute"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min"
            : $"{(int)span.TotalHours} h {span.Minutes} min";
        return new WorkModeHistoryItem(h.Trigger, h.Started.LocalDateTime.ToString("d MMM · HH:mm"), length);
    });
}
