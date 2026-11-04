using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Packages;

/// <summary>D11-1: changing an entry inside a .var safely.</summary>
public class VarRepackerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly ActionLog _log;
    private readonly IFileOps _ops;

    public VarRepackerTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _log = new ActionLog(_temp.Combine("VarManagerData"));
        _ops = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoBin()), _log);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>A package with a scene, a preset, a texture and a hair item, plus its archive copy.</summary>
    private (string Installed, string Archived) Package()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1)
            .DependsOn("Gale.Bob.3")
            .DependsOn("Moss.Junk.1")
            .AddScene("Hana")
            .AddAppearancePreset("Hana")
            .AddTexture("skin", 4096)
            .AddHair("Bob")
            .Build(_addon);
        var archived = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var");
        File.Copy(installed, archived);
        return (installed, archived);
    }

    private static Dictionary<string, (byte[] Hash, DateTimeOffset Date)> Entries(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var s = e.Open();
            return (SHA256.HashData(s), e.LastWriteTime);
        });
    }

    private static string Meta(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry("meta.json")!.Open());
        return reader.ReadToEnd();
    }

    private static readonly byte[] StrippedMeta = Encoding.UTF8.GetBytes("""{ "creatorName" : "Kestrel", "packageName" : "Hana", "dependencies" : { "Gale.Bob.3" : { } } }""");

    [Fact]
    public void Every_other_entry_stays_byte_identical()
    {
        var (installed, archived) = Package();
        var before = Entries(installed);

        var result = VarRepacker.Repack(_ops, installed, new Dictionary<string, byte[]?> { ["meta.json"] = StrippedMeta }, archived, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, result.Outcome);
        var after = Entries(installed);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (name, entry) in before.Where(e => e.Key != "meta.json"))
        {
            Assert.Equal(entry.Hash, after[name].Hash);
            Assert.Equal(entry.Date.DateTime, after[name].Date.DateTime, TimeSpan.FromSeconds(2));
        }
        Assert.DoesNotContain("Moss.Junk", Meta(installed));
        Assert.Equal(["Gale.Bob.3"], VarReader.Read(installed).Meta!.DirectDependencies);
        Assert.True(File.Exists(archived));
        Assert.Contains(_log.ReadAll().Entries, e => e.Action == FileOpKind.Replace && e.Result == FileOpOutcome.Done && e.Source == installed);
    }

    [Fact]
    public void An_entry_can_be_removed()
    {
        var (installed, archived) = Package();
        var texture = Entries(installed).Keys.Single(k => k.Contains("Textures"));

        var result = VarRepacker.Repack(_ops, installed, new Dictionary<string, byte[]?> { [texture] = null }, archived, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, result.Outcome);
        Assert.DoesNotContain(texture, Entries(installed).Keys);
    }

    [Fact]
    public void Nothing_changes_without_an_identical_archive_copy()
    {
        var (installed, archived) = Package();
        var bytes = File.ReadAllBytes(installed);
        var changes = new Dictionary<string, byte[]?> { ["meta.json"] = StrippedMeta };

        var none = VarRepacker.Repack(_ops, installed, changes, null, FileOpOptions.Default);
        File.WriteAllBytes(archived, [.. File.ReadAllBytes(archived), 0]);
        var different = VarRepacker.Repack(_ops, installed, changes, archived, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Blocked, none.Outcome);
        Assert.Equal(FileOpOutcome.Blocked, different.Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(installed));
    }

    [Fact]
    public void A_meta_json_that_does_not_parse_is_refused_and_the_original_kept()
    {
        var (installed, archived) = Package();
        var bytes = File.ReadAllBytes(installed);

        var result = VarRepacker.Repack(_ops, installed, new Dictionary<string, byte[]?> { ["meta.json"] = Encoding.UTF8.GetBytes("{ not json") }, archived, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, result.Outcome);
        Assert.Contains("meta.json doesn't parse", result.Message);
        Assert.Equal(bytes, File.ReadAllBytes(installed));
        Assert.Empty(Directory.EnumerateFiles(_addon, "*" + FileOps.PartialSuffix));
    }

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Read)]
    public void Fails_safely_on_a_locked_file(FileShare share)
    {
        var (installed, archived) = Package();
        var bytes = File.ReadAllBytes(installed);
        var changes = new Dictionary<string, byte[]?> { ["meta.json"] = StrippedMeta };

        FileOpResult result;
        using (new FileStream(installed, FileMode.Open, FileAccess.Read, share))
            result = VarRepacker.Repack(_ops, installed, changes, archived, FileOpOptions.Default);

        Assert.NotEqual(FileOpOutcome.Done, result.Outcome);
        Assert.NotNull(result.Message);
        Assert.Equal(bytes, File.ReadAllBytes(installed));
        Assert.Empty(Directory.EnumerateFiles(_addon, "*" + FileOps.PartialSuffix));
    }

    [Fact]
    public void Archive_files_are_never_repacked()
    {
        var (_, archived) = Package();
        var bytes = File.ReadAllBytes(archived);

        var result = VarRepacker.Repack(_ops, archived, new Dictionary<string, byte[]?> { ["meta.json"] = StrippedMeta }, archived, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Blocked, result.Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(archived));
    }

    [Fact]
    public void A_dry_run_changes_nothing()
    {
        var (installed, archived) = Package();
        var bytes = File.ReadAllBytes(installed);

        var result = VarRepacker.Repack(_ops, installed, new Dictionary<string, byte[]?> { ["meta.json"] = StrippedMeta }, archived, FileOpOptions.DryRunOnly);

        Assert.Equal(FileOpOutcome.WouldRun, result.Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(installed));
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException();
    }
}
