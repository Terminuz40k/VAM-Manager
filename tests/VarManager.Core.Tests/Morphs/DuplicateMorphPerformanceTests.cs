using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.Morphs;

/// <summary>
/// D18-2 on a big library: of 10,000 packages, a quarter carry morphs (the others are never opened:
/// the index says they have none). 2,500 packages with 5 morphs each, one shared morph bundled in
/// every tenth. Logged on every run; asserted only with VM_PERF=1 on an otherwise idle machine.
/// </summary>
[Collection(PerformanceCollection.Name)]
public class DuplicateMorphPerformanceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ITestOutputHelper _output;

    public DuplicateMorphPerformanceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Checking_2500_packages_with_morphs_is_quick_and_a_second_check_quicker()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        var shared = Encoding.UTF8.GetBytes(new string('s', 2048));
        for (var p = 0; p < 2_500; p++)
        {
            var builder = new VarBuilder($"C{p % 300}", $"Pack{p}", 1);
            for (var m = 0; m < 5; m++)
            {
                var name = $"M{p}_{m}";
                builder.AddFile($"Custom/Atom/Person/Morphs/female/C{p % 300}/{name}.vmi", new JsonObject { ["id"] = name, ["displayName"] = name }.ToJsonString());
                // Sizes collide across packages, so the size filter alone doesn't skip the hashing.
                builder.AddFile($"Custom/Atom/Person/Morphs/female/C{p % 300}/{name}.vmb", Encoding.UTF8.GetBytes($"{name}:".PadRight(1000 + m * 10, 'x')));
            }
            if (p % 10 == 0)
                builder.AddFile("Custom/Atom/Person/Morphs/female/Shared/Thin.vmi", new JsonObject { ["displayName"] = "Thin Neck" }.ToJsonString())
                    .AddFile("Custom/Atom/Person/Morphs/female/Shared/Thin.vmb", shared);
            builder.Build(addon);
        }
        var index = new LibraryScanner().FullScan(new ScanLocations(addon, null, null)).Index!;
        var finder = new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(_temp.Combine("Data")));

        var watch = Stopwatch.StartNew();
        var first = finder.Find(index);
        var firstTime = watch.Elapsed;
        watch.Restart();
        var second = finder.Find(index);
        var secondTime = watch.Elapsed;

        _output.WriteLine($"First check of 2,500 packages with morphs: {firstTime.TotalSeconds:F1} s");
        _output.WriteLine($"Second check (nothing changed): {secondTime.TotalSeconds:F1} s");
        _output.WriteLine($"{first.Packages.Count:N0} packages with morphs, {first.TotalMorphs:N0} morphs");
        Assert.Equal(12_750, first.TotalMorphs);
        Assert.Equal(250, Assert.Single(first.SameName).Copies.Count);
        Assert.Equal(first.ExtraCopies, second.ExtraCopies);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
        {
            Assert.True(firstTime < TimeSpan.FromSeconds(60), $"first took {firstTime}");
            Assert.True(secondTime < TimeSpan.FromSeconds(5), $"second took {secondTime}");
        }
    }
}
