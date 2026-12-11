using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8b on the procedural layout of <see cref="GenitalMaskTests"/>: VaM's genitalsD there is a valid
/// donor; a torso map, a map that isn't square or is too small is rejected with a message; strands on
/// the islands give the hair warning; the list caches its results and thumbnails in app data and picks
/// the job's, look's or default donor, else FemaleBase.
/// </summary>
public class GenitalDonorTests : IDisposable
{
    private const int N = GenitalMaskTests.N;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static GenitalMaskSet Masks(int n)
    {
        var masks = GenitalMaskBuilder.Build(GenitalMaskTests.Template(), GenitalMaskTests.Torso(), GenitalMaskTests.Genitals());
        return n == masks.Resolution ? masks : masks.Resample(n);
    }

    /// <summary>The hair test's size: the detector's windows scale with the tile, and at 512 a strand is under its reach.</summary>
    private const int HairN = 1024;

    /// <summary>
    /// The fixture at 1024 (each texel doubled) with inner island A repainted a darker beige (not red, so it
    /// isn't mucosa) and thin dark curved strands across it.
    /// </summary>
    private static PlanarImage Hairy()
    {
        var small = GenitalMaskTests.Genitals();
        var image = new PlanarImage(HairN, HairN, 3);
        for (var y = 0; y < HairN; y++)
        {
            for (var x = 0; x < HairN; x++)
            {
                for (var c = 0; c < 3; c++)
                    image[c][y * HairN + x] = small[c][y / 2 * N + x / 2];
            }
        }
        var (ax0, ay0, ax1, ay1) = GenitalMaskTests.InnerA;
        int x0 = ax0 * 2, y0 = ay0 * 2, x1 = ax1 * 2, y1 = ay1 * 2;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var i = y * HairN + x;
                image[0][i] = 0.62f;
                image[1][i] = 0.47f;
                image[2][i] = 0.38f;
            }
        }
        var random = new Random(3);
        for (var k = 0; k < 120; k++)
        {
            double px = x0 + 12 + random.NextDouble() * (x1 - x0 - 24), py = y0 + 12 + random.NextDouble() * (y1 - y0 - 24);
            var angle = random.NextDouble() * Math.PI;
            for (var step = 0; step < 50; step++)
            {
                angle += 0.05;
                px += Math.Cos(angle);
                py += Math.Sin(angle);
                int ix = (int)px, iy = (int)py;
                if (ix <= x0 + 4 || iy <= y0 + 4 || ix >= x1 - 4 || iy >= y1 - 4)
                    break;
                var i = iy * HairN + ix;
                image[0][i] = 0.12f;
                image[1][i] = 0.08f;
                image[2][i] = 0.06f;
            }
        }
        return image;
    }

    [Fact]
    public void VaMs_genitals_map_is_a_usable_donor_with_a_thumbnail_of_its_islands_and_opening_zone()
    {
        var result = GenitalDonorCheck.Check(GenitalMaskTests.Genitals(), Masks);

        Assert.True(result.Valid, string.Join("; ", result.Problems));
        Assert.Empty(result.Warnings);
        Assert.False(result.Hair);
        Assert.True(result.InnerContrast > 6, $"contrast {result.InnerContrast}");
        Assert.Equal(1.0, result.RingSkinShare, 3);
        var thumb = Assert.IsType<PlanarImage>(result.Thumbnail);
        Assert.Equal(GenitalDonorCheckOptions.Default.ThumbnailSize, thumb.Height);
        Assert.Equal(2 * thumb.Height + 6, thumb.Width);
        Assert.Contains("status: usable", result.Report());
    }

    [Fact]
    public void A_torso_map_is_rejected_because_its_islands_look_like_the_skin_around_them()
    {
        var result = GenitalDonorCheck.Check(GenitalMaskTests.Torso(), Masks);

        Assert.False(result.Valid);
        Assert.Contains("same skin as around them", Assert.Single(result.Problems));
        Assert.True(result.InnerContrast < 1, $"contrast {result.InnerContrast}");
        Assert.NotNull(result.Thumbnail);
    }

    [Fact]
    public void A_ring_that_isnt_skin_is_rejected()
    {
        // A normal map in the genitals slot: flat blue-violet everywhere but the islands.
        var image = GenitalMaskTests.Genitals();
        var masks = Masks(N);
        for (var i = 0; i < N * N; i++)
        {
            if (masks.Inner[i] > 0.5f)
                continue;
            image[0][i] = 0.5f;
            image[1][i] = 0.5f;
            image[2][i] = 1f;
        }

        var result = GenitalDonorCheck.Check(image, Masks);

        Assert.False(result.Valid);
        Assert.Contains(result.Problems, p => p.Contains("looks like skin"));
        Assert.Equal(0, result.RingSkinShare);
    }

    [Fact]
    public void A_map_that_isnt_square_or_is_too_small_is_rejected_without_reading_the_masks()
    {
        var wide = new PlanarImage(N, N / 2, 3);
        var small = new PlanarImage(256, 256, 3);

        var a = GenitalDonorCheck.Check(wide, _ => throw new InvalidOperationException("masks read"));
        var b = GenitalDonorCheck.Check(small, _ => throw new InvalidOperationException("masks read"));

        Assert.Contains("isn't square", a.Problems[0].Replace("is square", "isn't square"));
        Assert.Contains($"{N} x {N / 2}", a.Problems[0]);
        Assert.Contains("only 256 x 256", Assert.Single(b.Problems));
        Assert.NotNull(a.Thumbnail);
    }

    [Fact]
    public void Strands_on_the_islands_give_the_hair_warning_but_the_donor_stays_usable()
    {
        var result = GenitalDonorCheck.Check(Hairy(), Masks);

        Assert.True(result.Valid, string.Join("; ", result.Problems));
        Assert.True(result.Hair, result.Report());
        Assert.Contains(result.Warnings, w => w.Contains("Hair found") && w.Contains("won't clean"));
        Assert.True(result.HairShare > 0);
    }

    [Fact]
    public void An_other_map_of_another_size_is_left_out_with_a_warning()
    {
        var sizes = new Dictionary<string, (int, int)> { ["specular"] = (N, N), ["normal"] = (N / 2, N / 2) };

        var result = GenitalDonorCheck.Check(GenitalMaskTests.Genitals(), Masks, sizes);

        Assert.True(result.Valid);
        Assert.Equal(["normal"], result.MismatchedMaps);
        Assert.Contains("normal map is 256 x 256", Assert.Single(result.Warnings));
    }

    [Fact]
    public void The_check_is_deterministic()
    {
        var a = GenitalDonorCheck.Check(Hairy(), Masks);
        var b = GenitalDonorCheck.Check(Hairy(), Masks);

        Assert.Equal(a.Report(), b.Report());
        Assert.Equal(ImageIO.EncodePng(a.Thumbnail!), ImageIO.EncodePng(b.Thumbnail!));
    }

    private (GenitalDonorCatalog Catalog, string FemaleBase) NewCatalog()
    {
        var (template, torso, genitals) = GenitalMaskTests.WriteInputs(_temp.File("in"));
        return (new GenitalDonorCatalog(GenitalMaskSources.FromFiles(template, torso, genitals), _temp.File("cache")), Path.GetDirectoryName(genitals)!);
    }

    private string Donor(string name, PlanarImage image)
    {
        var folder = Directory.CreateDirectory(_temp.File(Path.Combine("donors", name))).FullName;
        var path = Path.Combine(folder, "genitalsD.png");
        ImageIO.SavePng(image, path);
        return path;
    }

    private static GenitalDonorSource Fallback(string femaleBase) => new()
    {
        Key = GenitalDonorKeys.FemaleBase,
        Name = GenitalDonorFinder.FemaleBaseName,
        Origin = GenitalDonorOrigin.VamFallback,
        Location = femaleBase,
        Diffuse = Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse),
    };

    [Fact]
    public void The_list_checks_every_donor_puts_FemaleBase_first_and_caches_results_and_thumbnails()
    {
        var (catalog, femaleBase) = NewCatalog();
        var good = Donor("good", GenitalMaskTests.Genitals());
        var torso = Donor("torso", GenitalMaskTests.Torso());
        var sources = GenitalDonorFinder.FromAdded([Path.GetDirectoryName(good)!, Path.GetDirectoryName(torso)!, _temp.File("gone")], null).Append(Fallback(femaleBase));

        var donors = catalog.List(sources);

        Assert.Equal([GenitalDonorKeys.FemaleBase, good, torso, _temp.File("gone")], donors.Select(d => d.Key));
        Assert.Equal([true, true, false, false], donors.Select(d => d.Valid));
        Assert.Contains("isn't there any more", donors[3].Problems[0]);
        Assert.All(donors.Take(3), d => Assert.True(File.Exists(d.ThumbnailPath)));
        Assert.All(donors.Take(3), d => Assert.StartsWith(catalog.DonorFolder, d.ThumbnailPath));
        Assert.Equal(N, donors[1].Resolution);
        // Nothing is written next to a donor.
        Assert.Equal(["genitalsD.png"], Directory.GetFiles(Path.GetDirectoryName(good)!).Select(Path.GetFileName));

        // A second list reads the cache: the thumbnail file isn't rewritten.
        var stamp = File.GetLastWriteTimeUtc(donors[1].ThumbnailPath!);
        var again = catalog.Check(donors[1].Source);
        Assert.Equal(donors[1].ThumbnailPath, again.ThumbnailPath);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(again.ThumbnailPath!));
        Assert.Equal(donors[1].Report, again.Report);

        // A changed donor file is checked again (and is now rejected).
        ImageIO.SavePng(GenitalMaskTests.Torso(), good);
        File.SetLastWriteTimeUtc(good, DateTime.UtcNow.AddMinutes(1));
        var changed = catalog.Check(donors[1].Source);
        Assert.False(changed.Valid);
        Assert.NotEqual(donors[1].ThumbnailPath, changed.ThumbnailPath);
    }

    [Fact]
    public void A_damaged_cache_entry_is_checked_again()
    {
        var (catalog, _) = NewCatalog();
        var source = GenitalDonorFinder.FromAdded([Donor("good", GenitalMaskTests.Genitals())], null)[0];
        var first = catalog.Check(source);
        foreach (var json in Directory.GetFiles(catalog.DonorFolder, "*.json"))
            File.WriteAllText(json, "{ not json");

        var second = catalog.Check(source);

        Assert.True(second.Valid);
        Assert.Equal(first.Report, second.Report);
    }

    [Fact]
    public void A_cache_entry_from_an_older_check_is_checked_again()
    {
        // VM-267 changed the check (format 2): a result an older version cached, such as a wrongly
        // refused donor, must not be served.
        var (catalog, _) = NewCatalog();
        var source = GenitalDonorFinder.FromAdded([Donor("good", GenitalMaskTests.Genitals())], null)[0];
        var first = catalog.Check(source);
        foreach (var json in Directory.GetFiles(catalog.DonorFolder, "*.json"))
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json))!;
            node["Version"] = 1;
            node["Problems"] = new System.Text.Json.Nodes.JsonArray("an old refusal");
            File.WriteAllText(json, node.ToJsonString());
        }

        var second = catalog.Check(source);

        Assert.True(second.Valid, string.Join("; ", second.Problems));
        Assert.Equal(first.Report, second.Report);
    }

    [Fact]
    public void An_unreadable_diffuse_is_listed_with_the_reason()
    {
        var (catalog, _) = NewCatalog();
        var path = _temp.File(Path.Combine("broken", "genitalsD.png"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "not an image");

        var donor = catalog.Check(GenitalDonorFinder.FromAdded([path], null)[0]);

        Assert.False(donor.Valid);
        Assert.Contains("can't be read", donor.Problems[0]);
    }

    [Fact]
    public void Pick_takes_the_job_then_the_look_then_the_default_and_falls_back_to_FemaleBase()
    {
        var (catalog, femaleBase) = NewCatalog();
        var a = Donor("a", GenitalMaskTests.Genitals());
        var bad = Donor("bad", GenitalMaskTests.Torso());
        var donors = catalog.List(GenitalDonorFinder.FromAdded([a, bad], null).Append(Fallback(femaleBase)));

        Assert.Equal(a, GenitalDonorCatalog.Pick(donors, a, null, null, out var note)!.Key);
        Assert.Null(note);
        Assert.Equal(a, GenitalDonorCatalog.Pick(donors, null, a.Replace('\\', '/').ToUpperInvariant(), GenitalDonorKeys.FemaleBase, out _)!.Key);
        Assert.Equal(a, GenitalDonorCatalog.Pick(donors, null, null, a, out _)!.Key);
        Assert.True(GenitalDonorCatalog.Pick(donors, null, null, null, out note)!.Source.IsFallback);
        Assert.Null(note);

        Assert.True(GenitalDonorCatalog.Pick(donors, bad, a, null, out note)!.Source.IsFallback);
        Assert.Contains("can't be used", note);
        Assert.True(GenitalDonorCatalog.Pick(donors, null, "Moss.Gens:/gone.png", null, out note)!.Source.IsFallback);
        Assert.Contains("isn't in the donor list", note);
        Assert.Null(GenitalDonorCatalog.Pick(donors.Where(d => !d.Source.IsFallback).ToList(), null, null, null, out _));
    }

    [Fact]
    public void The_job_writes_the_report_and_thumbnail()
    {
        var (template, _, genitals) = GenitalMaskTests.WriteInputs(_temp.File("in"));
        var donor = Donor("job", Hairy());
        var job = new JobFile { Type = GenitalDonorCheckJob.TypeName, Inputs = [template, donor], Output = _temp.File("out") };
        job.Parameters["femaleBase"] = Path.GetDirectoryName(genitals)!;
        job.Parameters["cache"] = _temp.File("cache");

        var result = JobRunner.Run(job, _temp.Path);

        var report = File.ReadAllText(Assert.Single(result.Files, f => f.Path.EndsWith(".txt")).Path);
        Assert.Contains("status: usable", report);
        Assert.Contains("warning: Hair found", report);
        Assert.Single(result.Files, f => Path.GetFileName(f.Path).StartsWith("genitals_donor_thumb"));
    }

    [Fact]
    public void The_job_refuses_an_output_next_to_the_donor()
    {
        var (template, _, genitals) = GenitalMaskTests.WriteInputs(_temp.File("in"));
        var donor = Donor("next", GenitalMaskTests.Genitals());
        var job = new JobFile { Type = GenitalDonorCheckJob.TypeName, Inputs = [template, donor], Output = Path.Combine(Path.GetDirectoryName(donor)!, "out") };
        job.Parameters["femaleBase"] = Path.GetDirectoryName(genitals)!;

        Assert.Throws<JobRefusedException>(() => JobRunner.Run(job, _temp.Path));
    }
}
