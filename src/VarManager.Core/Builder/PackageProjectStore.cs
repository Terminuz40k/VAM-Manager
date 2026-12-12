using VarManager.Core.Data;
using VarManager.Core.Files;

namespace VarManager.Core.Builder;

/// <summary>A project file that couldn't be read, and what was done about it.</summary>
public sealed record PackageProjectProblem(string Id, string Message);

/// <summary>The projects read at start, and any file that couldn't be read.</summary>
public sealed record PackageProjectLoad(IReadOnlyList<PackageProject> Projects, IReadOnlyList<PackageProjectProblem> Problems);

/// <summary>
/// Keeps the Package Builder's projects (D17-2): one file per project in
/// <c>VarManagerData\PackageProjects\&lt;id&gt;.json</c>, saved and loaded with the rules of every data file
/// (<see cref="DataFile"/>): a temp file and an atomic replace with a .bak, a schemaVersion, a corrupt file
/// renamed aside (<c>&lt;id&gt;.json.corrupt-&lt;time&gt;</c>) and its .bak used, never a crash. A project
/// with no readable copy is reported; its damaged file keeps that .corrupt- name next to the others and is
/// never overwritten or deleted.
/// </summary>
public sealed class PackageProjectStore
{
    public const string FolderName = "PackageProjects";
    public const string Extension = ".json";

    private readonly IRecycleBin? _recycleBin;

    public PackageProjectStore(string dataFolder, IRecycleBin? recycleBin = null)
    {
        Folder = Path.Combine(dataFolder, FolderName);
        _recycleBin = recycleBin;
    }

    public string Folder { get; }

    public string PathOf(string id) => Path.Combine(Folder, id + Extension);

    /// <summary>Every project, sorted by name. A file whose .bak is all that is left still loads.</summary>
    public PackageProjectLoad LoadAll()
    {
        var projects = new List<PackageProject>();
        var problems = new List<PackageProjectProblem>();
        if (!Directory.Exists(Folder))
            return new PackageProjectLoad(projects, problems);

        foreach (var id in Ids())
        {
            DataFileLoadResult<PackageProject> loaded;
            try
            {
                loaded = DataFile.Load(PathOf(id), () => new PackageProject(), PackageProject.CurrentSchemaVersion);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add(new PackageProjectProblem(id, $"Couldn't read the project {id}: {ex.Message}"));
                continue;
            }

            switch (loaded.Status)
            {
                case DataFileLoadStatus.Unreadable:
                    problems.Add(new PackageProjectProblem(id,
                        $"The project {id} couldn't be read ({loaded.Error}). Its file was kept as {Path.GetFileName(loaded.PreservedFile ?? PathOf(id))}."));
                    continue;
                case DataFileLoadStatus.LoadedFromBackup:
                    problems.Add(new PackageProjectProblem(id,
                        $"The project {id} was damaged; its previous save was used. The damaged file was kept as {Path.GetFileName(loaded.PreservedFile ?? "")}."));
                    break;
            }

            var project = loaded.Value;
            project.Id = id; // the file name is the id, whatever the file says
            project.Folders ??= [];
            project.Files ??= [];
            project.Excluded ??= [];
            project.PutBack?.RemoveAll(string.IsNullOrWhiteSpace);
            // A hand-edited file may hold nulls or blanks in its lists.
            project.Folders.RemoveAll(string.IsNullOrWhiteSpace);
            project.Files.RemoveAll(string.IsNullOrWhiteSpace);
            project.Excluded.RemoveAll(string.IsNullOrWhiteSpace);
            project.Creator ??= "";
            project.PackageName ??= "";
            project.License ??= PackageLicenses.Default;
            project.Description ??= "";
            project.Credits ??= "";
            project.Instructions ??= "";
            project.PromotionalLink ??= "";
            // D17-3: absent in projects saved before the reference check; an unknown value reads as VaM's default.
            project.StandardReferenceOption = ReferenceOptions.Normalize(project.StandardReferenceOption, ReferenceOptions.Latest);
            project.ScriptReferenceOption = ReferenceOptions.Normalize(project.ScriptReferenceOption, ReferenceOptions.Exact);
            project.ReferenceFixes ??= [];
            // D17-4: absent in projects saved before builds; a hand-edited file may hold nulls.
            project.Builds ??= [];
            project.Builds.RemoveAll(b => b is null);
            foreach (var build in project.Builds)
                build.Normalize();
            projects.Add(project);
        }

        return new PackageProjectLoad(
            projects.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Created).ToList(),
            problems);
    }

    /// <summary>Saves the project as its own file, stamping <see cref="PackageProject.Modified"/>.</summary>
    public void Save(PackageProject project, DateTimeOffset now)
    {
        if (!IsSafeId(project.Id))
            throw new ArgumentException("A project needs an id that is a plain file name.", nameof(project));
        project.Modified = now;
        project.SchemaVersion = PackageProject.CurrentSchemaVersion;
        DataFile.Save(PathOf(project.Id), project);
    }

    /// <summary>
    /// Sends the project's file and its .bak to the Recycle Bin. A project is the user's own data,
    /// so it is never deleted outright; without a Recycle Bin nothing happens and false is returned.
    /// </summary>
    public bool Delete(string id)
    {
        if (_recycleBin is null || !IsSafeId(id))
            return false;
        // The .bak first: if the main file then can't go, the project is still there as it was.
        foreach (var path in new[] { PathOf(id) + DataFile.BackupSuffix, PathOf(id) })
        {
            if (File.Exists(path))
                _recycleBin.Send(path);
        }
        return true;
    }

    /// <summary>The ids of the files in the folder: "&lt;id&gt;.json", or a "&lt;id&gt;.json.bak" whose file is gone.</summary>
    private IEnumerable<string> Ids()
    {
        var ids = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(Folder))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(Extension + DataFile.BackupSuffix, StringComparison.OrdinalIgnoreCase))
                name = name[..^DataFile.BackupSuffix.Length];
            if (!name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                continue;
            var id = name[..^Extension.Length];
            if (IsSafeId(id))
                ids.Add(id);
        }
        return ids;
    }

    private static bool IsSafeId(string id) =>
        !string.IsNullOrWhiteSpace(id) && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && id != "." && id != "..";
}
