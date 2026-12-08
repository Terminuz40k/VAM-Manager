namespace VarManager.Fixtures;

/// <summary>What a generated library contains, for tests to check against.</summary>
public sealed record FixtureLibraryInfo(
    string Folder,
    int Packages,
    int Looks,
    int Unreadable,
    IReadOnlyList<string> Files);

/// <summary>
/// Generates a whole synthetic library for scale tests: creators, several versions per package,
/// dependency chains (exact, .latest and .minN), looks with scenes and presets, assets, and a
/// small share of broken packages. Deterministic for a given seed.
/// </summary>
public static class FixtureLibrary
{
    private static readonly string[] CreatorNames =
    [
        "Northlight", "Velvetbox", "Kestrel", "Moonward", "Driftwood", "Paperlantern", "Oakhaven", "Saltmarsh",
        "Emberfall", "Glasswing", "Hollowpine", "Ironbark", "Juniper", "Lowtide", "Marrowlight", "Nettlecombe",
    ];

    /// <summary>
    /// Writes <paramref name="count"/> packages into <paramref name="folder"/>, spread over
    /// creator subfolders the way users keep AddonPackages. One in fifty is unreadable.
    /// </summary>
    /// <param name="pluginEvery">U1-4: every Nth package also carries plugin code (half of them
    /// harmless, half with a network call); 0 adds none, as before.</param>
    public static FixtureLibraryInfo Generate(string folder, int count, int seed = 1, int pluginEvery = 0)
    {
        Directory.CreateDirectory(folder);
        var files = new string[count];
        var looks = 0;
        var unreadable = 0;

        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
        {
            var random = new Random(seed * 100_003 + i);
            var creator = CreatorNames[i % CreatorNames.Length];
            var package = $"Pkg{i / 3:D5}";
            var version = i % 3 + 1;
            var builder = new VarBuilder(creator, package, version);

            switch (i % 50)
            {
                case 7:
                    builder.WithMetaStyle(MetaStyle.Broken);
                    Interlocked.Increment(ref unreadable);
                    break;
                case 23:
                    builder.AsBrokenZip();
                    Interlocked.Increment(ref unreadable);
                    break;
                case 11:
                    builder.WithMetaStyle(MetaStyle.WithBom);
                    break;
                case 31:
                    builder.WithMetaStyle(MetaStyle.TrailingCommas);
                    break;
                case 41:
                    builder.WithMetaStyle(MetaStyle.WithComments);
                    break;
            }

            // Dependencies on earlier packages, in all three reference forms.
            if (i >= 3)
            {
                var target = random.Next(0, i / 3);
                var targetCreator = CreatorNames[(target * 3) % CreatorNames.Length];
                var form = random.Next(3);
                builder.DependsOn(form switch
                {
                    0 => $"{targetCreator}.Pkg{target:D5}.1",
                    1 => $"{targetCreator}.Pkg{target:D5}.latest",
                    _ => $"{targetCreator}.Pkg{target:D5}.min2",
                });
            }

            if (i % 4 == 0)
            {
                builder.AddHair("Hair" + i, out var hair).AddMorph("Morph" + i, out var morph);
                builder.AddScene("Look" + i, persons: 1 + random.Next(2), hair, morph);
                if (i % 8 == 0)
                    builder.AddAppearancePreset("Look" + i, hair, morph);
                Interlocked.Increment(ref looks);
            }
            else if (i % 4 == 1)
            {
                builder.AddClothing("Outfit" + i);
            }
            else
            {
                builder.AddTexture("Skin" + i, bytes: 256);
            }

            if (pluginEvery > 0 && i % pluginEvery == 0)
            {
                builder.AddPlugin("Plugin" + i, (i / pluginEvery) % 2 == 0
                    ? VarBuilder.HarmlessPlugin
                    : VarBuilder.HarmlessPlugin.Replace("SuperController.LogMessage(\"Hello\");", "var w = new WWW(\"http://example.invalid/\");"));
                builder.AddFile($"Custom/Scripts/{creator}/Plugin{i}.cslist", $"Plugin{i}.cs\n");
            }

            files[i] = builder.Build(Path.Combine(folder, creator));
        });

        return new FixtureLibraryInfo(folder, count, looks, unreadable, files);
    }
}
