using System.Windows.Input;
using Noctera.Core.Ask;

namespace Noctera.App.ViewModels;

/// <summary>One line of the conversation: your question, Noctera's answer, or a note (out of questions, offline).</summary>
public sealed record AskLine(string Text, bool IsQuestion, bool IsNote = false)
{
    public bool IsAnswer => !IsQuestion && !IsNote;
    public string Who => IsQuestion ? "YOU" : "NOCTERA";
}

/// <summary>A question to start with. Its own type, so the list item isn't named like the button inside it.</summary>
public sealed record AskStarter(string Text);

/// <summary>
/// Ask Noctera: questions about this PC in your own words, answered by an AI that sees a short summary of it (parts,
/// checkup grade, crashes, security). Afina only for now; the server takes a tool name so other Noctera tools can ask too.
/// </summary>
public sealed class AskViewModel : ObservableObject
{
    public const int FreePerDay = 10;
    private const int MaxQuestion = 1000;
    private readonly IAskNoctera _ask;
    private readonly SettingsViewModel _settings;
    private readonly OverviewViewModel _overview;
    private readonly CheckupViewModel _checkup;
    private readonly CrashesViewModel _crashes;
    private readonly GuardianViewModel _guardian;
    private readonly Func<bool> _isGaming;
    private readonly List<AskTurn> _history = [];
    private IReadOnlyList<AskLine> _lines = [];
    private string _question = "";
    private bool _busy;
    private int? _left;

    public AskViewModel(IAskNoctera ask, SettingsViewModel settings, OverviewViewModel overview,
        CheckupViewModel checkup, CrashesViewModel crashes, GuardianViewModel guardian, Func<bool> isGaming)
    {
        _ask = ask;
        _settings = settings;
        _overview = overview;
        _checkup = checkup;
        _crashes = crashes;
        _guardian = guardian;
        _isGaming = isGaming;
        AskCommand = new AsyncCommand(() => AskAsync(Question), () => CanAsk);
        StarterCommand = new RelayCommand(p => { if (p is AskStarter s) _ = AskAsync(Noctera.Core.Localization.Translator.T(s.Text)); });
        NewCommand = new RelayCommand(_ => { _history.Clear(); Lines = []; Raise(nameof(HasLines)); Raise(nameof(Starters)); }, _ => !Busy && Lines.Count > 0);
    }

    public ICommand AskCommand { get; }
    public ICommand StarterCommand { get; }
    public ICommand NewCommand { get; }

    public string Question
    {
        get => _question;
        set { Set(ref _question, value.Length > MaxQuestion ? value[..MaxQuestion] : value); Raise(nameof(IsEmpty)); CommandManager.InvalidateRequerySuggested(); }
    }
    public bool IsEmpty => Question.Length == 0;
    public bool Busy { get => _busy; private set { Set(ref _busy, value); CommandManager.InvalidateRequerySuggested(); } }
    public bool CanAsk => !Busy && Question.Trim().Length > 0 && _left != 0;
    public IReadOnlyList<AskLine> Lines { get => _lines; private set { Set(ref _lines, value); Raise(nameof(HasLines)); } }
    public bool HasLines => Lines.Count > 0;

    /// <summary>Questions to start with, until the first one is asked.</summary>
    public IReadOnlyList<AskStarter> Starters => HasLines ? [] : (_isGaming()
        ? ["Why is my PC slow?", "Why do my games stutter?", "What do my crashes mean?", "Is my PC safe?"]
        : new[] { "Why is my PC slow?", "Why do my renders take so long?", "What do my crashes mean?", "Is my PC safe?" }).Select(t => new AskStarter(t)).ToList();

    public string Status => !_ask.IsReady ? AskAnswer.NotReadyText : _left switch
    {
        null => $"{FreePerDay} free questions a day.",
        0 => "No questions left today. More tomorrow.",
        1 => "1 question left today.",
        { } n => $"{n} questions left today.",
    };

    public void Open() => Raise(nameof(Starters));

    public async Task AskAsync(string question)
    {
        question = question.Trim();
        if (Busy || question.Length == 0 || _left == 0) return;
        if (question.Length > MaxQuestion) question = question[..MaxQuestion];
        Busy = true;
        Question = "";
        var shown = Lines.Append(new AskLine(question, true)).ToList();
        Lines = shown;
        Raise(nameof(Starters));
        try
        {
            var install = _settings.Current.AskInstall;
            if (install is null)
            {
                install = Guid.NewGuid().ToString("N");
                _settings.Save(_settings.Current with { AskInstall = install });
            }
            var context = AskContext.Build(await GatherAsync(), DateTimeOffset.Now);
            var reply = await _ask.AskAsync(new AskQuestion(install, Noctera.Core.Localization.Translator.IsSpanish ? "es" : "en", question, context, _history.ToList()));
            if (reply.Left is { } left) _left = left;
            if (reply.Ok)
            {
                _history.Add(new AskTurn(question, reply.Text));
                if (_history.Count > 6) _history.RemoveAt(0);
            }
            Lines = shown.Append(new AskLine(reply.Text, false, !reply.Ok)).ToList();
        }
        finally
        {
            Busy = false;
            Raise(nameof(Status));
            Raise(nameof(CanAsk));
        }
    }

    /// <summary>What Afina knows right now. The PC scan and the crash records are read if they haven't been yet.</summary>
    private async Task<AskFacts> GatherAsync()
    {
        if (_overview.Profile is null) await _overview.ScanAsync();
        if (!_crashes.Loaded) await _crashes.LoadAsync();
        var checkup = _checkup.Result;
        return new AskFacts
        {
            Pc = _overview.Profile,
            Side = _isGaming() ? "Gaming" : "Creative",
            Grade = checkup?.Grade ?? _settings.Current.LastGrade,
            Score = checkup?.Score,
            GradeReasons = checkup?.Reasons.Select(r => r.Text).ToList() ?? [],
            Fixes = _overview.Findings.Where(f => !f.IsDone).Select(f => f.Title).ToList(),
            Crashes = _crashes.Items.Select(c => (c.Title, c.Event.When)).ToList(),
            CrashPatterns = _crashes.Patterns.Select(p => p.Title + ": " + p.Text).ToList(),
            Guardian = _guardian.Loaded ? _guardian.Lines.Where(l => !l.IsGood).Select(l => l.Title + ": " + l.Text).ToList() : [],
        };
    }
}
