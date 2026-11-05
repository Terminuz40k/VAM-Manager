using System.Xml.Linq;

namespace VarManager.Core.Tests;

/// <summary>
/// Guards the dependency and language rules from CLAUDE.md: no runtime NuGet packages,
/// and a plugin-compatible Shared project.
/// </summary>
public class SolutionStructureTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Theory]
    [InlineData("src/VarManager.App/VarManager.App.csproj")]
    [InlineData("src/VarManager.Core/VarManager.Core.csproj")]
    [InlineData("src/VarManager.Core/Shared/VarManager.Core.Shared.csproj")]
    public void Shipped_projects_reference_no_NuGet_packages(string projectPath)
    {
        var project = LoadProject(projectPath);

        var packages = project.Descendants("PackageReference")
            .Select(e => (string?)e.Attribute("Include"))
            .ToList();

        Assert.Empty(packages);
    }

    [Fact]
    public void Shared_build_props_add_no_NuGet_packages()
    {
        var props = XDocument.Load(Path.Combine(RepoRoot, "Directory.Build.props"));

        Assert.Empty(props.Descendants("PackageReference"));
    }

    [Fact]
    public void Shared_project_has_nullable_disabled()
    {
        var project = LoadProject("src/VarManager.Core/Shared/VarManager.Core.Shared.csproj");

        Assert.Equal("disable", Property(project, "Nullable"));
    }

    [Fact]
    public void Shared_project_uses_conservative_language_and_target()
    {
        var project = LoadProject("src/VarManager.Core/Shared/VarManager.Core.Shared.csproj");

        Assert.Equal("7.3", Property(project, "LangVersion"));
        Assert.Equal("netstandard2.0", Property(project, "TargetFramework"));
        Assert.Equal("disable", Property(project, "ImplicitUsings"));
    }

    [Fact]
    public void Shared_sources_avoid_APIs_the_VaM_plugin_sandbox_lacks()
    {
        string[] forbidden = ["System.IO", "System.Text.Json", "async ", "await ", "System.Threading.Tasks", "File.", "Directory."];
        var sources = Directory.GetFiles(Path.Combine(RepoRoot, "src", "VarManager.Core", "Shared"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

        var hits = sources
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(l => !l.Text.TrimStart().StartsWith("//") && !l.Text.TrimStart().StartsWith("///"))
            .Where(l => forbidden.Any(l.Text.Contains))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.Empty(hits);
    }

    // VaM crashed outright compiling the plugin while a raw BOM sat in a char literal; non-ASCII
    // characters in code are written as \u escapes instead. Comments may use them.
    [Fact]
    public void Plugin_sources_keep_code_ASCII()
    {
        var hits = PluginSourceLines()
            .Where(l => l.Text.Split("//")[0].Any(c => c > 0x7F))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.Empty(hits);
    }

    // VaM's plugin compiler crashes VaM outright on any enum, even an unused one (verified in VaM
    // with probe plugins); plugin code uses int constants in a static class instead.
    [Fact]
    public void Plugin_sources_declare_no_enums()
    {
        var hits = PluginSourceLines()
            .Where(l => System.Text.RegularExpressions.Regex.IsMatch(l.Text.Split("//")[0], @"\benum\s+\w+"))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.Empty(hits);
    }

    private static IEnumerable<(string File, int Line, string Text)> PluginSourceLines() =>
        new[] { Path.Combine("src", "VarManager.Core", "Shared"), Path.Combine("src", "VarManager.Plugin") }
            .SelectMany(d => Directory.GetFiles(Path.Combine(RepoRoot, d), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(l => !l.Text.TrimStart().StartsWith("//"));

    [Fact]
    public void Core_project_does_not_compile_Shared_sources_itself()
    {
        var project = LoadProject("src/VarManager.Core/VarManager.Core.csproj");

        Assert.Contains("Shared/**", Property(project, "DefaultItemExcludes"));
    }

    private static XDocument LoadProject(string relativePath) =>
        XDocument.Load(Path.Combine(RepoRoot, relativePath));

    private static string? Property(XDocument project, string name) =>
        project.Descendants(name).Select(e => e.Value.Trim()).FirstOrDefault();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (VarManager.slnx) not found.");
    }
}
