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

    /// <summary>Icon glyph from Segoe Fluent Icons.</summary>
    public string Glyph { get; }

    public bool IsPinnedToBottom { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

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

    /// <summary>Called each time the section is shown, including at startup. Sections refresh here.</summary>
    public virtual void OnActivated()
    {
    }
}
