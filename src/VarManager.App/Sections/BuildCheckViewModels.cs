using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Builder;

namespace VarManager.App.Sections;

/// <summary>A dependency in the Package Builder's check list (D17-3): installed or missing, with its version reference.</summary>
public sealed class BuildDependencyViewModel(BuildDependency dependency)
{
    public BuildDependency Dependency { get; } = dependency;

    /// <summary>"Bob.Hair.latest": what the package and its meta.json will name.</summary>
    public string Key => Dependency.Key;

    public bool IsInstalled => Dependency.Status == DependencyStatus.Installed;

    public bool IsMissing => Dependency.Status == DependencyStatus.Missing;

    public bool IsOtherVersion => Dependency.Status == DependencyStatus.OtherVersion;

    /// <summary>"Installed", "Missing" or "Other version".</summary>
    public string StatusText => Dependency.Status switch
    {
        DependencyStatus.Installed => "Installed",
        DependencyStatus.Missing => "Missing",
        _ => "Other version",
    };

    /// <summary>The version reference in words, with what is installed: "Newest version · version 4 installed".</summary>
    public string Detail
    {
        get
        {
            var reference = Describe(Dependency.VersionReference);
            return Dependency.Status switch
            {
                DependencyStatus.Installed => $"{reference} · version {Dependency.InstalledVersion} installed",
                DependencyStatus.Missing => $"{reference} · not installed",
                _ => $"{reference} · only version {Dependency.InstalledVersion} is installed",
            };
        }
    }

    public string ToolTip =>
        $"{Dependency.Key}\nLicence: {Dependency.License}\nUsed by {string.Join("\n", Dependency.UsedBy)}";

    /// <summary>"latest" → "Newest version", "3" → "Exactly version 3", "min3" → "Version 3 or newer".</summary>
    public static string Describe(string version)
    {
        if (version == "latest")
            return "Newest version";
        if (version.StartsWith("min", StringComparison.Ordinal) && int.TryParse(version.AsSpan(3), out var min))
            return $"Version {min} or newer";
        return int.TryParse(version, out var exact) ? $"Exactly version {exact}" : $"Version {version}";
    }
}

/// <summary>
/// An issue in the check list, with "Add it" or "Fix" when there is one; or a reference fixed earlier
/// (a stored <see cref="PackageProject.ReferenceFixes"/> entry), with "Undo fix".
/// </summary>
public sealed class BuildIssueViewModel
{
    /// <summary>The kind of a line that shows a stored fix; the check list's own, not one of <see cref="BuildIssueKinds"/>.</summary>
    public const string FixedKind = "Fixed";

    public BuildIssueViewModel(PackageProjectEditorViewModel owner, BuildIssue issue)
    {
        Issue = issue;
        AddCommand = new RelayCommand(() => owner.AddIssueFile(this), () => CanAdd);
        FixCommand = new RelayCommand(() => owner.FixIssue(this), () => CanFix);
        UndoFixCommand = new RelayCommand(() => owner.UndoFix(this), () => IsFixed);
    }

    /// <summary>A stored fix: <paramref name="reference"/> as the source file writes it, built as <paramref name="path"/>.</summary>
    public static BuildIssueViewModel Fixed(PackageProjectEditorViewModel owner, string reference, string path) =>
        new(owner, new BuildIssue(FixedKind, reference, "", path, path, false, []));

    public BuildIssue Issue { get; }

    /// <summary>A reference fixed earlier: shown as fixed, with "Undo fix".</summary>
    public bool IsFixed => Issue.Kind == FixedKind;

    public ICommand UndoFixCommand { get; }

    /// <summary>VaM would call it BROKEN: the package would be missing something.</summary>
    public bool IsBroken => Issue.IsBroken || Issue.Kind == BuildIssueKinds.Unreadable;

    public bool CanAdd => Issue.CanAdd && Issue.File is not null;

    public bool CanFix => Issue.Kind == BuildIssueKinds.CaseMismatch && Issue.FixPath is not null;

    public ICommand AddCommand { get; }

    public ICommand FixCommand { get; }

    /// <summary>What is wrong, in plain words, naming the file.</summary>
    public string Title
    {
        get
        {
            var file = Issue.File ?? Issue.Reference;
            var older = Issue.Message == BuildRewriter.FixableOlder || Issue.Message == BuildRewriter.BrokenOlder;
            return Issue.Kind switch
            {
                BuildIssueKinds.NotIncluded when Issue.IsArchived => $"{file} is kept in the archive, not in this project",
                BuildIssueKinds.NotIncluded when older => $"{file} (from an earlier version of this package) isn't in the package",
                BuildIssueKinds.NotIncluded => $"{file} isn't in the package",
                BuildIssueKinds.MissingFile when older => $"{file} (from an earlier version of this package) is missing",
                BuildIssueKinds.MissingFile => $"{file} is missing",
                BuildIssueKinds.Outside => $"{Issue.Reference} is outside the VaM folder",
                BuildIssueKinds.CaseMismatch => $"{Issue.Reference} doesn't match the file's case or slashes: {Issue.FixPath}",
                BuildIssueKinds.Unreadable => $"{file} couldn't be read, so its references weren't checked",
                FixedKind => $"Fixed: {Issue.Reference} is built as {Issue.FixPath}",
                _ => Issue.Message,
            };
        }
    }

    /// <summary>"Used by Saves/scene/Alice/Beach.json and 2 more".</summary>
    public string Detail
    {
        get
        {
            if (IsFixed)
                return "Your source file isn't changed. Undo fix builds it as the source writes it again.";
            var used = Issue.UsedBy;
            var first = used.Count == 0 ? "" : $"Used by {used[0]}";
            return used.Count > 1 ? $"{first} and {used.Count - 1:N0} more" : first;
        }
    }

    public string ToolTip => IsFixed
        ? $"{Issue.Reference}\nis built as\n{Issue.FixPath}"
        : $"{Issue.Message}\n\nUsed by:\n{string.Join("\n", Issue.UsedBy)}";

    /// <summary>The icon: a check mark for a fixed reference, a critical mark for a problem, a warning triangle otherwise.</summary>
    public string Glyph => IsFixed ? "" : IsBroken ?"" : "";
}
