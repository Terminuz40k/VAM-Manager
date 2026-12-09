using VarManager.Core.Files;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Sorting;

/// <summary>
/// D16-1: inside the archive, a .var may only be renamed into another folder of the archive, unchanged;
/// re-uploads stay in _reuploads, and nothing else in the archive moves.
/// </summary>
public class ArchiveSortMoveTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _archive;
    private readonly FileOps _ops;

    public ArchiveSortMoveTests()
    {
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _ops = new FileOps(() => new FileOpsLocations(_temp.Combine("AddonPackages"), _archive), new NotRunning(), new Bin());
    }

    public void Dispose() => _temp.Dispose();

    private string Package(params string[] folder) =>
        new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(Directory.CreateDirectory(Path.Combine([_archive, .. folder])).FullName);

    [Fact]
    public void A_package_moves_into_its_creator_folder_unchanged()
    {
        var source = Package("misc");
        var bytes = File.ReadAllBytes(source);
        var destination = Path.Combine(_archive, "Kestrel", "Kestrel.Bob.1.var");

        var result = _ops.Move(source, destination, new FileOpOptions());

        Assert.Equal(FileOpOutcome.Done, result.Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(destination));
        Assert.False(File.Exists(source));
        Assert.Equal(FileHash.Sha256(destination), result.Sha256, ignoreCase: true);
    }

    [Theory]
    [InlineData("out")]
    [InlineData("into reuploads")]
    [InlineData("out of reuploads")]
    [InlineData("renamed")]
    [InlineData("case changed")]
    public void Every_other_move_in_the_archive_is_blocked(string kind)
    {
        var source = kind == "out of reuploads" ? Package("Kestrel", "_reuploads", "2026-01-02") : Package("misc");
        var destination = kind switch
        {
            "out" => _temp.Combine("Elsewhere", "Kestrel.Bob.1.var"),
            "into reuploads" => Path.Combine(_archive, "Kestrel", "_reuploads", "2026-01-02", "Kestrel.Bob.1.var"),
            "out of reuploads" => Path.Combine(_archive, "Kestrel", "Kestrel.Bob.1.var"),
            "case changed" => Path.Combine(_archive, "Kestrel", "kestrel.bob.1.var"),
            _ => Path.Combine(_archive, "Kestrel", "Kestrel.Bob.2.var"),
        };

        var result = _ops.Move(source, destination, new FileOpOptions());

        Assert.Equal(FileOpOutcome.Blocked, result.Outcome);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void A_file_that_is_not_a_package_does_not_move_in_the_archive()
    {
        var source = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "misc")).FullName, "notes.txt");
        File.WriteAllText(source, "x");

        var result = _ops.Move(source, Path.Combine(_archive, "Kestrel", "notes.txt"), new FileOpOptions());

        Assert.Equal(FileOpOutcome.Blocked, result.Outcome);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class Bin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException();
    }
}
