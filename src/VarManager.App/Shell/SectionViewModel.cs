using VarManager.App.Mvvm;

namespace VarManager.App.Shell;

/// <summary>
/// One sidebar section (docs/UI.md, "Sidebar sections"). Its view is chosen by a DataTemplate
/// on the concrete type. Sections only exist once their bucket is built.
/// </summary>
public abstract class SectionViewModel : ObservableObject
{
    private bool _isSelected;
    private int _badge;

    protected SectionViewModel(string key, string title, string glyph, bool pinnedToBottom = false)
    {
        Key = key;
        Title = title;
        Glyph = glyph;
        IsPinnedToBottom = pinnedToBottom;
    }

    /// <summary>Stable id, saved as the last section in settings.json.</summary>
    public string Key { get; }

    public string Title { get; }

    /// <summary>U2-2: the one line under the title in the page header: what the screen is for.</summary>
    public string Description { get; protected init; } = "";

    /// <summary>U2-2: the small label above the title: the sidebar area the screen sits in. Set by the shell.</summary>
    public string Area
    {
        get => _area;
        internal set
        {
            if (SetProperty(ref _area, value))
                OnPropertyChanged(nameof(HeaderLabel));
        }
    }

    private string _area = "";

    /// <summary>U3-2: false takes the small area label off the page header (Texture Studio has its own tabs under the title).</summary>
    public virtual bool ShowsAreaLabel => true;

    /// <summary>What the page header shows above the title: the area, unless the screen leaves it out.</summary>
    public string HeaderLabel => ShowsAreaLabel ? _area : "";

    /// <summary>U3-2: false takes the detail pane button off the header, for a screen that has its own button for it ("How to use this").</summary>
    public virtual bool ShowsDetailToggle => true;

    /// <summary>U3-2: the detail pane starts closed when the screen is opened (the user opens it again); what it was is back when the screen is left.</summary>
    public virtual bool StartsWithDetailPaneClosed => false;

    /// <summary>Icon glyph from Segoe Fluent Icons.</summary>
    public string Glyph { get; }

    public bool IsPinnedToBottom { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!SetProperty(ref _isSelected, value))
                return;
            foreach (var entry in SubEntries)
                entry.Refresh();
        }
    }

    /// <summary>Entries listed under this section in the sidebar (U1-2); empty for most sections.</summary>
    public IReadOnlyList<SidebarSubEntryViewModel> SubEntries { get; protected init; } = [];

    public bool HasSubEntries => SubEntries.Count > 0;

    /// <summary>Count shown next to the title; hidden when zero.</summary>
    public int Badge
    {
        get => _badge;
        protected set
        {
            if (SetProperty(ref _badge, value))
                OnPropertyChanged(nameof(HasBadge));
        }
    }

    public bool HasBadge => Badge > 0;

    /// <summary>What the detail pane shows for the current selection; null shows its placeholder.</summary>
    public object? Detail
    {
        get => _detail;
        protected set
        {
            if (SetProperty(ref _detail, value))
                OnPropertyChanged(nameof(HasDetail));
        }
    }

    public bool HasDetail => _detail is not null;

    private object? _detail;

    /// <summary>
    /// U2-4: the detail pane's remembered tab and enlarged preview, shared by every screen. The shell
    /// sets its own (kept in settings); a section on its own, as in tests, has a fresh one.
    /// </summary>
    public Sections.DetailPaneState DetailPane { get; set; } = new();

    /// <summary>Asks the shell to show another section, by its key.</summary>
    public event EventHandler<string>? NavigateRequested;

    protected void Navigate(string key) => NavigateRequested?.Invoke(this, key);

    /// <summary>R1-17: Apply from the section's notice; set by the app for sections that stage changes.</summary>
    public Sections.QuickApplyViewModel? QuickApply
    {
        get => _quickApply;
        set => SetProperty(ref _quickApply, value);
    }

    private Sections.QuickApplyViewModel? _quickApply;

    /// <summary>Applies the whole queue from the notice, and shows how it went in the notice.</summary>
    public System.Windows.Input.ICommand ApplyNowCommand => _applyNowCommand ??= new RelayCommand(
        () => _ = ApplyNowAsync(), () => _quickApply?.CanApply == true);

    private System.Windows.Input.ICommand? _applyNowCommand;

    public async Task ApplyNowAsync()
    {
        if (_quickApply is { } quick)
        {
            var text = await quick.ApplyAsync();
            ShowNotice(text, isError: quick.LastRunHadProblems);
        }
    }

    // U2-5: one notice per screen, shown by the shell as a toast at the bottom right (Shell/ToastViewModel.cs).
    // It was a bar above each screen's list before; the screens set it the same way.
    private string? _notice;
    private NoticeAction? _noticeAction;
    private bool _noticeIsError;
    private System.Windows.Input.ICommand? _dismissNoticeCommand;
    private System.Windows.Input.ICommand? _openPendingCommand;

    /// <summary>What the last action did ("Staged …", an error, …); null for none. Shown as a toast while the screen is open.</summary>
    public string? Notice
    {
        get => _notice;
        protected set => ShowNotice(value);
    }

    public bool HasNotice => !string.IsNullOrEmpty(_notice);

    /// <summary>A button the notice offers besides Apply and Open Pending, such as "Open Settings"; null for none.</summary>
    public NoticeAction? NoticeAction
    {
        get => _noticeAction;
        private set
        {
            if (SetProperty(ref _noticeAction, value))
                OnPropertyChanged(nameof(HasNoticeAction));
        }
    }

    public bool HasNoticeAction => _noticeAction is not null;

    /// <summary>The notice reports a failure; its toast stays until closed.</summary>
    public bool NoticeIsError
    {
        get => _noticeIsError;
        private set => SetProperty(ref _noticeIsError, value);
    }

    /// <summary>Raised each time a notice is shown, even with the same text again, so its toast's timer starts over.</summary>
    public event EventHandler? NoticeShown;

    public System.Windows.Input.ICommand DismissNoticeCommand => _dismissNoticeCommand ??= new RelayCommand(DismissNotice);

    /// <summary>Opens the Pending screen; the notice offers it next to Apply while anything is staged.</summary>
    public System.Windows.Input.ICommand OpenPendingCommand => _openPendingCommand ??= new RelayCommand(() => Navigate(Sections.PendingSectionViewModel.SectionKey));

    /// <summary>
    /// Shows a line in the screen's notice (its toast). <paramref name="isError"/> marks a failure: its toast stays until
    /// closed, with a red edge. <paramref name="action"/> adds a button. Null or empty text hides the notice.
    /// </summary>
    public void ShowNotice(string? text, NoticeAction? action = null, bool isError = false)
    {
        var empty = string.IsNullOrEmpty(text);
        NoticeAction = empty ? null : action;
        NoticeIsError = !empty && isError;
        if (SetProperty(ref _notice, empty ? null : text, nameof(Notice)))
            OnPropertyChanged(nameof(HasNotice));
        if (!empty)
            NoticeShown?.Invoke(this, EventArgs.Empty);
    }

    public void DismissNotice() => ShowNotice(null);

    /// <summary>Called each time the section is shown, including at startup. Sections refresh here.</summary>
    public virtual void OnActivated()
    {
    }
}
