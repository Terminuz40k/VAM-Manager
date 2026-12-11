using System.Text;
using System.Text.Json;
using VarManager.Core.Builder;
using VarManager.Core.Index;
using VarManager.Core.Security;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Builder;

/// <summary>
/// D17-3: the reference rewrite of docs/SPEC.md section 12, one test per row of its table and grid that is
/// "seen" or "code", plus the decisions for D17-3. The package being built is Alice.Sample; Bob is another creator.
/// </summary>
public sealed class BuildRewriterTests
{
    private const string Scene = "Saves/scene/Alice/Beach.json";
    private const string Skin = "Custom/Atom/Person/Textures/Alice/skin_D.png";
    private const string Top = "Custom/Clothing/Female/Alice/Top/Top.vam";
    private const string HairPath = "Custom/Hair/Female/Bob/Short/Short.vam";

    /// <summary>A check of JSON files (path → VaM-formatted text) and other included files, against an optional disk and catalogue.</summary>
    private static BuildCheck Check(
        IReadOnlyDictionary<string, string> json,
        IEnumerable<string>? included = null,
        IEnumerable<string>? onDiskOnly = null,
        BuildCatalogue? catalogue = null,
        string standard = ReferenceOptions.Latest,
        string script = ReferenceOptions.Exact,
        IReadOnlyDictionary<string, string>? fixes = null)
    {
        var files = json.Keys.Concat(included ?? []).ToList();
        return BuildRewriter.Check(new BuildInput
        {
            Creator = "Alice",
            PackageName = "Sample",
            Files = files,
            ReadText = path => json.GetValueOrDefault(path),
            Disk = new MemoryVamFiles(files.Concat(onDiskOnly ?? [])),
            Catalogue = catalogue ?? BuildCatalogue.Empty,
            StandardOption = standard,
            ScriptOption = script,
            Fixes = fixes ?? new Dictionary<string, string>(),
        });
    }

    private static BuildCheck CheckScene(string key, string value, IEnumerable<string>? included = null, IEnumerable<string>? onDiskOnly = null,
        BuildCatalogue? catalogue = null, string standard = ReferenceOptions.Latest, string script = ReferenceOptions.Exact) =>
        Check(new Dictionary<string, string> { [Scene] = VamJson.Lines((key, value)) }, included, onDiskOnly, catalogue, standard, script);

    /// <summary>The values in a rewritten flat file, in order.</summary>
    private static List<(string Key, string Value)> Values(BuildCheck check, string file = Scene)
    {
        using var doc = JsonDocument.Parse(check.Files.Single(f => f.Path == file).Text);
        return doc.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.GetString()!)).ToList();
    }

    private static string Written(BuildCheck check, string file = Scene) => Values(check, file)[0].Value;

    // ---- Local paths ----

    [Fact]
    public void A_local_file_that_is_included_becomes_SELF()
    {
        var check = CheckScene("faceDiffuseUrl", Skin, included: [Skin]);

        Assert.Equal("SELF:/" + Skin, Written(check));
        Assert.Empty(check.Dependencies);
        Assert.Empty(check.Issues);
        Assert.True(check.Files.Single().Changed);
    }

    [Fact]
    public void A_local_file_that_exists_but_isnt_included_is_a_warning_naming_the_file_and_every_scene_that_uses_it_with_Add_it()
    {
        const string other = "Saves/scene/Alice/Pool.json";
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = VamJson.Lines(("faceDiffuseUrl", Skin)),
            [other] = VamJson.Lines(("torsoDiffuseUrl", Skin)),
        }, onDiskOnly: [Skin]);

        Assert.Equal(Skin, Written(check));
        var issue = Assert.Single(check.Issues);
        Assert.Equal(BuildIssueKinds.NotIncluded, issue.Kind);
        Assert.Equal(BuildRewriter.FixableLocal, issue.Message);
        Assert.Equal(Skin, issue.File);
        Assert.True(issue.CanAdd);
        Assert.Equal([Scene, other], issue.UsedBy);
    }

    [Fact]
    public void A_local_file_that_is_missing_is_broken()
    {
        var check = CheckScene("faceDiffuseUrl", Skin);

        Assert.Equal(Skin, Written(check));
        var issue = Assert.Single(check.Issues);
        Assert.Equal(BuildIssueKinds.MissingFile, issue.Kind);
        Assert.Equal(BuildRewriter.BrokenLocal, issue.Message);
        Assert.False(issue.CanAdd);
    }

    [Theory]
    [InlineData("./Textures/top_D.jpg", "Custom/Clothing/Female/Alice/Top/Textures/top_D.jpg")]
    [InlineData("top_D.jpg", "Custom/Clothing/Female/Alice/Top/top_D.jpg")]
    public void A_path_relative_to_the_files_folder_stays_as_written_even_when_included(string value, string resolved)
    {
        const string vaj = "Custom/Clothing/Female/Alice/Top/Top.vaj";
        var json = new Dictionary<string, string> { [vaj] = VamJson.Lines(("customTexture_MainTex", value)) };

        var included = Check(json, included: [resolved]);
        Assert.Equal(value, Written(included, vaj));
        Assert.Empty(included.Issues);
        Assert.False(included.Files.Single().Changed);

        var notIncluded = Check(json, onDiskOnly: [resolved]);
        Assert.Equal(value, Written(notIncluded, vaj));
        var fixable = Assert.Single(notIncluded.Issues);
        Assert.Equal(BuildRewriter.FixableRelative(resolved), fixable.Message);
        Assert.Equal(resolved, fixable.File);
        Assert.True(fixable.CanAdd);

        var missing = Check(json);
        Assert.Equal(BuildRewriter.BrokenRelative(resolved), Assert.Single(missing.Issues).Message);
    }

    [Fact]
    public void A_local_morph_and_a_local_plugin_become_SELF_when_included()
    {
        const string morph = "Custom/Atom/Person/Morphs/female/Alice/Smile.vmi";
        const string plugin = "Custom/Scripts/Alice/Tool.cs";
        var check = Check(new Dictionary<string, string> { [Scene] = VamJson.Lines(("uid", morph), ("plugin#0", plugin)) }, included: [morph, plugin]);

        Assert.Equal([("uid", "SELF:/" + morph), ("plugin#0", "SELF:/" + plugin)], Values(check));
    }

    // ---- Earlier versions of the package being built ----

    [Theory]
    [InlineData("Alice.Sample.4")]
    [InlineData("Alice.Sample.latest")]
    [InlineData("Alice.Sample.min2")]
    public void An_earlier_version_of_the_package_being_built_becomes_SELF_when_the_file_is_included(string package)
    {
        var check = CheckScene("faceDiffuseUrl", $"{package}:/{Skin}", included: [Skin]);

        Assert.Equal("SELF:/" + Skin, Written(check));
        Assert.Empty(check.Dependencies);
        Assert.Empty(check.Issues);
    }

    [Fact]
    public void An_earlier_version_whose_path_differs_in_case_from_an_included_file_is_a_mismatch_with_Fix_not_Add_it()
    {
        var value = $"Alice.Sample.4:/{Skin.ToLowerInvariant()}";
        var json = new Dictionary<string, string> { [Scene] = VamJson.Lines(("faceDiffuseUrl", value)) };

        var check = Check(json, included: [Skin]);

        Assert.Equal(value, Written(check));
        var issue = Assert.Single(check.Issues);
        Assert.Equal(BuildIssueKinds.CaseMismatch, issue.Kind);
        Assert.Equal(value, issue.Reference);
        Assert.Equal(Skin, issue.FixPath);
        Assert.False(issue.CanAdd);

        var fixedCheck = Check(json, included: [Skin], fixes: new Dictionary<string, string> { [value] = Skin });
        Assert.Equal("SELF:/" + Skin, Written(fixedCheck));
        Assert.Empty(fixedCheck.Issues);
    }

    [Fact]
    public void Add_it_is_never_offered_for_a_file_already_in_the_package()
    {
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = VamJson.Lines(("faceDiffuseUrl", Skin.ToLowerInvariant()), ("torsoDiffuseUrl", $"Alice.Sample.2:/{Skin.ToUpperInvariant()}")),
        }, included: [Skin]);

        Assert.Equal(2, check.Issues.Count);
        Assert.All(check.Issues, i => Assert.False(i.CanAdd));
    }

    [Fact]
    public void An_earlier_version_whose_file_isnt_included_is_fixable_or_broken()
    {
        var notIncluded = CheckScene("faceDiffuseUrl", $"Alice.Sample.4:/{Skin}", onDiskOnly: [Skin]);
        Assert.Equal($"Alice.Sample.4:/{Skin}", Written(notIncluded));
        var fixable = Assert.Single(notIncluded.Issues);
        Assert.Equal(BuildRewriter.FixableOlder, fixable.Message);
        Assert.True(fixable.CanAdd);

        var missing = CheckScene("faceDiffuseUrl", $"Alice.Sample.4:/{Skin}");
        Assert.Equal(BuildRewriter.BrokenOlder, Assert.Single(missing.Issues).Message);
        Assert.Empty(missing.Dependencies);
    }

    [Fact]
    public void The_package_name_is_compared_case_sensitively_like_VaM()
    {
        var check = CheckScene("faceDiffuseUrl", $"alice.sample.4:/{Skin}", included: [Skin]);

        Assert.Equal($"alice.sample.latest:/{Skin}", Written(check));
        Assert.Equal("alice.sample.latest", Assert.Single(check.Dependencies).Key);
    }

    // ---- Outside the VaM folder ----

    [Theory]
    [InlineData("C:/Users/alice/skin_D.png")]
    [InlineData(@"C:\\Users\\alice\\skin_D.png")] // as the JSON text holds it
    [InlineData("Alice.Sample:/skin_D.png")]
    public void A_path_outside_the_VaM_folder_is_broken_and_left_as_written(string value)
    {
        var check = CheckScene("faceDiffuseUrl", value);

        Assert.Equal(value.Replace(@"\\", @"\"), Written(check));
        var issue = Assert.Single(check.Issues);
        Assert.Equal(BuildIssueKinds.Outside, issue.Kind);
        Assert.Equal(BuildRewriter.BrokenOutside, issue.Message);
    }

    // ---- Other packages: the version-option grid ----

    [Theory]
    // .3 with version 3 installed
    [InlineData("3", new[] { 3 }, ReferenceOptions.Latest, "latest", DependencyStatus.Installed)]
    [InlineData("3", new[] { 3 }, ReferenceOptions.Minimum, "min3", DependencyStatus.Installed)]
    [InlineData("3", new[] { 3 }, ReferenceOptions.Exact, "3", DependencyStatus.Installed)]
    // .3 with only version 5 installed
    [InlineData("3", new[] { 5 }, ReferenceOptions.Latest, "latest", DependencyStatus.Installed)]
    [InlineData("3", new[] { 5 }, ReferenceOptions.Minimum, "min5", DependencyStatus.Installed)]
    [InlineData("3", new[] { 5 }, ReferenceOptions.Exact, "3", DependencyStatus.OtherVersion)]
    // .3 with versions 3 and 5: the exact one counts
    [InlineData("3", new[] { 3, 5 }, ReferenceOptions.Minimum, "min3", DependencyStatus.Installed)]
    // .3 not installed
    [InlineData("3", new int[0], ReferenceOptions.Latest, "latest", DependencyStatus.Missing)]
    [InlineData("3", new int[0], ReferenceOptions.Minimum, "min3", DependencyStatus.Missing)]
    [InlineData("3", new int[0], ReferenceOptions.Exact, "3", DependencyStatus.Missing)]
    // .latest: decision 2, Minimum writes the newest installed version, never VaM's .minlatest
    [InlineData("latest", new[] { 2, 4 }, ReferenceOptions.Latest, "latest", DependencyStatus.Installed)]
    [InlineData("latest", new[] { 2, 4 }, ReferenceOptions.Minimum, "min4", DependencyStatus.Installed)]
    [InlineData("latest", new[] { 2, 4 }, ReferenceOptions.Exact, "latest", DependencyStatus.Installed)]
    [InlineData("latest", new int[0], ReferenceOptions.Minimum, "latest", DependencyStatus.Missing)]
    // .min3: decision 2, Minimum keeps .min3, never VaM's .minmin3
    [InlineData("min3", new[] { 3 }, ReferenceOptions.Latest, "latest", DependencyStatus.Installed)]
    [InlineData("min3", new[] { 3 }, ReferenceOptions.Minimum, "min3", DependencyStatus.Installed)]
    [InlineData("min3", new[] { 3 }, ReferenceOptions.Exact, "min3", DependencyStatus.Installed)]
    [InlineData("min3", new[] { 2 }, ReferenceOptions.Minimum, "min3", DependencyStatus.OtherVersion)]
    [InlineData("min3", new int[0], ReferenceOptions.Minimum, "min3", DependencyStatus.Missing)]
    public void A_reference_to_another_package_follows_the_standard_option(string source, int[] installed, string option, string written, string status)
    {
        var catalogue = new BuildCatalogue();
        foreach (var version in installed)
            catalogue.Add("Bob.Hair", version, hasScripts: false, license: "CC BY");

        var check = CheckScene("id", $"Bob.Hair.{source}:/{HairPath}", catalogue: catalogue, standard: option);

        Assert.Equal($"Bob.Hair.{written}:/{HairPath}", Written(check));
        var dependency = Assert.Single(check.Dependencies);
        Assert.Equal($"Bob.Hair.{written}", dependency.Key);
        Assert.Equal("Bob.Hair", dependency.Id);
        Assert.Equal(written, dependency.VersionReference);
        Assert.Equal(status, dependency.Status);
        Assert.Equal([Scene], dependency.UsedBy);
        if (status == DependencyStatus.Missing)
        {
            Assert.Equal("MISSING", dependency.License);
            Assert.Null(dependency.InstalledVersion);
            var issue = Assert.Single(check.Issues);
            Assert.Equal(BuildIssueKinds.MissingPackage, issue.Kind);
            Assert.Equal(BuildRewriter.BrokenPackage, issue.Message);
        }
        else
        {
            Assert.Equal("CC BY", dependency.License);
            Assert.NotNull(dependency.InstalledVersion);
            Assert.Empty(check.Issues);
        }
    }

    [Fact]
    public void A_package_with_scripts_follows_the_script_option()
    {
        var catalogue = new BuildCatalogue().Add("Bob.Tools", 13, hasScripts: true, license: "FC");
        const string value = "Bob.Tools.13:/Custom/Scripts/Bob/Tool.cslist";

        Assert.Equal(value, Written(CheckScene("plugin#0", value, catalogue: catalogue)));
        Assert.Equal("Bob.Tools.latest:/Custom/Scripts/Bob/Tool.cslist", Written(CheckScene("plugin#0", value, catalogue: catalogue, script: ReferenceOptions.Latest)));
        Assert.Equal("Bob.Tools.min13:/Custom/Scripts/Bob/Tool.cslist", Written(CheckScene("plugin#0", value, catalogue: catalogue, script: ReferenceOptions.Minimum)));
        // The package decides, not the reference: a clothing item from a package with a plugin stays exact.
        Assert.Equal("Bob.Tools.13:/" + Top, Written(CheckScene("id", "Bob.Tools.13:/" + Top, catalogue: catalogue)));
    }

    [Fact]
    public void The_script_check_uses_the_exact_version_when_installed_else_the_newest()
    {
        // Version 13 has no scripts, 14 has: a .13 reference follows the standard option, a .12 one the newest's.
        var catalogue = new BuildCatalogue().Add("Bob.Tools", 13).Add("Bob.Tools", 14, hasScripts: true);

        Assert.Equal("Bob.Tools.latest:/" + Top, Written(CheckScene("id", "Bob.Tools.13:/" + Top, catalogue: catalogue)));
        Assert.Equal("Bob.Tools.12:/" + Top, Written(CheckScene("id", "Bob.Tools.12:/" + Top, catalogue: catalogue)));
        // Not installed: no scripts known, so the standard option.
        Assert.Equal("Carol.Tools.latest:/" + Top, Written(CheckScene("id", "Carol.Tools.12:/" + Top, catalogue: catalogue)));
    }

    // ---- Triggers ----

    [Theory]
    [InlineData("clothing:")]
    [InlineData("toggle:")]
    public void A_trigger_target_keeps_its_prefix_and_a_local_item_becomes_SELF(string prefix)
    {
        var check = CheckScene("receiverTargetName", prefix + Top, included: [Top]);

        Assert.Equal(prefix + "SELF:/" + Top, Written(check));
        Assert.Empty(check.Issues);
    }

    [Fact]
    public void A_hair_trigger_on_an_earlier_version_of_the_package_being_built_becomes_SELF()
    {
        const string hair = "Custom/Hair/Female/Alice/Short/Short.vam";
        var check = CheckScene("receiverTargetName", "hair:Alice.Sample.4:/" + hair, included: [hair]);

        Assert.Equal("hair:SELF:/" + hair, Written(check));
        Assert.Empty(check.Dependencies);

        var notIncluded = CheckScene("receiverTargetName", "hair:Alice.Sample.4:/" + hair, onDiskOnly: [hair]);
        Assert.Equal("hair:Alice.Sample.4:/" + hair, Written(notIncluded));
        Assert.Equal(BuildRewriter.FixableOlder, Assert.Single(notIncluded.Issues).Message);
    }

    [Theory]
    [InlineData(ReferenceOptions.Latest)]
    [InlineData(ReferenceOptions.Minimum)]
    [InlineData(ReferenceOptions.Exact)]
    public void A_trigger_on_another_package_is_left_as_written_whatever_the_option_but_recorded(string option)
    {
        var installed = CheckScene("receiverTargetName", "hair:Bob.Hair.3:/" + HairPath, catalogue: new BuildCatalogue().Add("Bob.Hair", 3, license: "CC BY"), standard: option);
        Assert.Equal("hair:Bob.Hair.3:/" + HairPath, Written(installed));
        var dependency = Assert.Single(installed.Dependencies);
        Assert.Equal("Bob.Hair.3", dependency.Key);
        Assert.Equal(DependencyStatus.Installed, dependency.Status);

        var missing = CheckScene("receiverTargetName", "hair:Bob.Hair.3:/" + HairPath, standard: option);
        Assert.Equal("hair:Bob.Hair.3:/" + HairPath, Written(missing));
        Assert.Equal(DependencyStatus.Missing, Assert.Single(missing.Dependencies).Status);
    }

    [Fact]
    public void A_trigger_already_in_SELF_form_comes_out_the_same()
    {
        var check = CheckScene("receiverTargetName", "toggle:SELF:/" + Top, included: [Top]);

        Assert.Equal("toggle:SELF:/" + Top, Written(check));
        Assert.False(check.Files.Single().Changed);
    }

    [Fact]
    public void A_prefix_on_any_other_key_is_not_a_trigger()
    {
        var check = CheckScene("storePath", "clothing:" + Top, included: [Top]);

        Assert.Equal("clothing:" + Top, Written(check));
        Assert.Equal(BuildIssueKinds.MissingFile, Assert.Single(check.Issues).Kind);
    }

    [Fact]
    public void One_package_can_be_two_dependency_keys_a_trigger_exact_and_a_normal_latest()
    {
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = VamJson.Lines(("receiverTargetName", "hair:Bob.Hair.3:/" + HairPath), ("id", "Bob.Hair.3:/" + HairPath)),
        }, catalogue: new BuildCatalogue().Add("Bob.Hair", 3));

        Assert.Equal(["Bob.Hair.3", "Bob.Hair.latest"], check.Dependencies.Select(d => d.Key));
        Assert.All(check.Dependencies, d => Assert.Equal(DependencyStatus.Installed, d.Status));
    }

    // ---- Hair and clothing by uid, presets by name ----

    [Fact]
    public void An_id_equal_to_an_included_items_uid_becomes_its_SELF_path()
    {
        const string vam = "Custom/Hair/Female/Alice/Short Hair/Short Hair.vam";
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = VamJson.Lines(("id", "Alice:Short Hair"), ("internalId", "Alice:Short Hair"), ("id", "Alice:Short HairSim")),
            [vam] = VamJson.Lines(("itemType", "HairFemale"), ("uid", "Alice:Short Hair"), ("displayName", "Short Hair")),
        });

        Assert.Equal([("id", "SELF:/" + vam), ("internalId", "Alice:Short Hair"), ("id", "Alice:Short HairSim")], Values(check));
        // A .vam is copied as it is, not rewritten.
        Assert.DoesNotContain(check.Files, f => f.Path == vam);
    }

    [Fact]
    public void A_presetName_of_the_package_being_built_becomes_SELF_and_another_follows_the_option()
    {
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = VamJson.Lines(
                ("presetName", "Alice.Sample.3:Evening"),
                ("presetName", "Alice.Sample.latest:Morning"),
                ("presetName", "Bob.Looks.2:Evening"),
                ("presetName", "SELF:Night"),
                ("presetName", "Evening"),
                ("presetName", "")),
        }, catalogue: new BuildCatalogue().Add("Bob.Looks", 2, license: "CC BY"));

        Assert.Equal(["SELF:Evening", "SELF:Morning", "Bob.Looks.latest:Evening", "SELF:Night", "Evening", ""], Values(check).Select(v => v.Value));
        var dependency = Assert.Single(check.Dependencies);
        Assert.Equal("Bob.Looks.latest", dependency.Key);
        Assert.Equal(DependencyStatus.Installed, dependency.Status);
    }

    // ---- Keys and values left alone ----

    [Theory]
    [InlineData("name")]
    [InlineData("displayName")]
    [InlineData("audioClip")]
    public void Skipped_keys_are_never_rewritten(string key)
    {
        var check = CheckScene(key, Skin, included: [Skin]);

        Assert.Equal(Skin, Written(check));
        Assert.Empty(check.Issues);
    }

    [Fact]
    public void Values_without_a_listed_extension_are_left_alone()
    {
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = VamJson.Lines(("receiverAtom", "Person#2"), ("id", "Alice:Short Hair"), ("uid", "Smile"), ("storePath", "Custom/Atom/Person/Textures/Alice")),
        });

        Assert.Equal(["Person#2", "Alice:Short Hair", "Smile", "Custom/Atom/Person/Textures/Alice"], Values(check).Select(v => v.Value));
        Assert.Empty(check.Issues);
        Assert.False(check.Files.Single().Changed);
    }

    [Fact]
    public void A_minified_line_has_only_its_first_reference_rewritten_like_VaM()
    {
        const string other = "Custom/Atom/Person/Textures/Alice/skin_N.png";
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = $"{{\"atom\":\"Person\",\"faceDiffuseUrl\":\"{Skin}\",\"faceNormalUrl\":\"{other}\"}}",
        }, included: [Skin, other]);

        Assert.Equal([("atom", "Person"), ("faceDiffuseUrl", "SELF:/" + Skin), ("faceNormalUrl", other)], Values(check));
    }

    [Fact]
    public void A_skipped_key_first_on_a_line_leaves_the_whole_line_alone()
    {
        var check = Check(new Dictionary<string, string>
        {
            [Scene] = $"{{\"name\":\"a.png\",\"faceDiffuseUrl\":\"{Skin}\"}}",
        }, included: [Skin]);

        Assert.Equal(Skin, Values(check)[1].Value);
    }

    // ---- Case and slashes (decision 1) ----

    [Fact]
    public void A_reference_whose_case_differs_is_a_warning_and_Fix_writes_the_real_path()
    {
        var written = Skin.ToLowerInvariant();
        var json = new Dictionary<string, string> { [Scene] = VamJson.Lines(("faceDiffuseUrl", written)) };

        var check = Check(json, included: [Skin]);
        Assert.Equal(written, Written(check));
        var issue = Assert.Single(check.Issues);
        Assert.Equal(BuildIssueKinds.CaseMismatch, issue.Kind);
        Assert.Equal(written, issue.Reference);
        Assert.Equal(Skin, issue.FixPath);
        Assert.False(issue.IsBroken);

        var fixedCheck = Check(json, included: [Skin], fixes: new Dictionary<string, string> { [written] = Skin });
        Assert.Equal("SELF:/" + Skin, Written(fixedCheck));
        Assert.Empty(fixedCheck.Issues);
    }

    [Fact]
    public void A_reference_with_backslashes_is_a_slash_warning_with_the_real_path()
    {
        // The JSON text holds each backslash escaped; the check works on the text, as VaM does.
        var text = Skin.Replace("/", @"\\");
        var check = CheckScene("faceDiffuseUrl", text, included: [Skin]);

        Assert.Equal(Skin.Replace('/', '\\'), Written(check));
        var issue = Assert.Single(check.Issues);
        Assert.Equal(BuildIssueKinds.CaseMismatch, issue.Kind);
        Assert.Equal(text, issue.Reference);
        Assert.Equal(Skin, issue.FixPath);

        var fixedCheck = Check(new Dictionary<string, string> { [Scene] = VamJson.Lines(("faceDiffuseUrl", text)) }, included: [Skin],
            fixes: new Dictionary<string, string> { [text] = Skin });
        Assert.Equal("SELF:/" + Skin, Written(fixedCheck));
    }

    // ---- Idempotence and text format ----

    [Fact]
    public void Rewriting_a_rewritten_file_changes_nothing()
    {
        var catalogue = new BuildCatalogue().Add("Bob.Hair", 3).Add("Bob.Tools", 13, hasScripts: true);
        var json = new Dictionary<string, string>
        {
            [Scene] = VamJson.Lines(
                ("faceDiffuseUrl", Skin),
                ("id", "Bob.Hair.3:/" + HairPath),
                ("plugin#0", "Bob.Tools.13:/Custom/Scripts/Bob/Tool.cslist"),
                ("receiverTargetName", "clothing:" + Top),
                ("presetName", "Bob.Hair.3:Evening")),
        };
        var first = Check(json, included: [Skin, Top], catalogue: catalogue);

        var second = Check(new Dictionary<string, string> { [Scene] = first.Files.Single().Text }, included: [Skin, Top], catalogue: catalogue);

        Assert.Equal(first.Files.Single().Text, second.Files.Single().Text);
        Assert.False(second.Files.Single().Changed);
        Assert.Equal(first.Dependencies.Select(d => d.Key), second.Dependencies.Select(d => d.Key));
    }

    [Fact]
    public void Rewritten_text_has_CRLF_line_endings_a_final_CRLF_and_no_BOM()
    {
        var check = Check(new Dictionary<string, string> { [Scene] = "\uFEFF{ \n   \"faceDiffuseUrl\" : \"" + Skin + "\"\n}" }, included: [Skin]);

        var text = check.Files.Single().Text;
        Assert.Equal("{ \r\n   \"faceDiffuseUrl\" : \"SELF:/" + Skin + "\"\r\n}\r\n", text);
        Assert.Equal(Encoding.UTF8.GetBytes(text), BuildText.Encode(text));
        Assert.Equal("{}", BuildText.Decode([0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}']));
    }

    [Fact]
    public void Only_lower_case_json_vap_and_vaj_files_are_rewritten()
    {
        var text = VamJson.Lines(("faceDiffuseUrl", Skin));
        var check = Check(new Dictionary<string, string>
        {
            ["Saves/scene/Alice/Upper.JSON"] = text,
            ["Custom/Atom/Person/Appearance/Alice/Look.vap"] = text,
            ["Custom/Clothing/Female/Alice/Top/Top.vaj"] = text,
            ["Custom/Scripts/Alice/list.cslist"] = text,
        }, included: [Skin]);

        Assert.Equal(["Custom/Atom/Person/Appearance/Alice/Look.vap", "Custom/Clothing/Female/Alice/Top/Top.vaj"], check.Files.Select(f => f.Path));
    }

    [Fact]
    public void An_unreadable_file_is_reported_and_skipped()
    {
        var check = BuildRewriter.Check(new BuildInput
        {
            Creator = "Alice",
            PackageName = "Sample",
            Files = [Scene],
            ReadText = _ => null,
            Disk = new MemoryVamFiles([Scene]),
        });

        Assert.Empty(check.Files);
        Assert.Equal(BuildIssueKinds.Unreadable, Assert.Single(check.Issues).Kind);
    }

    // ---- The catalogue, the disk and the project ----

    [Fact]
    public void The_catalogue_holds_readable_installed_packages_with_their_scripts_and_licence()
    {
        IndexRecord Record(string name, PackageLocation location, bool scripts = false, bool unreadable = false) => new()
        {
            Path = $@"C:\Lib\{location}\{name}.var",
            Location = location,
            FullName = name,
            Creator = name.Split('.')[0],
            Package = name.Split('.')[1],
            Version = int.Parse(name.Split('.')[2]),
            LicenseType = "CC BY",
            Unreadable = unreadable,
            Security = new SecurityReport { CodeFiles = scripts ? ["Custom/Scripts/Bob/Tool.cs"] : [] },
        };

        var catalogue = BuildCatalogue.FromIndex(
        [
            Record("Bob.Tools.13", PackageLocation.AddonPackages, scripts: true),
            Record("Bob.Tools.14", PackageLocation.Archive, scripts: true),
            Record("Bob.Hair.3", PackageLocation.AddonPackages),
            Record("Bob.Hair.4", PackageLocation.AddonPackages, unreadable: true),
        ]);

        Assert.Equal([(13, true, "CC BY")], catalogue.Versions("bob.tools").Select(v => (v.Version, v.HasScripts, v.License)));
        Assert.Equal([(3, false, "CC BY")], catalogue.Versions("Bob.Hair").Select(v => (v.Version, v.HasScripts, v.License)));
        Assert.Empty(catalogue.Versions("Bob.Looks"));
    }

    [Fact]
    public void The_disk_lookup_finds_files_in_any_case_and_gives_their_real_path()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Path, "Custom", "Atom", "Skin_D.png");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");
        var disk = new DiskVamFiles(temp.Path);

        Assert.Equal("Custom/Atom/Skin_D.png", disk.Find("custom/atom/skin_d.PNG"));
        Assert.Equal("Custom/Atom/Skin_D.png", disk.Find("Custom\\Atom\\Skin_D.png"));
        Assert.Null(disk.Find("Custom/Atom")); // a folder isn't a file
        Assert.Null(disk.Find("Custom/Atom/Other.png"));
        Assert.Null(disk.Find("Saves/x.json"));
    }

    [Fact]
    public void A_project_is_checked_from_disk_and_Add_it_brings_the_files_that_go_with_a_file()
    {
        using var temp = new TempDirectory();
        var vam = temp.Combine("VaM");
        void Write(string relative, string text = "x")
        {
            var path = Path.Combine(vam, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        const string morph = "Custom/Atom/Person/Morphs/female/Alice/Smile.vmi";
        Write(Scene, "\uFEFF" + VamJson.Lines(("faceDiffuseUrl", Skin), ("uid", morph), ("id", "Bob.Hair.3:/" + HairPath)));
        Write(Skin);
        Write(morph);
        Write(morph[..^4] + ".vmb");
        var project = new PackageProject { Creator = "Alice", PackageName = "Sample", Files = [Scene, Skin], StandardReferenceOption = ReferenceOptions.Exact };

        var check = BuildChecker.Run(project, vam, new BuildCatalogue().Add("Bob.Hair", 3));

        Assert.Equal([("faceDiffuseUrl", "SELF:/" + Skin), ("uid", morph), ("id", "Bob.Hair.3:/" + HairPath)], Values(check));
        var issue = Assert.Single(check.Issues);
        Assert.Equal(morph, issue.File);
        Assert.True(issue.CanAdd);
        Assert.Equal([morph, morph[..^4] + ".vmb"], BuildChecker.WithCompanions(vam, morph));
        Assert.Equal(DependencyStatus.Installed, Assert.Single(check.Dependencies).Status);
    }

    [Fact]
    public void The_reference_options_and_fixes_are_saved_with_the_project_and_default_to_VaMs_when_absent()
    {
        using var temp = new TempDirectory();
        var store = new PackageProjectStore(temp.Path);
        var project = PackageProject.New(DateTimeOffset.UnixEpoch);
        project.StandardReferenceOption = ReferenceOptions.Minimum;
        project.ReferenceFixes["custom/a.png"] = "Custom/A.png";
        store.Save(project, DateTimeOffset.UnixEpoch);

        var loaded = Assert.Single(store.LoadAll().Projects);
        Assert.Equal(ReferenceOptions.Minimum, loaded.StandardReferenceOption);
        Assert.Equal(ReferenceOptions.Exact, loaded.ScriptReferenceOption);
        Assert.Equal("Custom/A.png", loaded.ReferenceFixes["custom/a.png"]);

        // A project saved before D17-3 has none of the three.
        File.WriteAllText(store.PathOf("old"), """{ "schemaVersion": 1, "id": "old", "creator": "Alice", "packageName": "Old" }""");
        var old = store.LoadAll().Projects.Single(p => p.Id == "old");
        Assert.Equal(ReferenceOptions.Latest, old.StandardReferenceOption);
        Assert.Equal(ReferenceOptions.Exact, old.ScriptReferenceOption);
        Assert.Empty(old.ReferenceFixes);
    }
}
