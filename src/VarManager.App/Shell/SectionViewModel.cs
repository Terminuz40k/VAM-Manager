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
        internal set => SetProperty(ref _area, value);
    }

    private string _area = "";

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
            ShowNotice(await quick.ApplyAsync());
    }

    /// <summary>Shows a line in the section's notice; sections with a notice override it.</summary>
    protected virtual void ShowNotice(string text)
    {
    }

    /// <summary>Called each time the section is shown, including at startup. Sections refresh here.</summary>
    public virtual void OnActivated()
    {
    }
}
