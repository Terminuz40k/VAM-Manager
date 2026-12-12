using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Shared;

namespace VarManager.Core.Builder;

/// <summary>
/// One build of a project (D17-4), kept with the project: the package written, its SHA-256, the meta.json text
/// and every file it holds, each with the source's size, modified time and SHA-256 at build time and the
/// SHA-256 of the copy in the package (they differ for a file whose references were rewritten).
/// </summary>
public sealed class PackageBuildRecord
{
    public int Version { get; set; }

    public DateTimeOffset Built { get; set; }

    /// <summary>"Creator.Package.N.var".</summary>
    public string FileName { get; set; } = "";

    /// <summary>SHA-256 of the package as written and verified.</summary>
    public string Sha256 { get; set; } = "";

    public long Size { get; set; }

    /// <summary>The meta.json written into the package, as text.</summary>
    public string MetaJson { get; set; } = "";

    /// <summary>The files in the package, relative to the VaM folder (meta.json not counted).</summary>
    public List<BuiltFile> Files { get; set; } = [];

    /// <summary>The reference issues written to meta.json (the user built with problems left), as "reference: issue".</summary>
    public List<string> ReferenceIssues { get; set; } = [];

    /// <summary>The licence warnings shown at build time.</summary>
    public List<string> Warnings { get; set; } = [];

    /// <summary>
    /// Included files and folders that were found nowhere, which the user agreed to build without (D17-6).
    /// Null, and left out of the file, when there were none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LeftOut { get; set; }

    /// <summary>
    /// Files put back and then removed whose archived copy the user chose to build with (D17-6). Once the build is
    /// applied they count as kept in the archive again (<see cref="PackageProject.PutBack"/>). Null when there were none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? FromArchive { get; set; }

    /// <summary>
    /// The package reached AddonPackages (D17-6): only then do the answers above count for later builds. Left out of
    /// the file when false, as in builds recorded before D17-6, which hold no answers.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Applied { get; set; }

    /// <summary>
    /// An older build whose file list, meta.json and messages were dropped to keep the project small
    /// (<see cref="PackageProject.FullBuilds"/>): only its version, date, file name, size and SHA-256 are kept.
    /// Left out of the file when false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Trimmed { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>
    /// Drops the file list, meta.json and messages; keeps version, date, file name, size, SHA-256 and
    /// <see cref="LeftOut"/>, and the files no newer build lists (D17-6).
    /// </summary>
    /// <param name="newer">The paths newer builds list.</param>
    public void Trim(IReadOnlySet<string> newer)
    {
        // A new list: a look running in the background may still read the old one.
        Files = Files.Where(f => !newer.Contains(f.Path)).ToList();
        MetaJson = "";
        ReferenceIssues = [];
        Warnings = [];
        Trimmed = true;
    }

    /// <summary>Fills what a hand-edited file left null.</summary>
    public void Normalize()
    {
        FileName ??= "";
        Sha256 ??= "";
        MetaJson ??= "";
        Files ??= [];
        Files.RemoveAll(f => f is null || string.IsNullOrWhiteSpace(f.Path));
        foreach (var file in Files)
        {
            file.Sha256 ??= "";
            file.PackagedSha256 ??= "";
        }
        ReferenceIssues ??= [];
        Warnings ??= [];
        LeftOut?.RemoveAll(string.IsNullOrWhiteSpace);
        FromArchive?.RemoveAll(string.IsNullOrWhiteSpace);
    }
}

/// <summary>One file a build put in the package.</summary>
public sealed class BuiltFile
{
    /// <summary>Relative to the VaM folder, forward slashes, as on disk; also the entry name in the package.</summary>
    public string Path { get; set; } = "";

    /// <summary>The source file's size at build time.</summary>
    public long Size { get; set; }

    /// <summary>The source file's modified time (UTC) at build time.</summary>
    public DateTime ModifiedUtc { get; set; }

    /// <summary>SHA-256 of the source file at build time.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>SHA-256 of the copy in the package: the same as <see cref="Sha256"/> unless its references were rewritten.</summary>
    public string PackagedSha256 { get; set; } = "";

    [JsonIgnore]
    public bool Rewritten => !string.Equals(Sha256, PackagedSha256, StringComparison.OrdinalIgnoreCase);

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// The next version of a package (D17-4, SPEC 12 "Version"): one above every version of Creator.Package that
/// can be found, so a build never takes a version that exists anywhere.
/// </summary>
public static class PackageVersions
{
    /// <summary>The version of "Creator.Package.N.var" when its id is <paramref name="packageId"/> (case-insensitive); null otherwise.</summary>
    public static int? VersionOf(string fileName, string packageId) =>
        PackageName.TryParseFileName(System.IO.Path.GetFileName(fileName), out var name, out _)
        && string.Equals(name.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            ? name.Version
            : null;

    /// <summary>1 above the highest version given, or 1.</summary>
    public static int Next(IEnumerable<int> versions) => versions.DefaultIfEmpty(0).Max() + 1;

    /// <summary>The versions of the package among the .var files in <paramref name="folder"/>; none when it isn't there.</summary>
    public static IEnumerable<int> InFolder(string? folder, string creator, string package, bool recurse)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return [];
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            IgnoreInaccessible = true,
            MatchType = MatchType.Simple,
            MaxRecursionDepth = Index.LibraryScanner.MaxDepth,
        };
        var id = creator + "." + package;
        try
        {
            return Directory.EnumerateFiles(folder, id + ".*" + PackageName.Extension, options)
                .Select(f => VersionOf(f, id))
                .OfType<int>()
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>What <see cref="PackageWriter.Build"/> was asked to build.</summary>
public sealed class BuildRequest
{
    public required PackageProject Project { get; init; }

    public required string VamRoot { get; init; }

    public required int Version { get; init; }

    /// <summary>Where the package is written: the staging folder in VarManagerData, never AddonPackages.</summary>
    public required string OutputFolder { get; init; }

    public BuildCatalogue Catalogue { get; init; } = BuildCatalogue.Empty;

    public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;

    /// <summary>The user confirmed building with the problems the check found.</summary>
    public bool AllowProblems { get; init; }

    /// <summary>Where cleaned-up originals are found (D17-6); without it only loose files are.</summary>
    public LooseArchive? Archive { get; init; }

    /// <summary>The missing files and folders the user agreed to build without (D17-6); any other missing one stops the build.</summary>
    public IReadOnlyCollection<string> LeaveOut { get; init; } = [];

    /// <summary>The files put back and then removed whose archived copy the user chose to use (D17-6).</summary>
    public IReadOnlyCollection<string> UseArchived { get; init; } = [];

    /// <summary>Told how far checking the archived files is (D17-6), only while files are hashed.</summary>
    public IProgress<ArchiveProgress>? Progress { get; init; }

    /// <summary>For tests: runs on the written temp file before it is verified.</summary>
    public Action<string>? AfterWrite { get; init; }
}

/// <summary>An included file or folder that a build would have to leave out (D17-6).</summary>
/// <param name="Reason">Why, in words: "not in Custom or Saves, and no copy of it is in the archive".</param>
/// <param name="InArchive">It was put back and then removed, and the archive holds its verified copy: the build can use that.</param>
public sealed record MissingFile(string Path, string Reason, bool InArchive = false);

/// <summary>What a build did: written and verified, stopped for the user to confirm problems, or failed.</summary>
public sealed class BuildOutcome
{
    /// <summary>Why nothing was built; null when it was built or needs confirming.</summary>
    public string? Error { get; init; }

    /// <summary>The check found problems (broken references, missing packages, unreadable files); nothing was written.</summary>
    public IReadOnlyList<BuildIssue> Problems { get; init; } = [];

    /// <summary>The user has to decide first: about <see cref="Missing"/> when there are any, else about <see cref="Problems"/>.</summary>
    public bool NeedsConfirmation { get; init; }

    /// <summary>Included files and folders found neither loose nor in the archive (D17-6); nothing was written.</summary>
    public IReadOnlyList<MissingFile> Missing { get; init; } = [];

    /// <summary>The package in the output folder, verified; null when nothing was built.</summary>
    public string? OutputPath { get; init; }

    public PackageBuildRecord? Record { get; init; }

    /// <summary>Licence warnings, as VaM gives them before it zips; they don't stop a build.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>What to know about the package, not a problem to confirm: links to archived files taken out of the project (D17-6).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public bool Built => OutputPath is not null && Record is not null;

    public static BuildOutcome Fail(string error) => new() { Error = error };
}

/// <summary>
/// Writes a project's package (D17-4): the files resolved now, the .json, .vap and .vaj whose references
/// <see cref="BuildRewriter"/> changes written with the rewrite and every other file byte for byte, and a
/// meta.json in VaM's format (SPEC 12). The zip goes to a temp file in the output folder, is verified (it
/// opens, meta.json parses and names the package, every entry has the SHA-256 written) and only then gets
/// its final name, never over an existing file. Nothing in Custom, Saves or AddonPackages is written:
/// the package reaches AddonPackages through the pending queue (<see cref="PackageBuildService"/>).
/// </summary>
public static class PackageWriter
{
    /// <summary>
    /// The VaM version written as meta.json's programVersion: "1.22.0.8", what VaM 1.22's own Package Builder
    /// writes (the newest of the user's builder samples, D17-1/D17-4), whose rules the builder follows.
    /// </summary>
    public const string ProgramVersion = "1.22.0.8";

    public const string MetaFileName = "meta.json";

    public const string TempSuffix = ".building";

    /// <summary>Extensions VaM stores without compression (deflate level 0); everything else gets level 9.</summary>
    public static readonly IReadOnlyList<string> StoredExtensions =
        ["mp3", "ogg", "wav", "jpg", "jpeg", "png", "gif", "tif", "tiff", "avi", "mp4", "assetbundle", "scene", "vac", "zip"];

    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 512 };

    private static readonly DateTime ZipMin = new(1980, 1, 2);
    private static readonly DateTime ZipMax = new(2107, 12, 30);

    /// <summary>Whether an included file goes into the package: under Custom or Saves, and not a .fav (VaM leaves those out).</summary>
    public static bool IsPackaged(string relative) =>
        ProjectFiles.IsAllowed(relative) && !relative.EndsWith(".fav", StringComparison.OrdinalIgnoreCase);

    public static BuildOutcome Build(BuildRequest request, CancellationToken cancellationToken = default)
    {
        var project = request.Project;
        if (PackageNameRules.Check(project.Creator, "creator") is { } creatorError)
            return BuildOutcome.Fail(creatorError);
        if (PackageNameRules.Check(project.PackageName, "package name") is { } nameError)
            return BuildOutcome.Fail(nameError);
        if (project.License == "PC EA")
            return BuildOutcome.Fail("PC EA needs an end date and a licence that follows it, which the Package Builder doesn't offer yet. Choose another licence.");
        if (request.Version < 1)
            return BuildOutcome.Fail("The version must be 1 or higher.");

        var root = request.VamRoot;
        var resolved = ProjectFiles.Resolve(project, root, request.Archive, cancellationToken, request.UseArchived, request.Progress);
        var files = resolved.Files.Where(IsPackaged).ToList();
        // A .fav is never packaged, so a missing one isn't left out of anything.
        var missing = resolved.Missing.Where(IsPackaged).ToList();
        var agreed = new HashSet<string>(request.LeaveOut, StringComparer.OrdinalIgnoreCase);
        // With no file left there is nothing to ask, unless an archived copy can still be chosen.
        if (files.Count == 0 && !missing.Any(m => resolved.Removed.ContainsKey(m) && !agreed.Contains(m)))
            return BuildOutcome.Fail(missing.Count == 0
                ? "The project holds no files to build."
                : $"Nothing to build: none of the project's files were found in Custom, Saves or the archive ({string.Join(", ", missing.Take(3))}{(missing.Count > 3 ? "…" : "")}).");
        if (missing.Any(m => !agreed.Contains(m)))
            return new BuildOutcome { NeedsConfirmation = true, Missing = missing.Select(m => new MissingFile(m, resolved.Reason(m), resolved.Removed.ContainsKey(m))).ToList() };

        // The files the rewrite reads, read once: the text it rewrites is the text whose hash is recorded.
        var read = new Dictionary<string, (byte[] Bytes, long Size, DateTime Modified)>(StringComparer.Ordinal);
        foreach (var file in files.Where(f => BuildRewriter.IsRewritten(f) || f.EndsWith(".vam", StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var full = resolved.FullPath(root, file);
                var info = new FileInfo(full);
                var bytes = File.ReadAllBytes(full);
                if (resolved.Archived.TryGetValue(file, out var archived)
                    && !string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), archived.Recorded.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    request.Archive?.Forget(full);
                    return BuildOutcome.Fail(ArchivedChanged(file));
                }
                read[file] = (bytes, info.Length, info.LastWriteTimeUtc);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return BuildOutcome.Fail($"{file} couldn't be read: {ex.Message}");
            }
        }

        var check = BuildRewriter.Check(new BuildInput
        {
            Creator = project.Creator,
            PackageName = project.PackageName,
            Files = files,
            ReadText = relative => read.TryGetValue(relative, out var r) ? BuildText.Decode(r.Bytes) : null,
            Disk = new ProjectDisk(root, resolved.Kept),
            Catalogue = request.Catalogue,
            StandardOption = ReferenceOptions.Normalize(project.StandardReferenceOption, ReferenceOptions.Latest),
            ScriptOption = ReferenceOptions.Normalize(project.ScriptReferenceOption, ReferenceOptions.Exact),
            Fixes = project.ReferenceFixes.Where(f => f.Key is not null && !string.IsNullOrEmpty(f.Value))
                .ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal),
        }, cancellationToken);

        var problems = Problems(check);
        if (problems.Count > 0 && !request.AllowProblems)
            return new BuildOutcome { NeedsConfirmation = true, Problems = problems };

        var warnings = LicenceWarnings(project.License, check.Dependencies);
        var issues = MetaIssues(check);
        var meta = MetaJson(project, files, resolved, check.Dependencies, request.Catalogue, issues);

        var name = $"{project.Creator}.{project.PackageName}.{request.Version}{PackageName.Extension}";
        Directory.CreateDirectory(request.OutputFolder);
        var final = Path.Combine(request.OutputFolder, name);
        if (File.Exists(final))
            return BuildOutcome.Fail($"{name} is already in the build folder. Files are never overwritten.");
        var temp = final + TempSuffix;

        var record = new PackageBuildRecord
        {
            Version = request.Version,
            Built = request.Now,
            FileName = name,
            MetaJson = meta,
            ReferenceIssues = issues.Select(i => $"{i.Reference}: {i.Issue}").ToList(),
            Warnings = [.. warnings],
            LeftOut = missing.Count == 0 ? null : missing,
        };
        var chosen = request.UseArchived.Where(resolved.Archived.ContainsKey).ToList();
        record.FromArchive = chosen.Count == 0 ? null : chosen;
        var rewritten = check.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        try
        {
            WriteZip(temp, root, files, resolved, read, rewritten, meta, request.Now, record, cancellationToken);
            // What was written from the archive is the file the project's build recorded, byte for byte.
            foreach (var file in record.Files)
            {
                if (resolved.Archived.TryGetValue(file.Path, out var archived) && !string.Equals(file.Sha256, archived.Recorded.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    request.Archive?.Forget(archived.FullPath);
                    return BuildOutcome.Fail(ArchivedChanged(file.Path));
                }
            }
            request.AfterWrite?.Invoke(temp);
            var expected = record.Files.ToDictionary(f => f.Path, f => f.PackagedSha256, StringComparer.Ordinal);
            if (Verify(temp, project.Creator, project.PackageName, expected) is { } problem)
                return BuildOutcome.Fail($"The package didn't pass verification, so it wasn't kept: {problem}");
            File.Move(temp, final, overwrite: false);
            record.Size = new FileInfo(final).Length;
            record.Sha256 = VarManager.Core.Files.FileHash.Sha256(final);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return BuildOutcome.Fail($"The package couldn't be written: {ex.Message}");
        }
        finally
        {
            TryDelete(temp);
        }

        return new BuildOutcome { OutputPath = final, Record = record, Warnings = warnings, Problems = problems, Notes = Notes(check) };
    }

    /// <summary>Links to files a cleanup archived that aren't in the project any more: the package doesn't hold them.</summary>
    private static IReadOnlyList<string> Notes(BuildCheck check)
    {
        var files = check.Issues.Where(i => i is { Kind: BuildIssueKinds.NotIncluded, IsArchived: true, File: not null })
            .Select(i => i.File!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return files.Count switch
        {
            0 => [],
            1 => [$"It links to {files[0]}, which is kept in the archive but isn't in this project. Check before building can add it."],
            _ => [$"It links to {files.Count:N0} files that are kept in the archive but aren't in this project ({string.Join(", ", files.Take(3))}{(files.Count > 3 ? "…" : "")}). Check before building can add them."],
        };
    }

    private static string ArchivedChanged(string file) =>
        $"The archived copy of {file} isn't the file the last build read, so it wasn't used. Build again to choose what to do about it.";

    /// <summary>The check's problems: broken references, missing packages and files that couldn't be read.</summary>
    public static IReadOnlyList<BuildIssue> Problems(BuildCheck check) =>
        check.Issues.Where(i => i.IsBroken || i.Kind == BuildIssueKinds.Unreadable).ToList();

    /// <summary>
    /// Null when the zip at <paramref name="path"/> opens, its meta.json parses and names the package, and (when
    /// given) it holds exactly the expected entries with the expected SHA-256; otherwise what is wrong.
    /// </summary>
    public static string? Verify(string path, string creator, string package, IReadOnlyDictionary<string, string>? expected = null)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var meta = zip.GetEntry(MetaFileName);
            if (meta is null)
                return "it has no meta.json.";
            using (var stream = meta.Open())
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                using var document = JsonDocument.Parse(BuildText.Decode(memory.ToArray()), Lenient);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return "its meta.json isn't a JSON object.";
                if (Text(root, "creatorName") != creator || Text(root, "packageName") != package)
                    return "its meta.json names another package.";
            }
            if (expected is null)
                return null;
            var seen = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName == MetaFileName)
                    continue;
                if (!expected.TryGetValue(entry.FullName, out var sha))
                    return $"it holds {entry.FullName}, which wasn't written.";
                using var stream = entry.Open();
                if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), sha, StringComparison.OrdinalIgnoreCase))
                    return $"{entry.FullName} doesn't match what was written (SHA-256).";
                seen++;
            }
            return seen == expected.Count ? null : $"{expected.Count - seen} files are missing from it.";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
        {
            return $"it couldn't be read: {ex.Message}";
        }
    }

    private static void WriteZip(
        string temp, string root, IReadOnlyList<string> files, ResolvedProject resolved,
        Dictionary<string, (byte[] Bytes, long Size, DateTime Modified)> read,
        Dictionary<string, RewrittenFile> rewritten, string meta, DateTimeOffset now,
        PackageBuildRecord record, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8);

        var metaEntry = zip.CreateEntry(MetaFileName, CompressionLevel.SmallestSize);
        metaEntry.LastWriteTime = ZipTime(now.LocalDateTime);
        using (var output = metaEntry.Open())
            output.Write(BuildText.Encode(meta));

        var buffer = new byte[1 << 16];
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var full = resolved.FullPath(root, file);
            var entry = zip.CreateEntry(file, IsStored(file) ? CompressionLevel.NoCompression : CompressionLevel.SmallestSize);
            var built = new BuiltFile { Path = file };
            if (read.TryGetValue(file, out var r))
            {
                // Read before the check: written rewritten when the rewrite changed it, else as it is.
                built.Size = r.Size;
                built.ModifiedUtc = r.Modified;
                built.Sha256 = Convert.ToHexStringLower(SHA256.HashData(r.Bytes));
                var bytes = rewritten.TryGetValue(file, out var text) && text.Changed ? BuildText.Encode(text.Text) : r.Bytes;
                built.PackagedSha256 = ReferenceEquals(bytes, r.Bytes) ? built.Sha256 : Convert.ToHexStringLower(SHA256.HashData(bytes));
                entry.LastWriteTime = ZipTime(r.Modified.ToLocalTime());
                using var output = entry.Open();
                output.Write(bytes);
            }
            else
            {
                var info = new FileInfo(full);
                built.ModifiedUtc = info.LastWriteTimeUtc;
                entry.LastWriteTime = ZipTime(info.LastWriteTime);
                using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                using var output = entry.Open();
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long size = 0;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.AppendData(buffer, 0, n);
                    output.Write(buffer, 0, n);
                    size += n;
                }
                built.Size = size;
                built.Sha256 = built.PackagedSha256 = Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            record.Files.Add(built);
        }
    }

    private static bool IsStored(string file)
    {
        var ext = Path.GetExtension(file);
        return ext.Length > 1 && StoredExtensions.Contains(ext[1..], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A zip entry's date must lie in 1980–2107.</summary>
    private static DateTimeOffset ZipTime(DateTime local) =>
        new(local < ZipMin ? ZipMin : local > ZipMax ? ZipMax : local);

    /// <summary>
    /// VaM's warnings before it zips (SPEC 12): a dependency that is paid content, early access or questionable,
    /// and a paid package that depends on a non-commercial one.
    /// </summary>
    public static IReadOnlyList<string> LicenceWarnings(string license, IEnumerable<BuildDependency> dependencies)
    {
        var warnings = new List<string>();
        var paid = license is "PC" or "PC EA";
        foreach (var dependency in dependencies)
        {
            switch (dependency.License)
            {
                case "PC":
                    warnings.Add($"{dependency.Key} is paid content (PC): people need to buy it to use this package.");
                    break;
                case "PC EA":
                    warnings.Add($"{dependency.Key} is paid early access content (PC EA): people need to buy it to use this package.");
                    break;
                case "Questionable":
                    warnings.Add($"{dependency.Key} has a questionable licence: it shouldn't be shared.");
                    break;
            }
            if (paid && dependency.License.Contains("NC", StringComparison.Ordinal))
                warnings.Add($"{dependency.Key} is non-commercial ({dependency.License}), but this package is paid content ({license}).");
        }
        return warnings;
    }

    /// <summary>The issues meta.json records, in VaM's words; a case mismatch is what VaM would record for it.</summary>
    private static List<(string Reference, string Issue)> MetaIssues(BuildCheck check)
    {
        var list = new List<(string, string)>();
        foreach (var issue in check.Issues)
        {
            var text = issue.Kind switch
            {
                BuildIssueKinds.Unreadable => null,
                BuildIssueKinds.CaseMismatch => BuildRewriter.FixableLocal,
                _ => issue.Message,
            };
            if (text is not null && !list.Contains((issue.Reference, text)))
                list.Add((issue.Reference, text));
        }
        return list;
    }

    /// <summary>meta.json, in VaM's layout and field order (SPEC 12, "meta.json").</summary>
    public static string MetaJson(
        PackageProject project, IReadOnlyList<string> files, ResolvedProject resolved, IReadOnlyList<BuildDependency> dependencies,
        BuildCatalogue catalogue, IReadOnlyList<(string Reference, string Issue)> issues)
    {
        var root = new VamJson.Obj
        {
            { "licenseType", project.License },
            { "creatorName", project.Creator },
            { "packageName", project.PackageName },
            { "standardReferenceVersionOption", ReferenceOptions.Normalize(project.StandardReferenceOption, ReferenceOptions.Latest) },
            { "scriptReferenceVersionOption", ReferenceOptions.Normalize(project.ScriptReferenceOption, ReferenceOptions.Exact) },
            { "description", project.Description },
            { "credits", project.Credits },
            { "instructions", project.Instructions },
            { "promotionalLink", project.PromotionalLink },
            { "programVersion", ProgramVersion },
            { "contentList", new VamJson.Arr(ContentList(project, files, resolved)) },
        };
        var deps = new VamJson.Obj();
        foreach (var dependency in dependencies)
            deps.Add(dependency.Key, DependencyNode(dependency, catalogue));
        root.Add("dependencies", deps);
        root.Add("customOptions", new VamJson.Obj { { "preloadMorphs", "false" } });
        root.Add("hadReferenceIssues", issues.Count > 0 ? "true" : "false");
        var list = new VamJson.Arr();
        foreach (var (reference, issue) in issues)
            list.Add(new VamJson.Obj { { "reference", reference }, { "issue", issue } });
        root.Add("referenceIssues", list);
        return VamJson.Write(root);
    }

    /// <summary>
    /// The content items: each included folder (or, when parts of it are left out, the files of it that are
    /// in), then each included file, as the project stores them; items gone from disk and .fav files left out.
    /// </summary>
    public static IReadOnlyList<string> ContentList(PackageProject project, IReadOnlyList<string> files, ResolvedProject resolved)
    {
        var list = new List<string>();
        var missing = new HashSet<string>(resolved.Missing, StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase))
                list.Add(path);
        }
        foreach (var folder in project.Folders.Select(ProjectFiles.Normalize).Where(f => f.Length > 0 && ProjectFiles.IsAllowed(f) && !missing.Contains(f)))
        {
            var cut = project.Excluded.Select(ProjectFiles.Normalize).Any(e => ProjectFiles.IsUnder(e, folder) && !string.Equals(e, folder, StringComparison.OrdinalIgnoreCase))
                || project.Folders.Select(ProjectFiles.Normalize).Any(f => ProjectFiles.IsUnder(folder, f) && !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
            if (!cut)
            {
                // The real case of the folder, as the files under it have it.
                var first = files.FirstOrDefault(f => ProjectFiles.IsUnder(f, folder));
                Add(first is null ? folder : first[..folder.Length]);
                continue;
            }
            foreach (var file in files.Where(f => ProjectFiles.IsUnder(f, folder) && ProjectFiles.IsIncluded(project, f)))
                Add(file);
        }
        foreach (var file in project.Files.Select(ProjectFiles.Normalize))
        {
            var real = files.FirstOrDefault(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
            if (real is not null)
                Add(real);
        }
        // Anything the folders and files above didn't name (a folder inside a left-out one).
        foreach (var file in files.Where(f => !list.Any(c => ProjectFiles.IsUnder(f, c))))
            Add(file);
        return list;
    }

    /// <summary>A dependency's meta.json value: its licence and, recursively, its own dependencies (SPEC 12).</summary>
    private static VamJson.Obj DependencyNode(BuildDependency dependency, BuildCatalogue catalogue)
    {
        if (dependency.Status == DependencyStatus.Missing)
            return MissingNode();
        var version = catalogue.Versions(dependency.Id).FirstOrDefault(v => v.Version == dependency.InstalledVersion);
        var seen = new HashSet<string>(StringComparer.Ordinal) { dependency.Key };
        return new VamJson.Obj
        {
            { "licenseType", dependency.License },
            { "dependencies", Nested(version?.Dependencies, catalogue, seen) },
        };
    }

    private static VamJson.Obj Nested(IReadOnlyList<string>? keys, BuildCatalogue catalogue, HashSet<string> seen)
    {
        var obj = new VamJson.Obj();
        foreach (var key in keys ?? [])
        {
            // A package already met in this subtree isn't repeated (VaM's guard against cycles).
            if (!seen.Add(key))
                continue;
            if (!PackageRef.TryParse(key, out var reference))
                continue;
            var versions = catalogue.Versions(reference.Id);
            if (versions.Count == 0)
            {
                obj.Add(key, MissingNode());
                continue;
            }
            var resolved = Resolve(versions, reference.Version) ?? versions[^1];
            obj.Add(key, new VamJson.Obj
            {
                { "licenseType", resolved.License ?? versions[^1].License ?? "" },
                { "dependencies", Nested(resolved.Dependencies, catalogue, seen) },
            });
        }
        return obj;
    }

    private static CatalogueVersion? Resolve(IReadOnlyList<CatalogueVersion> versions, string version)
    {
        if (!PackageRef.TryParseVersion(version, out var exact, out var min, out var latest))
            return null;
        if (latest)
            return versions[^1];
        if (exact is { } n)
            return versions.FirstOrDefault(v => v.Version == n);
        return min is { } m ? versions.LastOrDefault(v => v.Version >= m) : null;
    }

    private static VamJson.Obj MissingNode() => new()
    {
        { "missing", "true" },
        { "licenseType", "MISSING" },
        { "dependencies", new VamJson.Obj() },
    };

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp file in the build folder is removed by the next build.
        }
    }
}

/// <summary>
/// JSON written the way VaM's writer (SimpleJSON) writes meta.json: "{ " on the first line, 3-space indent,
/// "key" : "value" with ", " before each line break, LF line endings, no BOM, no final newline, every value
/// a string, and an empty object or array over two lines.
/// </summary>
public static class VamJson
{
    /// <summary>An object: its pairs in order.</summary>
    public sealed class Obj : List<KeyValuePair<string, object>>
    {
        public void Add(string key, object value) => Add(new KeyValuePair<string, object>(key, value));
    }

    /// <summary>An array.</summary>
    public sealed class Arr : List<object>
    {
        public Arr()
        {
        }

        public Arr(IEnumerable<object> items) : base(items)
        {
        }
    }

    public static string Write(object value)
    {
        var builder = new StringBuilder();
        WriteValue(builder, value, 0);
        return builder.ToString();
    }

    private static void WriteValue(StringBuilder builder, object value, int depth)
    {
        switch (value)
        {
            case Obj obj:
                builder.Append("{ \n");
                for (var i = 0; i < obj.Count; i++)
                {
                    Indent(builder, depth + 1);
                    builder.Append('"').Append(Escape(obj[i].Key)).Append("\" : ");
                    WriteValue(builder, obj[i].Value, depth + 1);
                    builder.Append(i < obj.Count - 1 ? ", \n" : "\n");
                }
                Indent(builder, depth);
                builder.Append('}');
                break;
            case Arr arr:
                builder.Append("[ \n");
                for (var i = 0; i < arr.Count; i++)
                {
                    Indent(builder, depth + 1);
                    WriteValue(builder, arr[i], depth + 1);
                    builder.Append(i < arr.Count - 1 ? ", \n" : "\n");
                }
                Indent(builder, depth);
                builder.Append(']');
                break;
            default:
                builder.Append('"').Append(Escape(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "")).Append('"');
                break;
        }
    }

    private static void Indent(StringBuilder builder, int depth) => builder.Append(' ', depth * 3);

    private static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (c < ' ')
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(c);
                    break;
            }
        }
        return builder.ToString();
    }
}
