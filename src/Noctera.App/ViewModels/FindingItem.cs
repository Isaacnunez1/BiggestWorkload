using System.Windows;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.App.Views;
using Noctera.Core.Doctor;
using Noctera.Core.Restore;

namespace Noctera.App.ViewModels;

/// <summary>One PC Doctor finding on screen, with its fix button.</summary>
public sealed class FindingItem : ObservableObject
{
    private readonly AppServices _services;
    private readonly Action _changed;
    private readonly Action<string> _navigate;
    private RestorePoint? _restorePoint;
    private bool _isBusy;
    private string? _error;

    public FindingItem(Finding finding, string numeral, AppServices services, Action changed, Action<string> navigate)
    {
        _navigate = navigate;
        Finding = finding;
        Numeral = numeral;
        _services = services;
        _changed = changed;
        ActCommand = new AsyncCommand(ActAsync, () => !IsBusy && !IsDone);
        UndoCommand = new AsyncCommand(UndoAsync, () => !IsBusy && IsDone);
    }

    public Finding Finding { get; }
    public string Numeral { get; }
    public string Title => Finding.Title;
    public string Explanation => Finding.Explanation;
    public string ImpactText => Finding.Impact switch
    {
        Impact.Major => "MAJOR",
        Impact.Moderate => "MODERATE",
        _ => "MINOR",
    };
    public bool IsMajor => Finding.Impact == Impact.Major;
    public string ActionLabel => Finding.Fix.Label.ToUpperInvariant();
    /// <summary>Automatic fixes get the filled gold button; guides and links get the outlined one.</summary>
    public bool CanRefineNow => !IsDone && _services.Fixes.CanApply(Finding);

    public ICommand ActCommand { get; }
    public ICommand UndoCommand { get; }

    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public bool IsDone => _restorePoint is not null && _restorePoint.UndoneAt is null;
    public string DoneText => _restorePoint is null ? "" : $"Refined · {_restorePoint.Change}";
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    private async Task ActAsync()
    {
        Error = null;
        switch (Finding.Fix.Kind)
        {
            case FixKind.Automatic:
                await RefineAsync();
                break;
            case FixKind.Guide when Guides.For(Finding.Fix.Action) is { } guide:
                {
                    var window = new GuideWindow(guide) { Owner = Application.Current.MainWindow };
                    Platform.ScreenTranslator.Watch(window);
                    window.ShowDialog();
                }
                break;
            // An old NVIDIA driver: installed from here with one click (on the Drivers page, where its progress shows), never a web page.
            case FixKind.Open when Finding.Fix.Action == "gpu-driver-download" && Finding.Facts.GetValueOrDefault("gpu.vendor") as string == "Nvidia":
                _navigate(Finding.RuleId == "gpu-studio-driver" ? "update-nvidia-studio" : "update-nvidia");
                break;
            case FixKind.Open when Launcher.CanOpen(Finding):
                if (_services.IsDemo) Error = "Demo mode: this would open the right page or setting.";
                else Launcher.Open(Finding);
                break;
            case FixKind.Review:
                _navigate(Finding.Fix.Action);
                break;
            default:
                Error = "This fix is not available yet.";
                break;
        }
    }

    public async Task RefineAsync()
    {
        if (!_services.Fixes.CanApply(Finding) || IsDone) return;
        IsBusy = true;
        Error = null;
        try
        {
            _restorePoint = await _services.Fixes.ApplyAsync(Finding);
        }
        catch (Exception e)
        {
            Error = "Not changed: " + e.Message;
        }
        finally
        {
            IsBusy = false;
            RaiseState();
        }
    }

    private async Task UndoAsync()
    {
        if (_restorePoint is null) return;
        IsBusy = true;
        try
        {
            await _services.Fixes.UndoAsync(_restorePoint);
            _restorePoint = null;
        }
        catch (Exception e)
        {
            Error = "Could not undo: " + e.Message;
        }
        finally
        {
            IsBusy = false;
            RaiseState();
        }
    }

    private void RaiseState()
    {
        Raise(nameof(IsDone));
        Raise(nameof(DoneText));
        Raise(nameof(CanRefineNow));
        _changed();
    }
}
