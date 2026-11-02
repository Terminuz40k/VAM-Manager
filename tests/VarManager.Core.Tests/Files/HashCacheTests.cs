using VarManager.Core.Files;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Files;

public class HashCacheTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly List<string> _hashed = [];
    private readonly HashCache _cache;
    private readonly string _file;

    public HashCacheTests()
    {
        _cache = new HashCache(path =>
        {
            _hashed.Add(path);
            return FileHash.Sha256(path);
        });
        _file = new VarBuilder("Kestrel", "Hana", 3).AddTexture("t").Build(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Nothing_is_hashed_until_asked()
    {
        Assert.Null(_cache.TryGetCached(_file));
        Assert.Empty(_hashed);
    }

    [Fact]
    public void A_second_request_for_an_unchanged_file_does_not_rehash()
    {
        var first = _cache.GetSha256(_file);
        var second = _cache.GetSha256(_file);

        Assert.Equal(first, second);
        Assert.Equal(FileHash.Sha256(_file), first);
        Assert.Single(_hashed);
        Assert.Equal(first, _cache.TryGetCached(_file));
    }

    [Fact]
    public void Path_case_does_not_matter()
    {
        _cache.GetSha256(_file);
        _cache.GetSha256(_file.ToUpperInvariant());

        Assert.Single(_hashed);
    }

    [Fact]
    public void Changing_the_contents_invalidates_the_cache()
    {
        var before = _cache.GetSha256(_file);
        File.WriteAllText(_file, "different contents, different size");

        Assert.Null(_cache.TryGetCached(_file));
        var after = _cache.GetSha256(_file);

        Assert.NotEqual(before, after);
        Assert.Equal(2, _hashed.Count);
    }

    [Fact]
    public void Changing_only_the_mtime_invalidates_the_cache()
    {
        _cache.GetSha256(_file);
        File.SetLastWriteTimeUtc(_file, File.GetLastWriteTimeUtc(_file).AddSeconds(2));

        _cache.GetSha256(_file);

        Assert.Equal(2, _hashed.Count);
    }

    [Fact]
    public void Same_size_rewrite_with_a_new_mtime_is_rehashed()
    {
        File.WriteAllText(_file, "aaaa");
        File.SetLastWriteTimeUtc(_file, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var first = _cache.GetSha256(_file);
        File.WriteAllText(_file, "bbbb");
        File.SetLastWriteTimeUtc(_file, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        Assert.NotEqual(first, _cache.GetSha256(_file));
    }

    [Fact]
    public void A_missing_file_throws_and_is_not_cached()
    {
        Assert.Throws<FileNotFoundException>(() => _cache.GetSha256(Path.Combine(_temp.Path, "gone.var")));
        Assert.Equal(0, _cache.Count);
    }

    [Fact]
    public void Exported_entries_seed_a_new_cache_and_are_still_checked()
    {
        var hash = _cache.GetSha256(_file);
        var other = new HashCache(path => { _hashed.Add(path); return FileHash.Sha256(path); });

        other.Import(_cache.Export());

        Assert.Equal(hash, other.GetSha256(_file));
        Assert.Single(_hashed);

        File.AppendAllText(_file, "changed after export");
        other.GetSha256(_file);
        Assert.Equal(2, _hashed.Count);
    }

    [Fact]
    public void Remembered_hashes_are_used_while_the_stamp_matches()
    {
        var info = new FileInfo(_file);
        _cache.Remember(_file, info.Length, info.LastWriteTimeUtc, "known-hash");

        Assert.Equal("known-hash", _cache.GetSha256(_file));
        Assert.Empty(_hashed);
    }

    [Fact]
    public void Forget_drops_the_entry()
    {
        _cache.GetSha256(_file);
        _cache.Forget(_file);

        Assert.Null(_cache.TryGetCached(_file));
        Assert.Equal(0, _cache.Count);
    }
}
