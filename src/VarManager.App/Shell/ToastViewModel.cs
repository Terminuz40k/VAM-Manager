using System.ComponentModel;
using System.Windows.Threading;
using VarManager.App.Mvvm;

namespace VarManager.App.Shell;

/// <summary>
/// U2-5: the open screen's notice, shown as a small toast at the bottom right of the window. There is one notice per
/// screen (<see cref="SectionViewModel.Notice"/>); this only decides how long it stays. A plain notice hides itself
/// after <see cref="AutoHideAfter"/>; one with a button (Apply, Open Pending, or its own action such as Open Settings)
/// or an error (marked so by whoever shows it) stays until it is closed. Hovering a toast holds it open; once the time
/// has run out, it hides shortly after the mouse leaves.
/// </summary>
public sealed class ToastViewModel : ObservableObject
{
    /// <summary>How long a plain notice stays.</summary>
    public static readonly TimeSpan AutoHideAfter = TimeSpan.FromSeconds(6);

    /// <summary>How long a plain notice whose time ran out under the mouse stays once the mouse leaves.</summary>
    public static readonly TimeSpan HideAfterHover = TimeSpan.FromSeconds(1.5);

    private readonly Func<TimeSpan, Action, IDisposable> _startTimer;
    private SectionViewModel? _section;
    private IDisposable? _timer;
    private bool _isHovered;
    private bool _expired;

    /// <param name="startTimer">Starts a one-shot timer and returns a handle that stops it; a dispatcher timer by default.</param>
    public ToastViewModel(Func<TimeSpan, Action, IDisposable>? startTimer = null)
    {
        _startTimer = startTimer ?? StartDispatcherTimer;
    }

    /// <summary>The screen whose notice the toast shows: the open one.</summary>
    public SectionViewModel? Section
    {
        get => _section;
        set
        {
            var previous = _section;
            if (!SetProperty(ref _section, value))
                return;
            if (previous is not null)
            {
                previous.PropertyChanged -= OnSectionChanged;
                previous.NoticeShown -= OnNoticeShown;
                if (previous.QuickApply is { } quick)
                    quick.PropertyChanged -= OnQuickApplyChanged;
            }
            if (value is not null)
            {
                value.PropertyChanged += OnSectionChanged;
                value.NoticeShown += OnNoticeShown;
                if (value.QuickApply is { } quick)
                    quick.PropertyChanged += OnQuickApplyChanged;
            }
            Restart();
            Raise();
        }
    }

    public bool IsVisible => _section?.HasNotice == true;

    /// <summary>
    /// The toast shows Apply (R1-17) and Open Pending: the screen stages changes and something is staged (or an Apply
    /// is running).
    /// </summary>
    public bool ShowsApply => _section?.QuickApply?.HasPending == true;

    /// <summary>
    /// It stays until closed: it has a button besides Close (Apply and Open Pending while anything is staged, or the
    /// notice's own action) or reports an error.
    /// </summary>
    public bool IsSticky => _section is { } s && s.HasNotice && (s.NoticeIsError || s.HasNoticeAction || ShowsApply);

    /// <summary>Set by the view while the mouse is over the toast; a plain notice doesn't hide meanwhile.</summary>
    public bool IsHovered
    {
        get => _isHovered;
        set
        {
            if (!SetProperty(ref _isHovered, value))
                return;
            if (!value && _expired)
                Restart(HideAfterHover);
        }
    }

    /// <summary>A timer is running to hide the current notice; for tests.</summary>
    public bool IsTimerRunning => _timer is not null;

    private void OnNoticeShown(object? sender, EventArgs e) => Restart();

    private void OnSectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SectionViewModel.HasNotice):
                if (_section?.HasNotice != true)
                    Stop();
                Raise();
                break;
            case nameof(SectionViewModel.NoticeIsError):
            case nameof(SectionViewModel.HasNoticeAction):
                Raise();
                Restart();
                break;
            case nameof(SectionViewModel.QuickApply):
                // Rare (set once by the app); re-attach to the new one.
                var section = _section;
                Section = null;
                Section = section;
                break;
        }
    }

    private void OnQuickApplyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Sections.QuickApplyViewModel.HasPending))
            return;
        Raise();
        Restart();
    }

    /// <summary>Starts the hide timer over for the current notice, or stops it when the notice stays.</summary>
    private void Restart() => Restart(AutoHideAfter);

    private void Restart(TimeSpan after)
    {
        Stop();
        if (_section is not { HasNotice: true } || IsSticky)
            return;
        _timer = _startTimer(after, OnElapsed);
        OnPropertyChanged(nameof(IsTimerRunning));
    }

    private void Stop()
    {
        _expired = false;
        if (_timer is null)
            return;
        _timer.Dispose();
        _timer = null;
        OnPropertyChanged(nameof(IsTimerRunning));
    }

    private void OnElapsed()
    {
        _timer?.Dispose();
        _timer = null;
        OnPropertyChanged(nameof(IsTimerRunning));
        if (_section is not { HasNotice: true } section || IsSticky)
            return;
        if (_isHovered)
        {
            // Hide once the mouse leaves.
            _expired = true;
            return;
        }
        section.DismissNotice();
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(ShowsApply));
        OnPropertyChanged(nameof(IsSticky));
    }

    /// <summary>A one-shot timer on the UI thread; disposing the handle stops it.</summary>
    internal static IDisposable StartDispatcherTimer(TimeSpan after, Action elapsed)
    {
        var timer = new DispatcherTimer { Interval = after };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            elapsed();
        };
        timer.Start();
        return new TimerHandle(timer);
    }

    private sealed class TimerHandle(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}
