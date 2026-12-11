using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;

namespace VarManager.App.Sections;

/// <summary>A dependency or used-by entry in the detail pane; clicking it opens that package.</summary>
public sealed class PackageLinkViewModel
{
    public PackageLinkViewModel(string name, string status, PackageLinkState state, ICommand? open)
    {
        Name = name;
        Status = status;
        State = state;
        OpenCommand = open;
    }

    public string Name { get; }

    /// <summary>"Installed", "In archive", "In inbox" or "Missing"; empty for used-by entries.</summary>
    public string Status { get; }

    public PackageLinkState State { get; }

    public bool IsMissing => State == PackageLinkState.Missing;

    public bool IsElsewhere => State == PackageLinkState.Elsewhere;

    /// <summary>Null when there is nothing to open (a missing dependency).</summary>
    public ICommand? OpenCommand { get; }

    public bool CanOpen => OpenCommand is not null;

    /// <summary>U2-4: for a dependency that isn't installed, where a copy is (archive, inbox, Keep); null when nowhere.</summary>
    public PackageLocation? CopyLocation { get; init; }
}

public enum PackageLinkState
{
    Installed,
    Elsewhere,
    Missing,
}

/// <summary>
/// The detail pane for one package (docs/UI.md, "Detail pane"): what it is, where it is, its
/// dependencies and who uses it, what it contains, and the actions that apply.
/// </summary>
public sealed class PackageDetailViewModel
{
    public PackageDetailViewModel(
        PackageRowViewModel row,
        DependencyGraph graph,
        Action<IndexRecord> open,
        ICommand copyName,
        ICommand showInExplorer,
        LibrarySectionViewModel? actions = null)
    {
        Actions = actions;
        var record = row.Record;
        Row = row;
        CopyNameCommand = copyName;
        ShowInExplorerCommand = showInExplorer;
        Pane = actions?.DetailPane ?? new DetailPaneState();
        EnlargeCommand = new RelayCommand(() => Pane.Enlarge(Thumbnail?.Image, Title, Thumbnail?.LoadLarge));

        Dependencies = graph.DirectDependencies(record).Select(d => Link(d.Reference, d.Target, graph, open)).ToList();
        var direct = new HashSet<string>(record.Dependencies, StringComparer.OrdinalIgnoreCase);
        IndirectMissing = graph.MissingDependencies(record)
            .Where(r => !direct.Contains(r))
            .Select(r => Link(r, null, graph, open))
            .ToList();
        // D18-6: who uses it, from the counts the Library made once for the whole index.
        IncludesStored = actions?.UsedByIncludesStored ?? false;
        var dependents = (actions?.Dependents ?? new DependentsIndex(new PackageIndex(), graph)).For(record, IncludesStored);
        UsedByCount = dependents.Count;
        UsedBy = dependents
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxUsedBy)
            .Select(d => UserLink(d, open, actions))
            .ToList();
        UsedByGroups = dependents
            .GroupBy(d => d.Kind)
            .Select(g => new UsedByGroupViewModel(
                $"{GroupName(g.Key)} ({g.Count():N0})",
                g.Take(MaxUsedBy).Select(d => UserLink(d, open, actions)).ToList(),
                g.Count() > MaxUsedBy ? $"and {g.Count() - MaxUsedBy:N0} more" : null))
            .ToList();
        UsedByPackages = dependents.Where(d => d.Package is not null).Select(d => d.Package!).ToList();
        if (actions is not null && UsedByPackages.Count > 0)
            SelectUsersCommand = new RelayCommand(() => actions.SelectPackages(UsedByPackages));
        Versions = row.OtherVersions
            .Select(r => new PackageLinkViewModel(
                r.Version is { } v ? $"v{v}" : System.IO.Path.GetFileName(r.Path),
                $"{PackageRowViewModel.LocationName(r.Record.Location)} \u00b7 {r.SizeText}",
                r.IsInstalled ? PackageLinkState.Installed : PackageLinkState.Elsewhere,
                actions is null ? null : new RelayCommand(() => actions.ShowVersion(r))))
            .ToList();
        Contents = ContentsText(record.Content);
        NoteEditor = actions?.NewNoteEditor([row]);
        GeneratedPresets = row.GeneratedPresets
            .Select(p => new PackageLinkViewModel(System.IO.Path.GetFileName(p), "Generated", PackageLinkState.Installed, actions?.ShowFileCommand(p)))
            .ToList();
        if (actions?.Bundles is { } bundles && row.IsLook && record.Location == PackageLocation.AddonPackages && !record.Unreadable)
        {
            Bundled = new BundledContentViewModel(record, bundles, open, actions.OpenUrl, row.BundleAccepted, accepted => actions.SetBundleAccepted(record, accepted), actions.Extractor, actions.FolderExtractor);
            _ = Bundled.LoadAsync();
        }
        if (actions?.Stripper is { } stripper && record.Location == PackageLocation.AddonPackages && !record.Unreadable)
        {
            if (record.Dependencies.Count > 0)
                Strip = new StripPanelViewModel(record, stripper);
            var active = stripper.Active(record);
            var redo = stripper.RedoFor(record);
            if (active is not null || redo is not null)
                StripHistory = new StripHistoryViewModel(active, redo, stripper.StageRedo);
        }
    }

    /// <summary>Used-by entries listed in the pane; a popular dependency can have thousands.</summary>
    public const int MaxUsedBy = 100;

    public PackageRowViewModel Row { get; }

    /// <summary>U2-4: the remembered tab and the enlarged preview, shared with the other screens.</summary>
    public DetailPaneState Pane { get; }

    /// <summary>U2-4: shows the preview large over the window.</summary>
    public ICommand EnlargeCommand { get; }

    /// <summary>U2-4: the type badge's source: the row, so Set type updates the header too.</summary>
    public object BadgeSource => Row;

    /// <summary>"by Kestrel"; empty for a file whose name has no creator.</summary>
    public string ByCreator => string.IsNullOrEmpty(Record.Creator) ? "" : $"by {Record.Creator}";

    /// <summary>"Kestrel.Hana"; the file name for a file whose name isn't Creator.Package.Version.</summary>
    public string PackageId => Record.PackageId ?? System.IO.Path.GetFileName(Record.Path);

    /// <summary>"v12"; empty without a version.</summary>
    public string VersionText => Record.Version is { } v ? $"v{v}" : "";

    public string SizeText => Row.SizeText;

    /// <summary>U2-4: dependencies missing for VaM: direct ones not installed plus those further down.</summary>
    public int MissingCount => Dependencies.Count(d => d.State != PackageLinkState.Installed) + IndirectMissing.Count;

    /// <summary>
    /// U2-4: the health line (<see cref="DetailHealth"/>), worked out once: amber for an installed package's
    /// missing dependencies (not those marked Ignore in the health check) and its other health check problems,
    /// neutral for a stored package's dependencies that aren't installed, else green.
    /// </summary>
    public HealthLine Health => _health ??= DetailHealth.For(UnreadableReason, IsInstalledFile, MissingLinks(Dependencies, IndirectMissing),
        Actions?.HealthIgnored, Row.ReviewReasons, Row.SecurityText);

    private HealthLine? _health;

    public string HealthText => Health.Text;

    /// <summary>"healthy" (green), "review" (amber) or "neutral" (muted).</summary>
    public string HealthKind => Health.Kind;

    /// <summary>The dependency entries that aren't installed, with where a copy is, for the health line.</summary>
    internal static IEnumerable<(string Reference, PackageLocation? Copy)> MissingLinks(IEnumerable<PackageLinkViewModel> direct, IEnumerable<PackageLinkViewModel> further) =>
        direct.Where(d => d.State != PackageLinkState.Installed).Concat(further).Select(d => (d.Name, d.CopyLocation));

    /// <summary>U2-4: the Dependencies tab's header, with the number of direct dependencies: "Dependencies (3)".</summary>
    public string DependenciesTabHeader => $"Dependencies ({Dependencies.Count:N0})";

    /// <summary>The security scan's verdict ("Suspicious", "Clean plugins"…), shown in Overview once scanned.</summary>
    public string SecurityText => Row.SecurityText;

    public bool HasSecurity => SecurityText.Length > 0;

    /// <summary>The package's other files, newest first (D14-1); opening one shows every version and selects it.</summary>
    public IReadOnlyList<PackageLinkViewModel> Versions { get; }

    public bool HasVersions => Versions.Count > 0;

    /// <summary>"Other versions (4)".</summary>
    public string VersionsHeader => $"Other versions ({Versions.Count:N0})";

    public IndexRecord Record => Row.Record;

    public ThumbnailViewModel? Thumbnail => Row.Thumbnail;

    public string Title => Record.FullName ?? System.IO.Path.GetFileName(Record.Path);

    /// <summary>"v12 · 240 MB".</summary>
    public string Subtitle => Record.Version is { } v ? $"v{v} · {Row.SizeText}" : Row.SizeText;

    /// <summary>U2-4: the header's mono line, <see cref="Subtitle"/>.</summary>
    public string HeaderLine => Subtitle;

    public string Creator => Row.Creator;

    public string LocationText => Row.LocationText;

    public string FilePath => Record.Path;

    /// <summary>"Archive: identical copy in the archive" and so on.</summary>
    public string ArchiveText => Row.Archive.State switch
    {
        ArchiveState.Archived when Row.Archive.MatchedReupload => "Archive: identical to an archived re-upload",
        ArchiveState.Archived => "Archive: identical copy in the archive",
        ArchiveState.Differs => "Archive: the archive copy is a different file",
        ArchiveState.Stripped when Row.Archive.ChangedOnly => "Archive: changed by Var Manager (preload morphs); the archive keeps the original",
        ArchiveState.Stripped => "Archive: stripped by Var Manager; the archive keeps the original",
        ArchiveState.Unverified => "Archive: a copy is there, not checked yet",
        ArchiveState.ArchiveOnly when Record.IsReupload => "Archive: only an archived re-upload, not installed",
        ArchiveState.ArchiveOnly => "Archive: only in the archive, not installed",
        _ => "Archive: not archived",
    };

    public bool ArchiveDiffers => Row.ArchiveDiffers;

    public bool IsInstalledFile => Record.Location == PackageLocation.AddonPackages;

    public bool IsArchiveFile => Record.Location == PackageLocation.Archive;

    /// <summary>In the Keep folder (R1-13): Move back is offered instead of Keep.</summary>
    public bool IsKeptFile => Record.Location == PackageLocation.Keep;

    /// <summary>Installed or archived and not kept yet: Keep is offered (R1-14).</summary>
    public bool CanBeKept => (IsInstalledFile || IsArchiveFile) && !Row.IsKept && Actions?.KeepStager is not null;

    public string Modified => Record.ModifiedUtc == default ? "" : Record.ModifiedUtc.ToLocalTime().ToString("g");

    public string? License => string.IsNullOrWhiteSpace(Record.LicenseType) ? null : Record.LicenseType;

    public string? Description => string.IsNullOrWhiteSpace(Record.Description) ? null : Record.Description.Trim();

    public bool HasDescription => Description is not null;

    public bool IsUnreadable => Record.Unreadable;

    public string? UnreadableReason => Record.Unreadable ? Record.Reason ?? "The package couldn't be read." : null;

    public IReadOnlyList<PackageLinkViewModel> Dependencies { get; }

    /// <summary>Missing packages needed further down the chain, not by this package directly.</summary>
    public IReadOnlyList<PackageLinkViewModel> IndirectMissing { get; }

    /// <summary>Every user by name, packages and own files together (capped at <see cref="MaxUsedBy"/>).</summary>
    public IReadOnlyList<PackageLinkViewModel> UsedBy { get; }

    /// <summary>The users split into looks, scenes, other packages and your own content (D18-6); empty groups left out.</summary>
    public IReadOnlyList<UsedByGroupViewModel> UsedByGroups { get; }

    /// <summary>The packages among the users, for "Select all".</summary>
    public IReadOnlyList<IndexRecord> UsedByPackages { get; }

    /// <summary>Selects the packages that use this one, so the usual actions apply to them; null without any.</summary>
    public ICommand? SelectUsersCommand { get; }

    public bool CanSelectUsers => SelectUsersCommand is not null;

    /// <summary>"Select all 14": the own files among the users can't be selected.</summary>
    public string SelectUsersText => UsedByPackages.Count == 1 ? "Select it" : $"Select all {UsedByPackages.Count:N0}";

    /// <summary>The counts include archived and kept packages (the switch, kept by the Library).</summary>
    public bool IncludesStored { get; }

    /// <summary>The switch is shown with the Library behind the pane.</summary>
    public bool HasUsedBySwitch => Actions is not null;

    /// <summary>"Dependencies · 2 missing", "Dependencies · none" and so on.</summary>
    public string DependenciesHeader
    {
        get
        {
            if (Dependencies.Count == 0 && IndirectMissing.Count == 0)
                return "Dependencies · none";
            // VaM only sees AddonPackages, so a dependency kept in the archive or inbox is missing too.
            var missing = Dependencies.Count(d => d.State != PackageLinkState.Installed) + IndirectMissing.Count;
            return missing == 0 ? $"Dependencies · {Dependencies.Count:N0}" : $"Dependencies · {Dependencies.Count:N0}, {missing:N0} missing";
        }
    }

    public int UsedByCount { get; }

    public string UsedByHeader => UsedByCount > 0 ? $"Used by · {UsedByCount:N0}"
        : IncludesStored ? "Used by · nothing" : "Used by · nothing installed";

    /// <summary>"and 1,234 more" when the list is cut short.</summary>
    public string? UsedByMore => UsedByCount > UsedBy.Count ? $"and {UsedByCount - UsedBy.Count:N0} more" : null;

    public bool HasIndirectMissing => IndirectMissing.Count > 0;

    /// <summary>The package's note (D16-2), saved at once; null without user data.</summary>
    public NoteEditorViewModel? NoteEditor { get; }

    public bool HasNoteEditor => NoteEditor is not null;

    /// <summary>Stripping dependencies from meta.json (D11-2); null when the package can't be stripped.</summary>
    public StripPanelViewModel? Strip { get; }

    public bool CanStrip => Strip is not null;

    /// <summary>What was stripped from this version, or the offer to redo an earlier strip (D11-3); null when neither applies.</summary>
    public StripHistoryViewModel? StripHistory { get; }

    public bool HasStripHistory => StripHistory is not null;

    /// <summary>"2 scenes (3 people) · 1 look · 4 hair"; null when the contents weren't read.</summary>
    public string? Contents { get; }

    /// <summary>The Presets section is shown for looks only (D14-3).</summary>
    public bool IsLook => Row.IsLook;

    /// <summary>"Presets · 1 shipped, 2 generated", "Presets · none".</summary>
    public string PresetsHeader
    {
        get
        {
            var parts = new List<string>();
            if (Row.HasPreset)
                parts.Add($"{Record.Content!.AppearancePresets:N0} shipped");
            if (GeneratedPresets.Count > 0)
                parts.Add($"{GeneratedPresets.Count:N0} generated");
            return "Presets · " + (parts.Count == 0 ? "none" : string.Join(", ", parts));
        }
    }

    /// <summary>What the shipped presets are, or how to get one when there is none.</summary>
    public string PresetsText => Row.HasPreset
        ? Record.Content!.AppearancePresets == 1 ? "The package ships an appearance preset." : $"The package ships {Record.Content!.AppearancePresets:N0} appearance presets."
        : GeneratedPresets.Count > 0 ? "The package ships no preset."
        : "No preset yet. The Var Manager plugin in VaM can make one from the look's scene.";

    /// <summary>Presets the plugin made for the look (P4); clicking one shows it in Explorer.</summary>
    public IReadOnlyList<PackageLinkViewModel> GeneratedPresets { get; }

    public bool HasGeneratedPresets => GeneratedPresets.Count > 0;

    /// <summary>Where the generated presets are.</summary>
    public string? GeneratedPresetsFolder => Row.GeneratedPresets.Count == 0 ? null
        : $"Made by the Var Manager plugin, in {System.IO.Path.GetDirectoryName(Row.GeneratedPresets[0])}. Click one to show it in Explorer.";

    /// <summary>What an installed look carries of hair, clothing, morphs and textures (D14-7); null otherwise.</summary>
    public BundledContentViewModel? Bundled { get; }

    public bool HasBundled => Bundled is not null;

    /// <summary>The Library, for the actions that apply to the selection (Archive); null in tests without one.</summary>
    public LibrarySectionViewModel? Actions { get; }

    public ICommand CopyNameCommand { get; }

    public ICommand ShowInExplorerCommand { get; }

    /// <summary>A dependency entry: installed, elsewhere (archive, inbox, Keep) or missing; also the Inbox pane's (U2-4).</summary>
    internal static PackageLinkViewModel Link(string reference, IndexRecord? installed, DependencyGraph graph, Action<IndexRecord>? open)
    {
        if (installed is not null)
            return new PackageLinkViewModel(reference, "Installed", PackageLinkState.Installed, open is null ? null : new RelayCommand(() => open(installed)));
        var elsewhere = graph.ResolveElsewhere(reference);
        if (elsewhere is not null)
        {
            var where = elsewhere.Location switch
            {
                PackageLocation.Inbox => "In inbox",
                PackageLocation.Keep => "In Keep folder",
                _ => "In archive",
            };
            return new PackageLinkViewModel(reference, where, PackageLinkState.Elsewhere, open is null ? null : new RelayCommand(() => open(elsewhere)))
            {
                CopyLocation = elsewhere.Location,
            };
        }
        return new PackageLinkViewModel(reference, "Missing", PackageLinkState.Missing, null);
    }

    private static PackageLinkViewModel UserLink(Dependent dependent, Action<IndexRecord> open, LibrarySectionViewModel? actions)
    {
        if (dependent.Package is { } package)
        {
            var status = package.Location switch
            {
                PackageLocation.Archive => "In archive",
                PackageLocation.Keep => "In Keep folder",
                PackageLocation.Inbox => "In inbox",
                _ => "",
            };
            return new PackageLinkViewModel(dependent.Name, status,
                package.Location == PackageLocation.AddonPackages ? PackageLinkState.Installed : PackageLinkState.Elsewhere,
                new RelayCommand(() => open(package)));
        }
        // Your own file: clicking it shows it in Explorer.
        return new PackageLinkViewModel(dependent.Name, "Your content", PackageLinkState.Installed, actions?.ShowFileCommand(dependent.File!));
    }

    private static string GroupName(DependentKind kind) => kind switch
    {
        DependentKind.Look => "Looks",
        DependentKind.Scene => "Scenes",
        DependentKind.Package => "Other packages",
        _ => "Your own content",
    };

    public static string? ContentsText(IndexContent? content)
    {
        if (content is null)
            return null;
        var parts = new List<string>();
        if (content.Scenes.Count > 0)
        {
            var scenes = Count(content.Scenes.Count, "scene", "scenes");
            parts.Add(content.PersonAtoms > 0 ? $"{scenes} ({Count(content.PersonAtoms, "person", "people")})" : scenes);
        }
        if (content.AppearancePresets > 0)
            parts.Add(Count(content.AppearancePresets, "look", "looks"));
        if (content.Hair > 0)
            parts.Add($"{content.Hair:N0} hair");
        if (content.Clothing > 0)
            parts.Add($"{content.Clothing:N0} clothing");
        if (content.Morphs > 0)
            parts.Add(Count(content.Morphs, "morph", "morphs"));
        if (content.Textures > 0)
            parts.Add(Count(content.Textures, "texture", "textures"));
        return parts.Count == 0 ? "No scenes, looks or assets" : string.Join(" · ", parts);
    }

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";
}

/// <summary>One part of the used-by list (D18-6): "Looks (8)" and its entries.</summary>
public sealed class UsedByGroupViewModel(string header, IReadOnlyList<PackageLinkViewModel> items, string? more)
{
    public string Header { get; } = header;

    public IReadOnlyList<PackageLinkViewModel> Items { get; } = items;

    /// <summary>"and 1,234 more" when the group is cut short.</summary>
    public string? More { get; } = more;
}

/// <summary>The detail pane with several packages selected: how many, how big, and the shared actions.</summary>
public sealed class SelectionDetailViewModel
{
    public SelectionDetailViewModel(int count, long size, ICommand copyNames, LibrarySectionViewModel? actions = null)
    {
        Actions = actions;
        Title = $"{count:N0} packages selected";
        SizeText = Formatting.Bytes(size);
        CopyNamesCommand = copyNames;
    }

    public string Title { get; }

    public string SizeText { get; }

    public ICommand CopyNamesCommand { get; }

    /// <summary>The Library, for the actions that apply to the selection (Archive).</summary>
    public LibrarySectionViewModel? Actions { get; }
}
