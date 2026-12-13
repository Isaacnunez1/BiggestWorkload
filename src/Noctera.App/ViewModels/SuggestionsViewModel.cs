using System.Windows.Input;
using Noctera.Core.Suggestions;

namespace Noctera.App.ViewModels;

/// <summary>The Suggestions page: write an idea or a problem and send it to the maker of Noctera.</summary>
public sealed class SuggestionsViewModel : ObservableObject
{
    public const int MaxLength = 4000;
    private readonly SuggestionOutbox _outbox;
    private readonly ISuggestionSender _sender;
    private SuggestionKind _kind = SuggestionKind.Idea;
    private string _text = "";
    private string _contact = "";
    private bool _sending;
    private bool _done;
    private string _doneText = "";

    public SuggestionsViewModel(SuggestionOutbox outbox, ISuggestionSender sender)
    {
        _outbox = outbox;
        _sender = sender;
        SendCommand = new AsyncCommand(SendAsync, () => CanSend);
        PickCommand = new RelayCommand(p => Kind = Enum.TryParse<SuggestionKind>(p as string, out var k) ? k : SuggestionKind.Idea);
        AnotherCommand = new RelayCommand(() => Done = false);
    }

    public SuggestionKind Kind
    {
        get => _kind;
        set { Set(ref _kind, value); Raise(nameof(IsIdea)); Raise(nameof(IsProblem)); Raise(nameof(IsOther)); Raise(nameof(Prompt)); }
    }
    public bool IsIdea => Kind == SuggestionKind.Idea;
    public bool IsProblem => Kind == SuggestionKind.Problem;
    public bool IsOther => Kind == SuggestionKind.Other;

    public string Prompt => Kind switch
    {
        SuggestionKind.Idea => "What would make Noctera better for you?",
        SuggestionKind.Problem => "What happened, and what did you expect instead?",
        _ => "What's on your mind?",
    };

    public string Text
    {
        get => _text;
        set
        {
            Set(ref _text, value.Length > MaxLength ? value[..MaxLength] : value);
            Raise(nameof(IsEmpty));
            Raise(nameof(CanSend));
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool IsEmpty => Text.Length == 0;
    public string Contact { get => _contact; set => Set(ref _contact, value); }
    public bool CanSend => !_sending && Text.Trim().Length >= 3;
    public bool Sending { get => _sending; private set { Set(ref _sending, value); Raise(nameof(CanSend)); Raise(nameof(SendLabel)); } }
    public string SendLabel => Sending ? "SENDING…" : "SEND";
    public bool Done { get => _done; private set { Set(ref _done, value); Raise(nameof(Writing)); } }
    public bool Writing => !Done;
    public string DoneText { get => _doneText; private set => Set(ref _doneText, value); }

    public ICommand SendCommand { get; }
    public ICommand PickCommand { get; }
    public ICommand AnotherCommand { get; }

    private async Task SendAsync()
    {
        var suggestion = new Suggestion(Kind, Text.Trim(), string.IsNullOrWhiteSpace(Contact) ? null : Contact.Trim(),
            AppInfo.Version.ToString(3), DateTimeOffset.Now);
        Sending = true;
        try
        {
            _outbox.Add(suggestion);
            await _outbox.FlushAsync(_sender);
            DoneText = _outbox.Pending().Contains(suggestion)
                ? "Saved. It will be sent on its own the next time Noctera can."
                : "Sent. Every suggestion is read.";
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            DoneText = "Couldn't save it right now. Please try again in a moment.";
            Sending = false;
            Done = true;
            return;
        }
        Text = "";
        Contact = "";
        Sending = false;
        Done = true;
    }

    /// <summary>Sends anything written earlier that could not go out then.</summary>
    public Task FlushAsync() => _outbox.FlushAsync(_sender);
}
