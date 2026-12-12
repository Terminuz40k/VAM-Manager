using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VarManager.App.Mvvm;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>A button in the Texture Studio's bars (U3-1).</summary>
/// <param name="Label">A verb: "Swap the body", "Open folder".</param>
/// <param name="Command">What it does; the button is off while it can't run.</param>
/// <param name="ToolTip">More about it, or null.</param>
/// <param name="Glyph">An icon of the theme's icon font before the label, or null.</param>
/// <param name="Id">Its automation id, for the buttons the tests and screen reader scripts look for ("RunJob", "SendToSkinBuilder"), or null.</param>
public sealed record StudioAction(string Label, ICommand Command, string? ToolTip = null, string? Glyph = null, string? Id = null);

/// <summary>Where the tab's run stands, as the bottom bar shows it.</summary>
public enum StudioRunState
{
    /// <summary>Everything needed is there; the button runs the job.</summary>
    Ready,

    /// <summary>Something is missing: the bar says what, and the button is off.</summary>
    Blocked,

    /// <summary>The job can't start right now, and the user has nothing to fix: another job runs, or the files are being read.</summary>
    Waiting,
    Running,
    Cancelling,

    /// <summary>Finished; the main button is the next step.</summary>
    Done,
    Failed,
    Cancelled,
}

/// <summary>
/// The pinned bottom bar (U3-1): a status line with a second line under it, progress and Cancel while the job
/// runs, and one main button that says what it does. After a run the main button is the next step
/// (Send to Skin Builder) and the run itself moves to the plain buttons ("Swap again"). What stops the job
/// is said here, in plain words.
/// </summary>
public sealed class StudioActionBarViewModel : ObservableObject
{
    /// <summary>The second line whenever nothing more important needs it.</summary>
    public const string SafeText = "Your original files are never changed, and nothing goes into VaM yet.";

    /// <summary>This many problems are listed; the rest are counted, and all of them are in the tooltip.</summary>
    public const int ProblemsShown = 2;

    private StudioRunState _state;
    private string _status = "Ready";
    private string _detail = SafeText;
    private double? _fraction;
    private IReadOnlyList<string> _problems = [];
    private string? _technical;
    private readonly ICommand _cancel;
    private StudioAction _run;
    private StudioAction? _runAgain;
    private StudioAction? _next;
    private IReadOnlyList<StudioAction> _extra = [];
    private IReadOnlyList<StudioAction> _afterRun = [];

    /// <param name="run">The job: "Swap the body".</param>
    /// <param name="cancel">Stops it.</param>
    public StudioActionBarViewModel(StudioAction run, ICommand cancel)
    {
        _run = run;
        _cancel = cancel;
    }

    /// <summary>False leaves the main button out: a page with nothing to run yet (the Skin Builder) only says where it stands.</summary>
    public bool HasPrimary { get; init; } = true;

    /// <summary>What happens to the files of a run that is stopped. It is said on Cancel, while stopping and after it; change it for a job that keeps some.</summary>
    public string StoppedText { get; init; } = "Nothing the run made is kept.";

    public StudioRunState State => _state;

    public bool IsRunning => _state is StudioRunState.Running or StudioRunState.Cancelling;

    public bool IsDone => _state == StudioRunState.Done;

    public bool IsBlocked => _state == StudioRunState.Blocked;

    public bool IsWaiting => _state == StudioRunState.Waiting;

    public bool IsFailed => _state == StudioRunState.Failed;

    /// <summary>The second line says something the user must know; otherwise a very low window leaves it to the tooltip.</summary>
    public bool NeedsDetail => IsBlocked || IsFailed || IsWaiting || _state == StudioRunState.Cancelled;

    public string StatusText
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
                OnPropertyChanged(nameof(FullText));
        }
    }

    public string DetailText
    {
        get => _detail;
        private set
        {
            if (SetProperty(ref _detail, value))
                OnPropertyChanged(nameof(FullText));
        }
    }

    /// <summary>All of both lines, with every problem: the bar's tooltip, since a small window cuts long text off.</summary>
    public string FullText => _status + "\n" + (_problems.Count > 0 ? string.Join("\n", _problems) : _detail) + (_technical is null ? "" : "\n" + _technical);

    /// <summary>0 to 100; 0 while the job doesn't say how far it is.</summary>
    public double Percent => (_fraction ?? 0) * 100;

    public bool IsIndeterminate => _fraction is null;

    /// <summary>The job: change it when what Run does changes ("Find spots", then "Clean the torso").</summary>
    public StudioAction Run
    {
        get => _run;
        set
        {
            _run = value;
            ActionsChanged();
        }
    }

    /// <summary>The job after a finished run, as a plain button: "Swap again". Null uses <see cref="Run"/>.</summary>
    public StudioAction? RunAgain
    {
        get => _runAgain;
        set
        {
            _runAgain = value;
            ActionsChanged();
        }
    }

    /// <summary>
    /// The step after a finished run: "Send to Skin Builder". Null keeps the job as the main button: set it to null when
    /// the run made nothing to send.
    /// </summary>
    public StudioAction? Next
    {
        get => _next;
        set
        {
            _next = value;
            ActionsChanged();
        }
    }

    /// <summary>Plain buttons that are there before and after a run, such as "Find again".</summary>
    public IReadOnlyList<StudioAction> Extra
    {
        get => _extra;
        set
        {
            _extra = value;
            ActionsChanged();
        }
    }

    /// <summary>Plain buttons after a finished run, such as "Open folder".</summary>
    public IReadOnlyList<StudioAction> AfterRun
    {
        get => _afterRun;
        set
        {
            _afterRun = value;
            ActionsChanged();
        }
    }

    /// <summary>The one solid orange button.</summary>
    public StudioAction Primary => IsDone && _next is not null ? _next : _run;

    /// <summary>Off while something is missing, whatever its command says.</summary>
    public bool CanPressPrimary => !IsBlocked && !IsWaiting;

    /// <summary>The main button's tooltip; while it is off, what is missing.</summary>
    public string? PrimaryToolTip => IsBlocked ? string.Join("\n", _problems) : IsWaiting ? _detail : Primary.ToolTip;

    /// <summary>The plain buttons, before the main one; none while the job runs.</summary>
    public IReadOnlyList<StudioAction> Secondary =>
        IsRunning ? []
        : IsDone && _next is not null ? [.. _afterRun, .. _extra, _runAgain ?? _run]
        : IsDone ? [.. _afterRun, .. _extra]
        : _extra;

    public StudioAction CancelAction => new("Cancel", _cancel, "Stops the run. " + StoppedText, Id: "CancelJob");

    /// <summary>Everything is there: "Ready", or what the run will do ("4 spots and areas will be cleaned").</summary>
    public void ShowReady(string status = "Ready", string? detail = null) => Show(StudioRunState.Ready, status, detail ?? SafeText);

    /// <summary>The job can't run: the problems in plain words, most important first.</summary>
    /// <param name="status">"Not ready yet", or what can't be done.</param>
    public void ShowBlocked(IReadOnlyList<string> problems, string status = "Not ready yet")
    {
        if (problems.Count == 0)
            problems = ["Something this needs is still missing."];
        var lines = problems.Take(ProblemsShown).ToList();
        if (problems.Count > ProblemsShown)
            lines[^1] += $" (and {problems.Count - ProblemsShown} more)";
        Show(StudioRunState.Blocked, status, string.Join("\n", lines), problems);
    }

    /// <summary>The job can't start right now: "Another job is running", "Reading the files…". The button is off, with no warning.</summary>
    public void ShowWaiting(string why, string status = "One moment…") => Show(StudioRunState.Waiting, status, why);

    /// <summary>The job runs; call again as it goes on. Progress that comes in after <see cref="ShowCancelling"/> is left out.</summary>
    /// <param name="fraction">0 to 1; null when the job doesn't say.</param>
    public void ShowRunning(string status, double? fraction = null, string? detail = null)
    {
        if (_state == StudioRunState.Cancelling)
            return;
        _fraction = fraction is { } f && !double.IsNaN(f) ? Math.Clamp(f, 0, 1) : null;
        Show(StudioRunState.Running, status, detail ?? SafeText);
    }

    public void ShowCancelling() => Show(StudioRunState.Cancelling, "Stopping…", "The run stops at its next step. " + StoppedText);

    public void ShowDone(string status, string detail = "Nothing is in VaM yet. The Skin Builder turns the parts into a skin preset.") =>
        Show(StudioRunState.Done, status, detail);

    /// <param name="why">What went wrong, in plain words.</param>
    /// <param name="technical">The full text of the error, kept for the tooltip; null when <paramref name="why"/> says it all.</param>
    public void ShowFailed(string why, string status = "That didn't work", string? technical = null)
    {
        _technical = technical;
        Show(StudioRunState.Failed, status, why);
        OnPropertyChanged(nameof(FullText));
    }

    /// <param name="detail">What is left of the run; <see cref="StoppedText"/> when null.</param>
    public void ShowCancelled(string? detail = null) => Show(StudioRunState.Cancelled, "Stopped", detail ?? StoppedText + " " + SafeText);

    private void Show(StudioRunState state, string status, string detail, IReadOnlyList<string>? problems = null)
    {
        var moved = _state != state || problems is not null || _problems.Count > 0;
        if (state != StudioRunState.Failed)
            _technical = null;
        _state = state;
        _problems = problems ?? [];
        StatusText = status;
        DetailText = detail;
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(IsIndeterminate));
        // Progress comes many times a second; the buttons are only built again when the state moves.
        if (!moved)
            return;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsBlocked));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(NeedsDetail));
        OnPropertyChanged(nameof(IsWaiting));
        OnPropertyChanged(nameof(FullText));
        ActionsChanged();
    }

    private void ActionsChanged()
    {
        OnPropertyChanged(nameof(Primary));
        OnPropertyChanged(nameof(PrimaryToolTip));
        OnPropertyChanged(nameof(CanPressPrimary));
        OnPropertyChanged(nameof(Secondary));
        RelayCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>
/// The bottom bar's control (U3-1), over a <see cref="StudioActionBarViewModel"/>. The main button and Cancel
/// take each other's place; when the one that goes had the keyboard focus, the other gets it.
/// </summary>
[TemplatePart(Name = PrimaryPart, Type = typeof(Button))]
[TemplatePart(Name = CancelPart, Type = typeof(Button))]
[TemplatePart(Name = ButtonsPart, Type = typeof(Panel))]
public sealed class StudioActionBar : Control
{
    private const string PrimaryPart = "PART_Primary";
    private const string CancelPart = "PART_Cancel";
    private const string ButtonsPart = "PART_Buttons";

    private bool _wasRunning;
    private bool _hadFocus;
    private IReadOnlyList<StudioAction> _shown = [];

    static StudioActionBar()
    {
        FocusableProperty.OverrideMetadata(typeof(StudioActionBar), new FrameworkPropertyMetadata(false));
    }

    public StudioActionBar()
    {
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is StudioActionBarViewModel old)
            {
                PropertyChangedEventManager.RemoveHandler(old, OnRunningChanged, nameof(StudioActionBarViewModel.IsRunning));
                PropertyChangedEventManager.RemoveHandler(old, OnSecondaryChanged, nameof(StudioActionBarViewModel.Secondary));
            }
            ShowSecondary();
            if (e.NewValue is not StudioActionBarViewModel bar)
                return;
            _wasRunning = bar.IsRunning;
            PropertyChangedEventManager.AddHandler(bar, OnRunningChanged, nameof(StudioActionBarViewModel.IsRunning));
            PropertyChangedEventManager.AddHandler(bar, OnSecondaryChanged, nameof(StudioActionBarViewModel.Secondary));
        };
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _shown = [];
        ShowSecondary();
    }

    private void OnSecondaryChanged(object? sender, PropertyChangedEventArgs e) => ShowSecondary();

    /// <summary>The plain buttons stand in one panel with the main one, so all of them wrap together.</summary>
    private void ShowSecondary()
    {
        var actions = (DataContext as StudioActionBarViewModel)?.Secondary ?? [];
        if (GetTemplateChild(ButtonsPart) is not Panel panel || actions.SequenceEqual(_shown))
            return;
        panel.Children.RemoveRange(0, _shown.Count);
        _shown = actions;
        for (var i = 0; i < actions.Count; i++)
        {
            var button = new Button { DataContext = actions[i] };
            button.SetResourceReference(StyleProperty, "StudioBarButton");
            panel.Children.Insert(i, button);
        }
    }

    private void OnRunningChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not StudioActionBarViewModel bar || bar.IsRunning == _wasRunning)
            return;
        _wasRunning = bar.IsRunning;
        // Pressing Cancel can turn it off and drop the focus long before the run has stopped, so whether the focus
        // belongs here is kept from the start of the run. A user who went elsewhere meanwhile keeps the focus there.
        if (bar.IsRunning)
            _hadFocus = IsKeyboardFocusWithin;
        else
            _hadFocus |= IsKeyboardFocusWithin;
        if (!_hadFocus)
            return;
        // Once the buttons have changed places.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (GetTemplateChild(bar.IsRunning ? CancelPart : PrimaryPart) is not Button button)
                return;
            if (IsKeyboardFocusWithin && button.IsEnabled)
                button.Focus();
            else
                StudioFocus.GiveWhenLost(button);
        });
    }
}
