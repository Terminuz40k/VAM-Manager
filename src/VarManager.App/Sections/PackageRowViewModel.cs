using VarManager.App.Mvvm;
using VarManager.App.Selection;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;

namespace VarManager.App.Sections;

/// <summary>One package file in the Library list.</summary>
public sealed class PackageRowViewModel : ObservableObject, ISelectable
{
    private readonly Func<IndexRecord, ThumbnailViewModel>? _thumbnails;
    private ThumbnailViewModel? _thumbnail;
    private bool _isSelected;

    public PackageRowViewModel(IndexRecord record, string folder, int missingDependencies, Func<IndexRecord, ThumbnailViewModel>? thumbnails = null)
    {
        Record = record;
        _thumbnails = thumbnails;
        Folder = folder;
        MissingDependencies = missingDependencies;
        Creator = record.Creator ?? "";
        Package = record.Package ?? System.IO.Path.GetFileNameWithoutExtension(record.Path);
        DependencyText = record.Unreadable ? "Unreadable"
            : missingDependencies == 0 ? "OK"
            : $"{missingDependencies:N0} missing";
        DependencyRank = record.Unreadable ? int.MaxValue : missingDependencies;
        SearchText = $"{Creator}.{Package}";
    }

    /// <summary>What search matches against: "Creator.Package".</summary>
    public string SearchText { get; }

    public IndexRecord Record { get; }

    public string Path => Record.Path;

    public string Creator { get; }

    public string Package { get; }

    public int? Version => Record.Version;

    public long Size => Record.Size;

    public string SizeText => Formatting.Bytes(Record.Size);

    /// <summary>The subfolder of AddonPackages the file is in, "(root)" at the top.</summary>
    public string Folder { get; }

    public int MissingDependencies { get; }

    public bool HasMissingDependencies => MissingDependencies > 0 && !Record.Unreadable;

    public bool IsUnreadable => Record.Unreadable;

    /// <summary>"OK", "2 missing" or "Unreadable".</summary>
    public string DependencyText { get; }

    /// <summary>Sort key: OK first, then by missing count, unreadable last.</summary>
    public int DependencyRank { get; }

    /// <summary>The unreadable reason or the full name, for the tooltip.</summary>
    public string ToolTip => Record.Unreadable ? Record.Reason ?? "Unreadable" : Record.FullName ?? Record.Path;

    /// <summary>Created when a view first asks for it; null without a thumbnail source.</summary>
    public ThumbnailViewModel? Thumbnail => _thumbnail ??= _thumbnails?.Invoke(Record);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
