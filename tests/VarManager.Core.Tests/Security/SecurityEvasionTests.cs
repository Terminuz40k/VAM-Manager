using VarManager.Core.Security;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Security;

/// <summary>
/// U1-4 review: ways to hide code from the rules (interpolation holes, preprocessor lines, calls split
/// over lines, verbatim identifiers, tricky literals) are still caught, on the right line.
/// </summary>
public class SecurityEvasionTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private const string Path = "Custom/Scripts/Synth/P.cs";

    private static IReadOnlyList<SecurityFlag> Scan(params string[] lines) => SecurityScanner.ScanText(Path, string.Join("\n", lines));

    private static SecurityFlag Single(IReadOnlyList<SecurityFlag> flags, string rule) => Assert.Single(flags, f => f.Rule == rule);

    [Fact]
    public void Code_in_an_interpolation_hole_is_code()
    {
        var flags = Scan("var a = 1;", "var s = $\"{Process.Start(p)}\";");

        Assert.Equal(2, Single(flags, "process-start").Line);
    }

    [Fact]
    public void Code_in_a_verbatim_interpolation_hole_is_code_and_nested_strings_close()
    {
        var flags = Scan(
            "var s = $@\"text {{not a hole}} {Process.Start(\"x\" + $\"{y}\")} more",
            "and \"\"quoted\"\" text\";",
            "Application.OpenURL(u);");

        Assert.Equal(1, Single(flags, "process-start").Line);
        Assert.Equal(3, Single(flags, "open-url").Line);
    }

    [Fact]
    public void Doubled_braces_in_an_interpolated_string_are_text()
    {
        var flags = Scan("var s = $\"{{Process.Start}}\";");

        Assert.DoesNotContain(flags, f => f.Rule == "process-start");
    }

    [Fact]
    public void A_quote_on_a_region_line_doesnt_hide_the_code_below()
    {
        var flags = Scan("#region @\"", "System.Diagnostics.Process.Start(\"x\");", "#endregion \"");

        Assert.Equal(2, Single(flags, "process-start").Line);
    }

    [Fact]
    public void A_comment_opener_on_a_region_line_doesnt_hide_the_code_below()
    {
        var flags = Scan("#region /*", "Assembly.Load(bytes);", "#endregion */");

        Assert.Equal(2, Single(flags, "assembly-load").Line);
    }

    [Fact]
    public void A_call_split_over_lines_is_found_on_the_line_it_starts()
    {
        var flags = Scan("var a = 1;", "Process", "    .Start(\"x\");");

        Assert.Equal(2, Single(flags, "process-start").Line);
    }

    [Fact]
    public void Verbatim_identifiers_match_like_plain_ones()
    {
        var flags = Scan("@Process.@Start(\"x\");", "var k = @Registry.CurrentUser;");

        Assert.Equal(1, Single(flags, "process-start").Line);
        Assert.Equal(2, Single(flags, "registry").Line);
    }

    [Fact]
    public void A_new_Process_then_Start_is_possible_malware()
    {
        var flags = Scan("var p = new Process();", "p.StartInfo.FileName = f;", "p.Start();");

        var flag = Single(flags, "process-start");
        Assert.Equal(1, flag.Line);
        Assert.Equal(SecurityVerdict.PossibleMalware, flag.Level);
    }

    [Fact]
    public void A_type_alias_for_Process_is_possible_malware_where_it_is_declared()
    {
        var flags = Scan("using P = System.Diagnostics.Process;", "class C {", "  void Go() { P.Start(\"x\"); }", "}");

        var flag = Single(flags, "process-start");
        Assert.Equal(1, flag.Line);
        Assert.Equal(SecurityVerdict.PossibleMalware, flag.Level);
    }

    [Fact]
    public void A_type_alias_for_ProcessStartInfo_is_possible_malware()
    {
        var flags = Scan("using Info = System.Diagnostics.ProcessStartInfo;", "var i = new Info(\"x\");");

        Assert.Equal(SecurityVerdict.PossibleMalware, Single(flags, "process-start").Level);
    }

    [Fact]
    public void Using_System_Diagnostics_for_a_Stopwatch_is_not_flagged()
    {
        var flags = Scan("using System.Diagnostics;", "var w = Stopwatch.StartNew();", "Debug.Log(w.Elapsed);");

        Assert.Empty(flags);
    }

    [Fact]
    public void A_char_literal_quote_doesnt_open_a_string()
    {
        var flags = Scan("var c = '\"'; Process.Start(\"x\");");

        Assert.Equal(1, Single(flags, "process-start").Line);
    }

    [Fact]
    public void Slashes_in_a_web_address_dont_open_a_comment()
    {
        var flags = Scan("var u = \"http://x\"; Process.Start(u);");

        Assert.Equal(1, Single(flags, "process-start").Line);
    }

    [Fact]
    public void An_escaped_quote_doesnt_end_a_string()
    {
        var flags = Scan("var s = \"say \\\"Process.Start\\\" here\"; Application.OpenURL(s);");

        Assert.DoesNotContain(flags, f => f.Rule == "process-start");
        Assert.Equal(1, Single(flags, "open-url").Line);
    }

    [Fact]
    public void A_cslist_entry_that_isnt_cs_is_suspicious()
    {
        var flags = SecurityScanner.ScanText("Custom/Scripts/Synth/P.cslist", "A.cs\r\n\r\nhelper.txt\r\nB.cs\r\n");

        var flag = Single(flags, "cslist-not-cs");
        Assert.Equal(3, flag.Line);
        Assert.Equal(1, flag.Count);
    }

    [Fact]
    public void A_file_that_takes_too_long_to_check_is_flagged()
    {
        var rules = SecurityRules.Parse("""
            { "version": 1, "codeExtensions": [".cs"], "rules": [
              { "id": "slow", "level": "suspicious", "kind": "pattern", "appliesTo": [".cs"], "scope": "text", "pattern": "(a+)+$", "reason": "Slow." },
              { "id": "unreadable", "level": "suspicious", "kind": "unreadable", "reason": "Unreadable." },
              { "id": "too-large", "level": "suspicious", "kind": "tooLarge", "maxBytes": 1000000, "reason": "Large." },
              { "id": "too-complex", "level": "suspicious", "kind": "tooComplex", "maxMilliseconds": 1, "reason": "Too complex." } ] }
            """);

        var flags = SecurityScanner.ScanText(Path, new string('a', 40) + "!", rules);

        Assert.Contains(flags, f => f.Rule == "too-complex");
    }

    [Fact]
    public void A_locked_package_is_checked_again_on_the_next_refresh()
    {
        var path = new VarBuilder("Synth", "Locked", 1).AddPlugin("P", VarBuilder.HarmlessPlugin).Build(_temp.Path);
        SecurityReport report;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            report = SecurityScanner.ScanFile(path);

        Assert.Equal(SecurityVerdict.Unchecked, report.Verdict);
        Assert.True(new Core.Index.IndexRecord { Path = path, Location = Core.Index.PackageLocation.AddonPackages, Security = report }.NeedsSecurityCheck);

        var damaged = SecurityScanner.ScanFile(new VarBuilder("Synth", "Damaged", 1).AsBrokenZip().Build(_temp.Path));
        Assert.Equal(SecurityVerdict.Unchecked, damaged.Verdict);
        Assert.False(new Core.Index.IndexRecord { Path = path, Location = Core.Index.PackageLocation.AddonPackages, Security = damaged }.NeedsSecurityCheck);
    }
}
