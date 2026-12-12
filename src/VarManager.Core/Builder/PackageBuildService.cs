using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Pending;
using VarManager.Core.Shared;

namespace VarManager.Core.Builder;

/// <summary>The folders a build looks in for versions and stages into, from Settings.</summary>
public sealed record BuildLocations(string? AddonPackages, string? ArchiveRoot, string? Inbox = null, string? Keep = null, string? ToBeDeleted = null);

/// <summary>
/// What the app knows when a build starts, taken on the UI thread: the index's records and the files the
/// pending queue reads and writes (full paths), so the build can run off the UI thread.
/// </summary>
public sealed record BuildContext(IReadOnlyList<IndexRecord> Records, IReadOnlySet<string> PendingSources, IReadOnlySet<string> PendingDestinations)
{
    public static BuildContext Empty { get; } = new([], new HashSet<string>(), new HashSet<string>());
}

/// <summary>Where a build's package is now.</summary>
public static class BuildStates
{
    /// <summary>In AddonPackages, with the size it was built with.</summary>
    public const string Installed = "Installed";

    /// <summary>Waiting in Pending to be moved into AddonPackages.</summary>
    public const string Pending = "Pending";

    /// <summary>Neither: removed from Pending, or moved or deleted after it was installed.</summary>
    public const string Gone = "Gone";
}

/// <param name="State">One of <see cref="BuildStates"/>.</param>
/// <param name="Path">The package in AddonPackages when installed.</param>
public sealed record BuildStatus(string State, string? Path);

/// <summary>How an included file differs from the last build.</summary>
public static class BuildChangeKinds
{
    /// <summary>Its content changed (size, or the same size and date but another SHA-256).</summary>
    public const string Changed = "Changed";

    /// <summary>Included now, not in the last build.</summary>
    public const string Added = "Added";

    /// <summary>In the last build, not included now (taken out of the project).</summary>
    public const string Removed = "Removed";

    /// <summary>Put back out of the archive, then removed or renamed by the user, and still included (D17-6): the build asks.</summary>
    public const string RemovedAfterPutBack = "RemovedAfterPutBack";

    /// <summary>In the last build and still included, but found neither loose nor in the archive (D17-6): the build asks.</summary>
    public const string Missing = "Missing";
}

/// <param name="Kind">One of <see cref="BuildChangeKinds"/>.</param>
public sealed record BuildFileChange(string Path, string Kind);

/// <summary>
/// The Package Builder's build (D17-4), wired to the app: the next version, the build into the staging folder
/// (<c>VarManagerData\BuilderStaging</c>), and the pending entry that moves the verified package into
/// AddonPackages on Apply. Nothing reaches AddonPackages, Custom, Saves or the archive except through the queue.
/// </summary>
public sealed class PackageBuildService
{
    public const string FolderName = "BuilderStaging";
    public const string BuildAction = "Build package";

    private readonly PendingQueue _queue;
    private readonly Func<BuildLocations> _locations;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string, string> _hash;
    private readonly HashCache _hashes;

    /// <param name="dataFolder">VarManagerData; the staging folder is made inside it.</param>
    /// <param name="hash">SHA-256 of a file; tests count calls through it.</param>
    public PackageBuildService(string dataFolder, PendingQueue queue, Func<BuildLocations> locations, Func<DateTimeOffset>? now = null, Func<string, string>? hash = null)
    {
        StagingFolder = Path.Combine(dataFolder, FolderName);
        _queue = queue;
        _locations = locations;
        _now = now ?? (() => DateTimeOffset.Now);
        _hash = hash ?? FileHash.Sha256;
        _hashes = new HashCache(_hash);
        Archive = new LooseArchive(() => _locations().ArchiveRoot, _hashes);
    }

    public string StagingFolder { get; }

    public BuildLocations Locations => _locations();

    /// <summary>Finds the originals a cleanup moved to the archive (D17-6): still part of their project.</summary>
    public LooseArchive Archive { get; }

    /// <summary>The queue's files right now.</summary>
    public BuildContext Context(IEnumerable<IndexRecord> records)
    {
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in _queue.Entries.SelectMany(e => e.Steps))
        {
            sources.Add(step.Source);
            if (step.Destination is not null)
                destinations.Add(step.Destination);
        }
        return new BuildContext(records.ToList(), sources, destinations);
    }

    /// <summary>
    /// One above every version of the project's package that can be found (SPEC 12, "Version"): the index
    /// (AddonPackages, archive, inbox, Keep), the same folders on disk now, the To be deleted folder, the
    /// staging folder, the pending queue, and the project's own builds. Reads the disk; off the UI thread.
    /// </summary>
    public int NextVersion(PackageProject project, BuildContext context)
    {
        var creator = project.Creator;
        var package = project.PackageName;
        var id = creator + "." + package;
        var versions = new List<int>();
        versions.AddRange(context.Records.Where(r => string.Equals(r.PackageId, id, StringComparison.OrdinalIgnoreCase)).Select(r => r.Version).OfType<int>());
        var locations = _locations();
        versions.AddRange(PackageVersions.InFolder(locations.AddonPackages, creator, package, recurse: true));
        versions.AddRange(PackageVersions.InFolder(locations.ArchiveRoot, creator, package, recurse: true));
        versions.AddRange(PackageVersions.InFolder(locations.Keep, creator, package, recurse: true));
        versions.AddRange(PackageVersions.InFolder(locations.Inbox, creator, package, recurse: false));
        versions.AddRange(PackageVersions.InFolder(locations.ToBeDeleted, creator, package, recurse: true));
        versions.AddRange(PackageVersions.InFolder(StagingFolder, creator, package, recurse: false));
        versions.AddRange(context.PendingSources.Concat(context.PendingDestinations).Select(p => PackageVersions.VersionOf(p, id)).OfType<int>());
        if (project.LastBuildVersion is { } last)
            versions.Add(last);
        versions.AddRange(project.Builds.Select(b => b.Version));
        return PackageVersions.Next(versions);
    }

    /// <summary>
    /// Keeps an Apply waiting for a build: Apply moves the files a build reads, and the build changes what Pending holds.
    /// Take it before <see cref="Build"/> and dispose it after <see cref="Stage"/>, or when there is nothing to stage.
    /// Null when Pending is applying or another build runs (<see cref="Busy"/>).
    /// </summary>
    public IDisposable? TryHold() => _queue.TryHold();

    /// <summary>What to say when <see cref="TryHold"/> gives nothing.</summary>
    public const string Busy = "Pending is applying changes, or another build is running. Build again when it's done.";

    /// <summary>
    /// Builds the next version into the staging folder and verifies it (<see cref="PackageWriter"/>). Packages
    /// left in the staging folder that no pending entry uses any more are removed first (Var Manager's own
    /// files). An included file found neither loose nor in the archive stops it until it is in
    /// <paramref name="leaveOut"/> (D17-6). Off the UI thread; <see cref="Stage"/> then queues the move.
    /// </summary>
    /// <param name="hold">The caller's <see cref="TryHold"/>, kept until the build is staged; without it only the build itself is covered.</param>
    public BuildOutcome Build(PackageProject project, string vamRoot, BuildCatalogue catalogue, BuildContext context, bool allowProblems, CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? leaveOut = null, IReadOnlyCollection<string>? useArchived = null, IProgress<ArchiveProgress>? progress = null, IDisposable? hold = null)
    {
        if (string.IsNullOrEmpty(_locations().AddonPackages))
            return BuildOutcome.Fail("Set the VaM folder in Settings first: the package goes into its AddonPackages.");
        // Apply moves the files a build reads, so the two never run together (D17-6): an Apply waits for the build.
        using var own = hold is null ? TryHold() : null;
        if (hold is null && own is null)
            return BuildOutcome.Fail(Busy);
        SweepStaging(context);
        var version = NextVersion(project, context);
        return PackageWriter.Build(new BuildRequest
        {
            Project = project,
            VamRoot = vamRoot,
            Version = version,
            OutputFolder = StagingFolder,
            Catalogue = catalogue,
            Now = _now(),
            AllowProblems = allowProblems,
            Archive = Archive,
            LeaveOut = leaveOut ?? [],
            UseArchived = useArchived ?? [],
            Progress = progress,
        }, cancellationToken);
    }

    /// <summary>
    /// Queues the built package's move from the staging folder into the top of AddonPackages and records the
    /// build with the project (the caller saves it). Never over a package that is there or queued to be there.
    /// Null when staged, else why not. On the UI thread.
    /// </summary>
    public string? Stage(PackageProject project, BuildOutcome outcome)
    {
        if (!outcome.Built)
            return outcome.Error ?? "Nothing was built.";
        var addon = _locations().AddonPackages;
        if (string.IsNullOrEmpty(addon))
            return "Set the VaM folder in Settings first: the package goes into its AddonPackages.";
        var record = outcome.Record!;
        var destination = Path.GetFullPath(Path.Combine(addon, record.FileName));
        if (File.Exists(destination))
            return $"{record.FileName} is already in AddonPackages. A package is never overwritten; build again for the next version.";
        if (_queue.Entries.SelectMany(e => e.Steps).Any(s => string.Equals(s.Destination, destination, StringComparison.OrdinalIgnoreCase)))
            return $"Pending already puts a {record.FileName} into AddonPackages.";

        var warnings = new List<string>(outcome.Warnings);
        if (record.ReferenceIssues.Count > 0)
            warnings.Add(record.ReferenceIssues.Count == 1
                ? "Built with 1 reference problem left (recorded in its meta.json)."
                : $"Built with {record.ReferenceIssues.Count} reference problems left (recorded in its meta.json).");
        _queue.Stage(BuildAction, $"Build {Path.GetFileNameWithoutExtension(record.FileName)}", [PendingStep.Move(outcome.OutputPath!, destination)], warnings);
        // A move keeps the file's size and date, so the installed check needn't hash it again.
        var staged = new FileInfo(outcome.OutputPath!);
        if (staged.Exists && !string.IsNullOrEmpty(record.Sha256))
            _hashes.Remember(destination, staged.Length, staged.LastWriteTimeUtc, record.Sha256);
        project.Builds.Add(record);
        project.TrimBuilds();
        project.LastBuildVersion = record.Version;
        project.LastBuilt = record.Built;
        return null;
    }

    /// <summary>
    /// Takes over what an Apply did for the projects (D17-6): a build that reached AddonPackages makes its answers
    /// count, a file copied back out of the archive (put back, or the undo of a cleanup) is marked as put back, and one
    /// that went into the archive again loses the mark. Returns the projects that changed, for the caller to save.
    /// </summary>
    public IReadOnlyList<PackageProject> Applied(IEnumerable<PackageProject> projects, QueueRunReport report, string? vamRoot)
    {
        if (report.DryRun)
            return [];
        var archive = _locations().ArchiveRoot;
        bool InArchive(string? path) => path is not null && !string.IsNullOrEmpty(archive) && PathRules.IsSameOrInside(path, archive);
        var steps = report.Entries.SelectMany(e => e.Entry.Steps.Zip(e.Steps)).Where(s => s.Second.Outcome == FileOpOutcome.Done).ToList();
        var changed = new List<PackageProject>();
        foreach (var project in projects)
        {
            var any = false;
            HashSet<string>? recorded = null;
            foreach (var (step, done) in steps)
            {
                if (step.Kind == PendingStepKind.Move && PathRules.IsSameOrInside(step.Source, StagingFolder))
                {
                    var name = Path.GetFileName(step.Source);
                    foreach (var build in project.Builds.Where(b => string.Equals(b.FileName, name, StringComparison.OrdinalIgnoreCase) && IsSamePackage(b, done)))
                        any |= MarkApplied(project, build);
                }
                else if (step.Kind == PendingStepKind.Copy && InArchive(step.Source) && LoosePath(step.Destination, vamRoot) is { } back)
                {
                    recorded ??= project.RecordedFiles().Select(f => f.File.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (recorded.TryGetValue(back, out var path))
                        any |= ProjectFiles.SetPutBack(project, path, true);
                }
                else if ((step.Kind == PendingStepKind.Move && InArchive(step.Destination) || step.Kind == PendingStepKind.Delete && InArchive(step.ArchiveCopy))
                    && LoosePath(step.Source, vamRoot) is { } archived)
                {
                    any |= ProjectFiles.SetPutBack(project, archived, false);
                }
            }
            if (any)
                changed.Add(project);
        }
        return changed;
    }

    /// <summary>
    /// Whether the package an Apply moved is this build: another project with the same Creator.Package can have built a
    /// file of that name too. A build or a move without a recorded SHA-256 counts by its name.
    /// </summary>
    private static bool IsSamePackage(PackageBuildRecord build, FileOpResult moved) =>
        string.IsNullOrEmpty(build.Sha256) || string.IsNullOrEmpty(moved.Sha256) || string.Equals(build.Sha256, moved.Sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The build is in AddonPackages: what the user answered when it was built counts from now on. False when that was
    /// known already.
    /// </summary>
    public static bool MarkApplied(PackageProject project, PackageBuildRecord build)
    {
        if (build.Applied)
            return false;
        build.Applied = true;
        foreach (var path in build.FromArchive ?? [])
            ProjectFiles.SetPutBack(project, path, false);
        return true;
    }

    /// <summary>The path relative to the VaM folder when it is under Custom or Saves; else null.</summary>
    private static string? LoosePath(string? full, string? vamRoot)
    {
        if (full is null || string.IsNullOrEmpty(vamRoot) || !PathRules.IsSameOrInside(full, vamRoot))
            return null;
        var relative = ProjectFiles.ToRelative(vamRoot, full);
        return ProjectFiles.IsAllowed(relative) ? relative : null;
    }

    /// <summary>
    /// Where the build's package is: in AddonPackages (same size and SHA-256 as built; each file is hashed once,
    /// then remembered by size and date), waiting in Pending, or neither.
    /// </summary>
    public BuildStatus StatusOf(PackageBuildRecord record, BuildContext context)
    {
        var addon = _locations().AddonPackages;
        if (!string.IsNullOrEmpty(addon))
        {
            var top = Path.Combine(addon, record.FileName);
            if (IsBuilt(top, record))
                return new BuildStatus(BuildStates.Installed, top);
            // Moved into a subfolder of AddonPackages since.
            var name = Path.GetFileNameWithoutExtension(record.FileName);
            var moved = context.Records.FirstOrDefault(r => r.Location == PackageLocation.AddonPackages && r.Size == record.Size
                && string.Equals(r.FullName, name, StringComparison.OrdinalIgnoreCase) && IsBuilt(r.Path, record));
            if (moved is not null)
                return new BuildStatus(BuildStates.Installed, moved.Path);
        }
        var staged = Path.GetFullPath(Path.Combine(StagingFolder, record.FileName));
        return context.PendingSources.Contains(staged) ? new BuildStatus(BuildStates.Pending, null) : new BuildStatus(BuildStates.Gone, null);
    }

    /// <summary>Whether <paramref name="path"/> is the package the build wrote: same size, and same SHA-256 when recorded.</summary>
    private bool IsBuilt(string path, PackageBuildRecord record)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != record.Size)
                return false;
            return string.IsNullOrEmpty(record.Sha256) || string.Equals(_hashes.GetSha256(path), record.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The build "changed since the last build" compares with: the newest build that is in AddonPackages or
    /// waiting in Pending, so a build that never got installed (removed from Pending) doesn't hide changes since
    /// the one that is; the last build when none is. Only builds that kept their file list count. Reads the disk.
    /// </summary>
    public PackageBuildRecord? Baseline(PackageProject project, BuildContext context)
    {
        for (var i = project.Builds.Count - 1; i >= 0; i--)
        {
            var build = project.Builds[i];
            if (!build.Trimmed && StatusOf(build, context).State != BuildStates.Gone)
                return build;
        }
        return project.LastBuild;
    }

    /// <summary>
    /// The included files that differ from the last build (D17-4): added, removed, or changed. Size first; a file
    /// with the same size and date counts as unchanged; one with the same size and another date is hashed and
    /// compared with the SHA-256 recorded at build time. Reads the disk; off the UI thread.
    /// </summary>
    public IReadOnlyList<BuildFileChange> Changes(PackageProject project, string vamRoot, CancellationToken cancellationToken = default) =>
        project.LastBuild is { } last ? Changes(project, last, vamRoot, cancellationToken) : [];

    /// <summary>The included files that differ from <paramref name="baseline"/> (see <see cref="Baseline"/>).</summary>
    public IReadOnlyList<BuildFileChange> Changes(PackageProject project, PackageBuildRecord baseline, string vamRoot, CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        Compare(baseline, project, vamRoot, _hashes.GetSha256, cancellationToken, Archive, progress);

    /// <inheritdoc cref="Changes"/>
    public static IReadOnlyList<BuildFileChange> Compare(PackageBuildRecord last, PackageProject project, string vamRoot, Func<string, string> hash, CancellationToken cancellationToken = default,
        LooseArchive? archive = null, IProgress<ArchiveProgress>? progress = null)
    {
        var resolved = ProjectFiles.Resolve(project, vamRoot, archive, cancellationToken, progress: progress);
        var now = resolved.Files.Where(PackageWriter.IsPackaged).ToList();
        var built = new Dictionary<string, BuiltFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in last.Files)
            built.TryAdd(file.Path, file);
        var changes = new List<BuildFileChange>();
        foreach (var path in now)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!built.Remove(path, out var before))
            {
                changes.Add(new BuildFileChange(path, BuildChangeKinds.Added));
                continue;
            }
            if (resolved.Archived.TryGetValue(path, out var archived))
            {
                // Cleaned up, not removed: the archived copy is what a build reads, and its hash is verified.
                if (!string.Equals(archived.Recorded.Sha256, before.Sha256, StringComparison.OrdinalIgnoreCase))
                    changes.Add(new BuildFileChange(path, BuildChangeKinds.Changed));
                continue;
            }
            try
            {
                var info = new FileInfo(ProjectFiles.ToFull(vamRoot, path));
                if (info.Length != before.Size)
                    changes.Add(new BuildFileChange(path, BuildChangeKinds.Changed));
                else if (info.LastWriteTimeUtc != before.ModifiedUtc && !string.Equals(hash(info.FullName), before.Sha256, StringComparison.OrdinalIgnoreCase))
                    changes.Add(new BuildFileChange(path, BuildChangeKinds.Changed));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                changes.Add(new BuildFileChange(path, BuildChangeKinds.Changed));
            }
        }
        var missing = resolved.Missing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        changes.AddRange(built.Keys.Order(StringComparer.OrdinalIgnoreCase)
            .Select(p => new BuildFileChange(p, resolved.Removed.ContainsKey(p) ? BuildChangeKinds.RemovedAfterPutBack
                : missing.Contains(p) ? BuildChangeKinds.Missing : BuildChangeKinds.Removed)));
        return changes;
    }

    /// <summary>Plans archiving the build's loose originals (<see cref="LooseCleanup.Plan"/>). Off the UI thread.</summary>
    public LooseCleanupPlan PlanCleanup(PackageProject project, PackageBuildRecord record, string packagePath, string vamRoot, CancellationToken cancellationToken = default)
    {
        var archive = _locations().ArchiveRoot;
        if (string.IsNullOrEmpty(archive))
            return LooseCleanupPlan.Fail(record.FileName, "Choose an archive folder in Settings first: the loose originals are moved there.");
        return LooseCleanup.Plan(record, LooseCleanup.CreatorOf(record) ?? project.Creator, packagePath, vamRoot, archive, _hashes.GetSha256, cancellationToken, Archive, project);
    }

    /// <summary>Stages the cleanup (<see cref="LooseCleanup.Stage"/>); on the UI thread.</summary>
    public int StageCleanup(LooseCleanupPlan plan, bool includeRewritten) => LooseCleanup.Stage(_queue, plan, includeRewritten);

    /// <summary>Stages copying archived originals back into the VaM folder (<see cref="LoosePutBack"/>); on the UI thread.</summary>
    public int StagePutBack(PackageProject project, IEnumerable<ArchivedOriginal> files, string vamRoot) => LoosePutBack.Stage(_queue, project, files, vamRoot);

    /// <summary>Removes packages (and unfinished temp files) from the staging folder that no pending entry reads.</summary>
    private void SweepStaging(BuildContext context)
    {
        if (!Directory.Exists(StagingFolder))
            return;
        foreach (var file in Directory.EnumerateFiles(StagingFolder))
        {
            var isPackage = file.EndsWith(PackageName.Extension, StringComparison.OrdinalIgnoreCase);
            var isTemp = file.EndsWith(PackageWriter.TempSuffix, StringComparison.OrdinalIgnoreCase);
            if (!isPackage && !isTemp || context.PendingSources.Contains(Path.GetFullPath(file)))
                continue;
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Tried again at the next build.
            }
        }
    }
}
