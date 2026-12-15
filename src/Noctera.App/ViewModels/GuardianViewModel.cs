using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Guardian;

namespace Noctera.App.ViewModels;

/// <summary>One line on the Guardian page.</summary>
public sealed class GuardLine(GuardItem item, Action<GuardItem> act)
{
    public GuardItem Item { get; } = item;
    public string Title => Item.Title;
    public string Text => Item.Text;
    public string? Action => Item.Action;
    public bool HasAction => Item.Action is not null;
    public string ActionName => Item.Title + ": " + (Item.Action ?? "");
    public bool IsGood => Item.Level == GuardLevel.Good;
    public bool IsWatch => Item.Level == GuardLevel.Watch;
    public bool IsAct => Item.Level == GuardLevel.Act;
    public ICommand ActCommand { get; } = new RelayCommand(_ => act(item));
}

/// <summary>
/// Guardian: is this PC protected, did its antivirus find anything, did a program add itself to start-up, and did a
/// setting Afina made get changed back. It reads and reports; acting is always one click away and always yours.
/// </summary>
public sealed class GuardianViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly ISecurityStatus _security;
    private readonly OverviewViewModel _overview;
    private readonly SettingsViewModel _settings;
    private readonly Action<string> _navigate;
    private bool _busy, _loaded;
    private IReadOnlyList<GuardLine> _lines = [];
    private GuardLevel _level;
    private IReadOnlyList<string> _startupIds = [];

    public GuardianViewModel(AppServices services, ISecurityStatus security, OverviewViewModel overview, SettingsViewModel settings, Action<string> navigate)
    {
        _services = services;
        _security = security;
        _overview = overview;
        _settings = settings;
        _navigate = navigate;
        CheckCommand = new AsyncCommand(CheckAsync, () => !Busy);
    }

    public ICommand CheckCommand { get; }
    public bool Busy { get => _busy; private set { Set(ref _busy, value); CommandManager.InvalidateRequerySuggested(); Raise(nameof(Headline)); } }
    public IReadOnlyList<GuardLine> Lines { get => _lines; private set => Set(ref _lines, value); }
    public string Headline => !_loaded ? "Checking this PC's protection…" : _level switch
    {
        GuardLevel.Good => "All clear.",
        GuardLevel.Watch => "Worth a look.",
        _ => "Needs your attention.",
    };
    public string Subline => !_loaded ? "" : _level switch
    {
        GuardLevel.Good => "Protected, up to date, and nothing has changed behind your back.",
        GuardLevel.Watch => "Nothing urgent. A few things changed or got old.",
        _ => "Something here leaves the PC unprotected or a threat isn't dealt with yet.",
    };
    public bool Loaded => _loaded;
    public bool IsGood => _loaded && _level == GuardLevel.Good;
    public bool IsAct => _loaded && _level == GuardLevel.Act;

    public void Open()
    {
        if (!_loaded && !Busy) _ = CheckAsync();
    }

    public async Task CheckAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var reading = await _security.ReadAsync();

            var entries = await Task.Run(() =>
            {
                try { return _services.StartupApps.List(); }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
            });
            _startupIds = entries.Select(e => e.Id).ToList();
            var known = _settings.Current.GuardianKnownStartup;
            // The demo shows how a sneak-in looks: the sample PC "had" every start-up app but its last one.
            if (known is null && _services.IsDemo) known = _startupIds.Take(Math.Max(0, _startupIds.Count - 1)).ToArray();
            else if (known is null) Remember(); // the first look: today's list is the starting point
            var fresh = Guardian.NewSince(entries, known);

            if (_overview.Profile is null) await _overview.ScanAsync();
            var points = await _services.Store.ListAsync();
            var reverted = Guardian.Reverted(points, _overview.Findings.Select(f => f.Finding));

            var items = Guardian.Check(new GuardianInputs
            {
                Antivirus = reading.Antivirus, Defender = reading.Defender, Threats = reading.Threats,
                NewStartup = fresh, Reverted = reverted,
            }, DateTimeOffset.Now);
            _level = Guardian.Overall(items);
            _loaded = true;
            Lines = items.Select(i => new GuardLine(i, Act)).ToList();
        }
        finally
        {
            Busy = false;
            foreach (var n in new[] { nameof(Headline), nameof(Subline), nameof(IsGood), nameof(IsAct) }) Raise(n);
        }
    }

    private void Remember() => _settings.Save(_settings.Current with { GuardianKnownStartup = _startupIds.ToArray() });

    private void Act(GuardItem item)
    {
        switch (item.Key)
        {
            case "security":
                Open("windowsdefender://threat");
                break;
            case "history":
                Open("windowsdefender://history");
                break;
            case "startup":
                // Seen now: the next look only shows what's new after this.
                Remember();
                _navigate("startup");
                break;
            case "fixes":
                _navigate("doctor");
                break;
        }
    }

    private void Open(string uri)
    {
        if (_services.IsDemo) return;
        try { Launcher.Open(uri); }
        catch (System.ComponentModel.Win32Exception) { Launcher.Open("ms-settings:windowsdefender"); }
    }
}
