using System.Diagnostics;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Security;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.Security;

/// <summary>U1-4: results cached in index.json, checked again only when a package changes.</summary>
[Collection(PerformanceCollection.Name)]
public class SecurityIndexTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ITestOutputHelper _output;
    private readonly string _addon;
    private readonly string _archive;
    private readonly List<string> _reads = [];
    private readonly List<string> _checks = [];
    private readonly LibraryScanner _scanner;

    public SecurityIndexTests(ITestOutputHelper output)
    {
        _output = output;
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _scanner = new LibraryScanner(
            path =>
            {
                lock (_reads)
                    _reads.Add(Path.GetFileName(path));
                return VarReader.Read(path);
            },
            path =>
            {
                lock (_checks)
                    _checks.Add(Path.GetFileName(path));
                return SecurityScanner.ScanFile(path);
            });
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, _archive, null);

    private const string Risky = "using UnityEngine;\npublic class P : MVRScript { public override void Init() {\nApplication.OpenURL(\"x\");\n} }\n";

    [Fact]
    public void A_full_scan_stores_the_result_in_each_record()
    {
        new VarBuilder("Synth", "Plain", 1).AddTexture("T").Build(_addon);
        new VarBuilder("Synth", "Risky", 1).AddPlugin("P", Risky).Build(_archive);

        var index = _scanner.FullScan(Locations).Index!;

        Assert.Equal(SecurityVerdict.NoPlugins, index.ByFullName("Synth.Plain.1").Single().Security!.Verdict);
        var risky = index.ByFullName("Synth.Risky.1").Single().Security!;
        Assert.Equal(SecurityVerdict.Suspicious, risky.Verdict);
        Assert.Equal(3, Assert.Single(risky.Flags).Line);
        // Read while the zip was open: no second pass.
        Assert.Empty(_checks);
    }

    [Fact]
    public void Unchanged_packages_are_not_checked_again_and_changed_ones_are()
    {
        var same = new VarBuilder("Synth", "Same", 1).AddPlugin("P", Risky).Build(_addon);
        var changed = new VarBuilder("Synth", "Changed", 1).AddPlugin("P", VarBuilder.HarmlessPlugin).Build(_addon);
        var first = _scanner.FullScan(Locations).Index!;
        Assert.Equal(SecurityVerdict.Clean, first.ByPath(changed)!.Security!.Verdict);
        _reads.Clear();

        new VarBuilder("Synth", "Changed", 1).AddPlugin("P", Risky).AddTexture("New").Build(_addon);
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(1));
        var result = _scanner.Refresh(first, Locations);

        Assert.Equal(["Synth.Changed.1.var"], _reads);
        Assert.Empty(_checks);
        Assert.Equal(0, result.SecurityChecked);
        Assert.Equal(SecurityVerdict.Suspicious, result.Index!.ByPath(changed)!.Security!.Verdict);
        Assert.Same(first.ByPath(same), result.Index.ByPath(same));
    }

    [Fact]
    public void Records_from_before_the_scan_are_checked_once_without_reading_the_rest_again()
    {
        var plain = new VarBuilder("Synth", "Plain", 1).AddTexture("T").Build(_addon);
        var risky = new VarBuilder("Synth", "Risky", 1).AddPlugin("P", Risky).Build(_archive);
        var first = _scanner.FullScan(Locations).Index!;
        // As an older version wrote it: no security field, and a hash worth keeping.
        var old = new PackageIndex(first.Records.Select(r => r with { Security = null, Sha256 = "kept-" + r.FullName }));
        _reads.Clear();

        var result = _scanner.Refresh(old, Locations);

        Assert.Empty(_reads);
        Assert.Equal(2, _checks.Count);
        Assert.Equal(2, result.SecurityChecked);
        Assert.Equal(2, result.Unchanged);
        Assert.Equal(0, result.Parsed);
        Assert.Equal(2, result.Index!.Count);
        Assert.Equal("kept-Synth.Plain.1", result.Index.ByPath(plain)!.Sha256);
        Assert.Equal(first.ByPath(risky)!.Content, result.Index.ByPath(risky)!.Content);
        Assert.Equal(SecurityVerdict.Suspicious, result.Index.ByPath(risky)!.Security!.Verdict);

        _checks.Clear();
        _scanner.Refresh(result.Index, Locations);
        Assert.Empty(_checks);
    }

    [Fact]
    public void Results_from_older_rules_are_checked_again()
    {
        var path = new VarBuilder("Synth", "Risky", 1).AddPlugin("P", Risky).Build(_addon);
        var first = _scanner.FullScan(Locations).Index!;
        var record = first.ByPath(path)!;
        first.Upsert(record with { Security = record.Security! with { RulesVersion = SecurityRules.Current.Version - 1, Verdict = SecurityVerdict.Clean, Flags = [] } });

        var result = _scanner.Refresh(first, Locations);

        Assert.Equal(["Synth.Risky.1.var"], _checks);
        Assert.Equal(SecurityVerdict.Suspicious, result.Index!.ByPath(path)!.Security!.Verdict);
    }

    [Fact]
    public void The_result_survives_saving_and_loading_index_json()
    {
        var path = new VarBuilder("Synth", "Risky", 1).AddPlugin("P", Risky).AddFile("Custom/Scripts/Synth/H.dll", [1, 2, 3]).Build(_addon);
        var store = new IndexStore(_temp.Combine("VarManagerData"));
        store.Save(_scanner.FullScan(Locations).Index!);

        var loaded = store.Load().Index.ByPath(path)!.Security!;

        Assert.Equal(SecurityVerdict.Suspicious, loaded.Verdict);
        Assert.Equal(["Custom/Scripts/Synth/H.dll", "Custom/Scripts/Synth/P.cs"], loaded.CodeFiles);
        Assert.Equal(2, loaded.Flags.Count);
        Assert.Contains("\"verdict\": \"suspicious\"", File.ReadAllText(store.FilePath).Replace("\":\"", "\": \""));
        Assert.False(loaded.Flags.Single(f => f.Rule == "open-url").Reason.Length == 0);
    }

    [Fact]
    public void An_index_json_without_the_field_loads_and_keeps_its_records()
    {
        var data = Directory.CreateDirectory(_temp.Combine("Old")).FullName;
        // A record as 0.9.6 wrote it (no "security").
        File.WriteAllText(Path.Combine(data, IndexStore.FileName), """
            {"schemaVersion":1,"scannedAt":"2026-12-06T10:00:00+01:00","records":[
             {"path":"C:\\VaM\\AddonPackages\\Kestrel.Hana.1.var","location":"addonPackages","fullName":"Kestrel.Hana.1",
              "creator":"Kestrel","package":"Hana","version":1,"size":1234,"modifiedUtc":"2026-12-01T08:00:00Z","sha256":"abc",
              "unreadable":false,"dependencies":[],"allDependencies":[],
              "content":{"scenes":[{"path":"Saves/scene/Hana.json","persons":1,"props":0}],"appearancePresets":0,"hair":0,"clothing":0,
               "morphs":0,"textures":0,"totalSize":10,"wearables":[],"wearableUses":[]}}]}
            """);

        var result = new IndexStore(data).Load();

        var record = Assert.Single(result.Index.Records);
        Assert.False(result.NeedsFullRescan);
        Assert.Null(record.Security);
        Assert.True(record.NeedsSecurityCheck);
        Assert.False(record.NeedsReread);
        Assert.Equal("abc", record.Sha256);
    }

    /// <summary>
    /// The target: the security scan adds under a minute to a full scan of 10,000 packages. Measured
    /// as the worst case, the pass that checks an index written before the scan existed (it opens
    /// every zip again just for this), with one package in ten carrying plugin code. Inside a full
    /// scan the zip is open already, so the cost there is only reading the code files. Logged on
    /// every run; asserted only with VM_PERF=1 on an otherwise idle machine.
    /// </summary>
    [Fact]
    public void Checking_10000_packages_adds_under_a_minute()
    {
        FixtureLibrary.Generate(_addon, 10_000, pluginEvery: 10);
        var scanner = new LibraryScanner();

        var watch = Stopwatch.StartNew();
        var full = scanner.FullScan(Locations).Index!;
        var fullTime = watch.Elapsed;

        var old = new PackageIndex(full.Records.Select(r => r with { Security = null }));
        watch.Restart();
        var result = scanner.Refresh(old, Locations);
        var checkTime = watch.Elapsed;

        watch.Restart();
        var codeOnly = 0;
        foreach (var record in full.Records.Where(r => r.Security!.CodeFiles.Count > 0))
        {
            SecurityScanner.ScanFile(record.Path);
            codeOnly++;
        }
        var codeTime = watch.Elapsed;

        // Real plugins are bigger than the fixtures': one 5,000-line source file.
        var big = string.Join('\n', Enumerable.Range(0, 5_000).Select(i =>
            $"        var value{i} = SuperController.singleton.GetAtomByUid(\"Person\"); // step {i}: \"quoted\" text"));
        watch.Restart();
        SecurityScanner.ScanText("Custom/Scripts/Synth/Big.cs", big);
        _output.WriteLine($"One 5,000-line source file: {watch.Elapsed.TotalMilliseconds:F0} ms");

        _output.WriteLine($"Full scan of 10,000 (with the security scan): {fullTime.TotalSeconds:F1} s");
        _output.WriteLine($"Security check alone of 10,000 unchanged records: {checkTime.TotalSeconds:F1} s");
        _output.WriteLine($"Scanning the {codeOnly:N0} packages with code, one at a time: {codeTime.TotalSeconds:F1} s");

        Assert.Equal(10_000, result.SecurityChecked);
        Assert.Equal(1_000, full.Records.Count(r => r.Security!.CodeFiles.Count > 0));
        Assert.Equal(500, full.Records.Count(r => r.Security!.Verdict == SecurityVerdict.Suspicious));
        Assert.Equal(500, full.Records.Count(r => r.Security!.Verdict == SecurityVerdict.Clean));
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(checkTime < TimeSpan.FromMinutes(1), $"took {checkTime}");
    }
}
