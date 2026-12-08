using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Security;

namespace VarManager.App.Sections;

/// <summary>
/// Tools › Security scan (U1-4): every package whose plugin code the scan flagged, with each flag's
/// file, line and reason in the detail pane. The results come from the index (the scan runs during
/// Refresh); this screen only lists them. It always says that a clean result is no proof of safety.
/// </summary>
public sealed class SecuritySectionViewModel : SectionViewModel
{
    public const string SectionKey = "security-scan";

    /// <summary>Shown on the screen and in the detail pane, always.</summary>
    public const string NotProofText =
        "A clean result doesn't prove a package is safe. The scan reads plugin code for things it could do, such as " +
        "contacting the internet, opening links, reaching files outside VaM, starting programs or hiding code. It doesn't " +
        "run the code and can't see inside a .dll, and code can be written to slip past it. Only use plugins from creators you trust.";

    private readonly Action<IndexRecord> _openInLibrary;
    private IReadOnlyList<SecurityRowViewModel> _all = [];
    private IReadOnlyList<SecurityRowViewModel> _rows = [];
    private SecurityRowViewModel? _selected;
    private SecurityShowOption _show;
    private string _searchText = "";
    private int _possibleMalware;
    private int _suspicious;
    private int _clean;
    private int _noPlugins;
    private int _unchecked;
    private int _notYetChecked;

    /// <param name="openInLibrary">Shows a package in the Library; the section switches there first.</param>
    public SecuritySectionViewModel(Action<IndexRecord> openInLibrary)
        : base(SectionKey, "Security scan", "")
    {
        _openInLibrary = openInLibrary;
        _show = ShowOptions[0];
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
    }

    /// <summary>What the list shows: flagged packages (the default), one level, or every package with code.</summary>
    public static IReadOnlyList<SecurityShowOption> ShowOptions { get; } =
    [
        new SecurityShowOption("Security warnings", r => r.Report.IsFlagged),
        new SecurityShowOption("Possible malware", r => r.Report.Verdict == SecurityVerdict.PossibleMalware),
        new SecurityShowOption("Suspicious", r => r.Report.Verdict == SecurityVerdict.Suspicious),
        new SecurityShowOption("Clean plugins", r => r.Report.Verdict == SecurityVerdict.Clean),
        new SecurityShowOption("Every package with plugin code", r => r.Report.CodeFiles.Count > 0),
    ];

    public SecurityShowOption Show
    {
        get => _show;
        set
        {
            if (SetProperty(ref _show, value ?? ShowOptions[0]))
                ApplyFilter();
        }
    }

    public string NotProof => NotProofText;

    public IReadOnlyList<SecurityRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public SecurityRowViewModel? SelectedRow
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
                Detail = value is null ? null : new SecurityDetailViewModel(value, Open);
        }
    }

    /// <summary>Filters on the package name and on the flagged files and reasons; every word must match.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                ApplyFilter();
        }
    }

    public ICommand ClearSearchCommand { get; }

    /// <summary>"2 possible malware · 14 suspicious · 310 clean plugins · 9,674 no plugins".</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>
            {
                $"{_possibleMalware:N0} possible malware",
                $"{_suspicious:N0} suspicious",
                $"{_clean:N0} clean plugins",
                $"{_noPlugins:N0} no plugins",
            };
            if (_unchecked > 0)
                parts.Add($"{_unchecked:N0} couldn't be opened");
            if (_notYetChecked > 0)
                parts.Add($"{_notYetChecked:N0} not checked yet (Refresh checks them)");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Nothing to list for the current choice.</summary>
    public bool IsEmpty => _rows.Count == 0;

    /// <summary>The empty list's heading, for the current choice.</summary>
    public string EmptyTitle => _show == ShowOptions[0] ? "No security warnings" : "Nothing to list";

    public string EmptyText => _show == ShowOptions[0]
        ? "No package's plugin code matched a rule. That isn't proof they are safe; see the note above."
        : "No package matches this choice.";

    /// <summary>Rebuilds the list from the index; the selected package is kept if it is still listed.</summary>
    public void Load(PackageIndex index)
    {
        var selected = _selected?.Record.Path;
        var records = index.Records.ToList();
        _possibleMalware = Count(records, SecurityVerdict.PossibleMalware);
        _suspicious = Count(records, SecurityVerdict.Suspicious);
        _clean = Count(records, SecurityVerdict.Clean);
        _noPlugins = Count(records, SecurityVerdict.NoPlugins);
        _unchecked = Count(records, SecurityVerdict.Unchecked);
        _notYetChecked = records.Count(r => r.Security is null);
        _all = records
            .Where(r => r.Security is { } s && (s.IsFlagged || s.CodeFiles.Count > 0))
            .Select(r => new SecurityRowViewModel(r))
            .OrderBy(r => r.Rank)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Record.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // The sidebar count: warnings on installed packages, the ones VaM loads.
        Badge = records.Count(r => r.Location == PackageLocation.AddonPackages && r.Security?.IsFlagged == true);
        OnPropertyChanged(nameof(Summary));
        ApplyFilter();
        SelectedRow = selected is null ? null : _rows.FirstOrDefault(r => string.Equals(r.Record.Path, selected, StringComparison.OrdinalIgnoreCase));
    }

    private static int Count(List<IndexRecord> records, SecurityVerdict verdict) => records.Count(r => r.Security?.Verdict == verdict);

    private void Open(IndexRecord record)
    {
        Navigate(LibrarySectionViewModel.SectionKey);
        _openInLibrary(record);
    }

    private void ApplyFilter()
    {
        var terms = _searchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Rows = _all.Where(r => _show.Includes(r) && terms.All(r.Matches)).ToList();
        if (_selected is not null && !_rows.Contains(_selected))
            SelectedRow = null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyText));
    }
}

/// <summary>One choice in "Show".</summary>
public sealed class SecurityShowOption
{
    private readonly Func<SecurityRowViewModel, bool> _includes;

    public SecurityShowOption(string name, Func<SecurityRowViewModel, bool> includes)
    {
        Name = name;
        _includes = includes;
    }

    public string Name { get; }

    public bool Includes(SecurityRowViewModel row) => _includes(row);

    /// <summary>The label, which is also what screen readers and UI Automation see for the item.</summary>
    public override string ToString() => Name;
}

/// <summary>One package on the Security screen.</summary>
public sealed class SecurityRowViewModel
{
    public SecurityRowViewModel(IndexRecord record)
    {
        Record = record;
        Report = record.Security!;
    }

    public IndexRecord Record { get; }

    public SecurityReport Report { get; }

    public string Name => Record.FullName ?? System.IO.Path.GetFileName(Record.Path);

    public string LocationText => PackageRowViewModel.LocationName(Record.Location);

    public string VerdictText => SecurityReport.Label(Report.Verdict);

    public bool IsPossibleMalware => Report.Verdict == SecurityVerdict.PossibleMalware;

    public bool IsFlagged => Report.IsFlagged;

    public int FlagCount => Report.Flags.Count;

    /// <summary>The first flag's reason, the most serious first, for the list.</summary>
    public string TopReason => Report.Flags.OrderByDescending(f => f.Level).Select(f => f.Reason).FirstOrDefault() ?? "";

    /// <summary>Sort key: possible malware first, then suspicious, then clean.</summary>
    public int Rank => Report.Verdict switch
    {
        SecurityVerdict.PossibleMalware => 0,
        SecurityVerdict.Suspicious => 1,
        _ => 2,
    };

    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Report.Flags.Any(f => f.File.Contains(term, StringComparison.OrdinalIgnoreCase) || f.Reason.Contains(term, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The detail pane on the Security screen: every flag with its file, line and reason.</summary>
public sealed class SecurityDetailViewModel
{
    public SecurityDetailViewModel(SecurityRowViewModel row, Action<IndexRecord> open)
    {
        Row = row;
        OpenCommand = new RelayCommand(() => open(row.Record));
        Flags = row.Report.Flags
            .OrderByDescending(f => f.Level)
            .ThenBy(f => f.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Line)
            .Select(f => new SecurityFlagViewModel(f))
            .ToList();
    }

    public SecurityRowViewModel Row { get; }

    public string Title => Row.Name;

    /// <summary>"Possible malware · AddonPackages".</summary>
    public string Subtitle => $"{Row.VerdictText} · {Row.LocationText}";

    public bool IsPossibleMalware => Row.IsPossibleMalware;

    public bool IsFlagged => Row.IsFlagged;

    public ICommand OpenCommand { get; }

    public IReadOnlyList<SecurityFlagViewModel> Flags { get; }

    public bool HasFlags => Flags.Count > 0;

    public string FlagsHeader => Flags.Count == 1 ? "1 flag" : $"{Flags.Count:N0} flags";

    public IReadOnlyList<string> CodeFiles => Row.Report.CodeFiles;

    public string CodeFilesHeader => $"Plugin code and program files · {CodeFiles.Count:N0}";

    public string NotProof => SecuritySectionViewModel.NotProofText;
}

/// <summary>One flag: where it is and why, in plain words.</summary>
public sealed class SecurityFlagViewModel
{
    public SecurityFlagViewModel(SecurityFlag flag)
    {
        Flag = flag;
    }

    public SecurityFlag Flag { get; }

    public string File => Flag.File;

    /// <summary>"line 12", "lines 12, 40 and 3 more", or "the whole file".</summary>
    public string Where => Flag.Where;

    public string Reason => Flag.Reason;

    public string Level => SecurityReport.Label(Flag.Level);

    public bool IsPossibleMalware => Flag.Level == SecurityVerdict.PossibleMalware;

    /// <summary>The matching line as written, shortened; empty for a whole-file flag.</summary>
    public string Excerpt => Flag.Excerpt ?? "";

    public bool HasExcerpt => !string.IsNullOrEmpty(Flag.Excerpt);
}
