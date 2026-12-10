using VarManager.Core.Packages;
using VarManager.Core.Security;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Security;

/// <summary>U1-4: each category on synthetic packages, and what a flag says.</summary>
public class SecurityScannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Plugin(string body) =>
        "using UnityEngine;\nnamespace Synthetic\n{\n    public class Thing : MVRScript\n    {\n        public override void Init()\n        {\n"
        + body + "\n        }\n    }\n}\n";

    /// <summary>The line number of <paramref name="body"/>'s first line inside <see cref="Plugin"/>.</summary>
    private const int BodyLine = 8;

    private SecurityReport ScanPackage(VarBuilder builder) => SecurityScanner.ScanFile(builder.Build(_temp.Path));

    [Fact]
    public void The_rules_file_loads_and_every_rule_has_a_reason()
    {
        var rules = SecurityRules.Current;

        Assert.True(rules.Version > 0);
        Assert.Contains(".cs", rules.CodeExtensions);
        Assert.Contains(".cslist", rules.CodeExtensions);
        Assert.Contains(".dll", rules.CodeExtensions);
        Assert.All(rules.Rules, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason)));
        Assert.All(rules.Rules.Where(r => r.Kind == SecurityRule.PatternKind), r => Assert.NotNull(r.Pattern));
        Assert.Equal(rules.Rules.Count, rules.Rules.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void A_package_without_code_has_no_plugins()
    {
        var report = ScanPackage(new VarBuilder("Synth", "Look", 1).AddScene("Look").AddTexture("Skin"));

        Assert.Equal(SecurityVerdict.NoPlugins, report.Verdict);
        Assert.Empty(report.CodeFiles);
        Assert.Empty(report.Flags);
        Assert.Equal(SecurityRules.Current.Version, report.RulesVersion);
    }

    [Fact]
    public void Harmless_plugin_code_is_clean()
    {
        var report = ScanPackage(new VarBuilder("Synth", "Tool", 1)
            .AddPlugin("Hello", VarBuilder.HarmlessPlugin)
            .AddFile("Custom/Scripts/Synth/Hello.cslist", "Hello.cs\n"));

        Assert.Equal(SecurityVerdict.Clean, report.Verdict);
        Assert.Empty(report.Flags);
        Assert.Equal(["Custom/Scripts/Synth/Hello.cs", "Custom/Scripts/Synth/Hello.cslist"], report.CodeFiles);
    }

    [Theory]
    [InlineData("var w = new WWW(\"http://example.invalid\");", "net-www")]
    [InlineData("var r = UnityWebRequest.Get(url);", "net-unitywebrequest")]
    [InlineData("var c = new System.Net.Http.HttpClient();", "net-httpclient")]
    [InlineData("var c = new WebClient();", "net-webclient")]
    [InlineData("var s = new TcpClient(host, 80);", "net-socket")]
    [InlineData("var a = Dns.GetHostAddresses(host);", "net-dns")]
    [InlineData("Application.OpenURL(link);", "open-url")]
    [InlineData("var p = @\"C:\\Users\\someone\\Desktop\\x.txt\";", "drive-path")]
    [InlineData("var p = \"Custom/../../../secret.txt\";", "parent-path")]
    [InlineData("var d = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);", "special-folder")]
    [InlineData("System.IO.File.WriteAllText(p, t);", "system-io")]
    [InlineData("var m = typeof(X).GetMethod(\"Secret\", BindingFlags.NonPublic);", "reflection")]
    [InlineData("var b = Convert.FromBase64String(s);", "base64-decode")]
    [InlineData("int lIlIlIlIl = 3;", "obfuscated-names")]
    public void Risky_code_is_suspicious_and_names_file_line_and_reason(string body, string rule)
    {
        var report = ScanPackage(new VarBuilder("Synth", "Risky", 1).AddPlugin("Risky", Plugin(body)));

        Assert.Equal(SecurityVerdict.Suspicious, report.Verdict);
        var flag = Assert.Single(report.Flags, f => f.Rule == rule);
        Assert.Equal("Custom/Scripts/Synth/Risky.cs", flag.File);
        Assert.Equal(BodyLine, flag.Line);
        Assert.Equal(SecurityRules.Current.Rules.Single(r => r.Id == rule).Reason, flag.Reason);
        Assert.Equal(body, flag.Excerpt);
        Assert.Equal(SecurityVerdict.Suspicious, flag.Level);
    }

    [Theory]
    [InlineData("System.Diagnostics.Process.Start(\"notepad\");", "process-start")]
    [InlineData("var x = \"cmd.exe /c del\";", "shell-command")]
    [InlineData("var k = Registry.CurrentUser.OpenSubKey(\"Software\");", "registry")]
    [InlineData("var a = Assembly.Load(bytes);", "assembly-load")]
    [InlineData("var d = AppDomain.CurrentDomain;", "app-domain")]
    [InlineData("[DllImport(\"user32.dll\")] static extern int MessageBox();", "native-code")]
    [InlineData("var b = new byte[] { 0x4D, 0x5A, 0x90, 0x00 };", "embedded-program")]
    public void Code_that_runs_programs_or_hides_code_is_possible_malware(string body, string rule)
    {
        var report = ScanPackage(new VarBuilder("Synth", "Bad", 1).AddPlugin("Bad", Plugin(body)));

        Assert.Equal(SecurityVerdict.PossibleMalware, report.Verdict);
        var flag = Assert.Single(report.Flags, f => f.Rule == rule);
        Assert.Equal(BodyLine, flag.Line);
        Assert.Equal(SecurityVerdict.PossibleMalware, flag.Level);
        Assert.False(string.IsNullOrWhiteSpace(flag.Reason));
    }

    [Theory]
    [InlineData("using Microsoft.Win32;")]
    [InlineData("using System.Runtime.InteropServices;")]
    [InlineData("  global using Microsoft . Win32 ;")]
    public void A_registry_or_native_import_alone_is_not_flagged(string import)
    {
        // U1-6: IDEs add imports unasked; the registry and native-code rules catch every real use by
        // other patterns, so the import alone doesn't count for them (ignoreImports).
        var source = import + "\n" + Plugin("var x = 1;");
        var report = ScanPackage(new VarBuilder("Synth", "Imports", 1).AddPlugin("Imports", source));

        Assert.Equal(SecurityVerdict.Clean, report.Verdict);
        Assert.Empty(report.Flags);
    }

    [Theory]
    [InlineData("using System.IO;", "new FileInfo(p).Delete();", "system-io")]
    [InlineData("using System.Net;", "var l = new HttpListener();", "net-namespace")]
    [InlineData("using System.Net.Mail;", "var c = new SmtpClient();", "net-namespace")]
    [InlineData("using System.Reflection;", "t.GetField(\"x\").SetValue(o, 1);", "reflection")]
    public void Imports_still_count_for_rules_whose_patterns_rely_on_them(string import, string body, string rule)
    {
        // U1-6 review: these rules catch some uses only through the import, so they keep seeing it.
        var report = ScanPackage(new VarBuilder("Synth", "Relies", 1).AddPlugin("Relies", import + Environment.NewLine + Plugin(body)));

        Assert.Contains(report.Flags, f => f.Rule == rule);
    }

    [Theory]
    [InlineData("using Microsoft.Win32;", "var k = Registry.CurrentUser;", "registry")]
    [InlineData("using R = Microsoft.Win32.Registry;", "var x = 1;", "registry")]
    [InlineData("using static Microsoft.Win32.Registry;", "var x = 1;", "registry")]
    [InlineData("using System.IO;", "File.WriteAllText(\"a\", \"b\");", "system-io")]
    public void Code_that_uses_an_imported_namespace_is_still_flagged(string import, string body, string rule)
    {
        var report = ScanPackage(new VarBuilder("Synth", "Uses", 1).AddPlugin("Uses", import + "\n" + Plugin(body)));

        Assert.Contains(report.Flags, f => f.Rule == rule);
    }

    [Fact]
    public void A_dll_is_at_least_suspicious_and_flagged_as_a_whole_file()
    {
        var report = ScanPackage(new VarBuilder("Synth", "Binary", 1).AddFile("Custom/Scripts/Synth/Helper.dll", [0x4D, 0x5A, 0x90, 0x00]));

        Assert.Equal(SecurityVerdict.Suspicious, report.Verdict);
        var flag = Assert.Single(report.Flags);
        Assert.Equal("dll-file", flag.Rule);
        Assert.Equal("Custom/Scripts/Synth/Helper.dll", flag.File);
        Assert.Equal(0, flag.Line);
        Assert.Equal("the whole file", flag.Where);
    }

    [Fact]
    public void An_exe_or_a_script_is_possible_malware()
    {
        var report = ScanPackage(new VarBuilder("Synth", "Program", 1)
            .AddFile("Custom/Other/setup.exe", [0x4D, 0x5A])
            .AddFile("Custom/Other/run.bat", "del *.*"));

        Assert.Equal(SecurityVerdict.PossibleMalware, report.Verdict);
        Assert.Equal(["program-file", "script-file"], report.Flags.Select(f => f.Rule).Order());
    }

    [Fact]
    public void A_cslist_reaching_outside_its_folder_is_flagged_on_its_line()
    {
        var report = ScanPackage(new VarBuilder("Synth", "List", 1)
            .AddPlugin("A", VarBuilder.HarmlessPlugin)
            .AddFile("Custom/Scripts/Synth/A.cslist", "A.cs\n..\\..\\Other\\B.cs\nHelper.dll\n"));

        Assert.Equal(SecurityVerdict.Suspicious, report.Verdict);
        var parent = Assert.Single(report.Flags, f => f.Rule == "parent-path");
        Assert.Equal("Custom/Scripts/Synth/A.cslist", parent.File);
        Assert.Equal(2, parent.Line);
        Assert.Equal(3, Assert.Single(report.Flags, f => f.Rule == "cslist-not-cs").Line);
    }

    [Fact]
    public void Encoded_blobs_and_very_long_lines_are_suspicious()
    {
        var blob = string.Concat(Enumerable.Repeat("QUJDREVGR0hJSktMTU5PUA", 12));
        var report = ScanPackage(new VarBuilder("Synth", "Packed", 1)
            .AddPlugin("Blob", Plugin($"var s = \"{blob}\";"))
            .AddPlugin("Long", Plugin("var x = 1;" + new string(' ', 10) + string.Concat(Enumerable.Repeat(" x = x + 1;", 100)))));

        Assert.Equal(SecurityVerdict.Suspicious, report.Verdict);
        Assert.Equal("Custom/Scripts/Synth/Blob.cs", Assert.Single(report.Flags, f => f.Rule == "base64-blob").File);
        Assert.Equal("Custom/Scripts/Synth/Long.cs", Assert.Single(report.Flags, f => f.Rule == "long-line").File);
    }

    [Fact]
    public void Comments_and_text_in_strings_dont_count_as_code()
    {
        var body = string.Join('\n',
            "// new WWW(\"http://example.invalid\") is not used here",
            "/* Process.Start(\"x\");",
            "   Assembly.Load(bytes); */",
            "SuperController.LogMessage(\"Visit www.example.invalid or call WebClient support\");",
            "var help = @\"Multi-line text:",
            "  Process.Start and Registry are only words here\";");

        var report = ScanPackage(new VarBuilder("Synth", "Quiet", 1).AddPlugin("Quiet", Plugin(body)));

        Assert.Equal(SecurityVerdict.Clean, report.Verdict);
    }

    [Fact]
    public void Code_after_a_multi_line_string_is_still_checked_on_its_own_line()
    {
        var body = string.Join('\n',
            "var help = @\"line one",
            "line two\";",
            "Application.OpenURL(help);");

        var flag = Assert.Single(SecurityScanner.ScanText("Custom/Scripts/S/P.cs", Plugin(body)));

        Assert.Equal("open-url", flag.Rule);
        Assert.Equal(BodyLine + 2, flag.Line);
    }

    [Fact]
    public void Repeated_matches_in_a_file_are_one_flag_with_every_line_counted()
    {
        var body = string.Join('\n', Enumerable.Range(0, 15).Select(i => $"Application.OpenURL(link{i});"));

        var flag = Assert.Single(SecurityScanner.ScanText("Custom/Scripts/S/P.cs", Plugin(body)));

        Assert.Equal(BodyLine, flag.Line);
        Assert.Equal(15, flag.Count);
        Assert.Equal(SecurityScanner.MaxListedLines, flag.OtherLines!.Count);
        Assert.Equal($"lines {string.Join(", ", Enumerable.Range(BodyLine, 10))} and 5 more", flag.Where);
    }

    [Fact]
    public void The_highest_level_wins()
    {
        var report = ScanPackage(new VarBuilder("Synth", "Mixed", 1)
            .AddPlugin("A", Plugin("Application.OpenURL(link);"))
            .AddPlugin("B", Plugin("System.Diagnostics.Process.Start(\"x\");")));

        Assert.Equal(SecurityVerdict.PossibleMalware, report.Verdict);
        Assert.Equal(2, report.Flags.Count);
    }

    [Fact]
    public void A_damaged_package_is_unchecked_not_clean()
    {
        var report = ScanPackage(new VarBuilder("Synth", "Broken", 1).AsBrokenZip());

        Assert.Equal(SecurityVerdict.Unchecked, report.Verdict);
        Assert.NotNull(report.Error);
        Assert.False(report.IsFlagged);
    }

    [Fact]
    public void The_reader_scans_while_it_has_the_zip_open()
    {
        var path = new VarBuilder("Synth", "Read", 1).AddPlugin("P", Plugin("Application.OpenURL(link);")).Build(_temp.Path);

        var read = VarReader.Read(path);

        Assert.NotNull(read.Security);
        Assert.Equal(SecurityVerdict.Suspicious, read.Security.Verdict);
    }

    [Fact]
    public void A_package_without_meta_json_is_still_checked()
    {
        var path = new VarBuilder("Synth", "NoMeta", 1).WithMetaStyle(MetaStyle.Missing)
            .AddPlugin("P", Plugin("System.Diagnostics.Process.Start(\"x\");")).Build(_temp.Path);

        var read = VarReader.Read(path);

        Assert.False(read.IsReadable);
        Assert.Equal(SecurityVerdict.PossibleMalware, read.Security!.Verdict);
    }

    [Fact]
    public void A_rules_file_with_a_rule_without_reason_is_refused()
    {
        const string json = """
            { "version": 1, "codeExtensions": [".cs"], "rules": [
              { "id": "x", "level": "suspicious", "kind": "pattern", "appliesTo": [".cs"], "pattern": "x", "reason": "" } ] }
            """;

        Assert.Throws<InvalidDataException>(() => SecurityRules.Parse(json));
    }
}
