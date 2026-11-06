using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P6-1: a look's dependencies, installed or missing, and what the archive holds.</summary>
public class LookDependenciesTests
{
    private static PluginLook Look() => new()
    {
        FullName = "Kestrel.Hana.1",
        Dependencies = ["Gale.Bob.3", "Moss.Skin.latest", "Gone.Hair.2"],
        // Missing at any depth; Deep.Morph.1 is needed by one of the dependencies.
        MissingDependencies = ["moss.skin.latest", "Gone.Hair.2", "Deep.Morph.1"],
        RestorableFromArchive = ["Moss.Skin.latest"],
    };

    [Fact]
    public void Each_dependency_says_whether_it_is_installed_in_the_archive_or_missing()
    {
        var all = LookDependencies.For(Look());

        Assert.Equal(["Gale.Bob.3", "Moss.Skin.latest", "Gone.Hair.2", "Deep.Morph.1"], all.Select(d => d.Reference));
        Assert.Equal([DependencyState.Installed, DependencyState.InArchive, DependencyState.Missing, DependencyState.Missing], all.Select(d => d.State));
        Assert.Equal([true, true, true, false], all.Select(d => d.Direct));
    }

    [Fact]
    public void Only_the_looks_own_missing_dependencies_can_be_stripped()
    {
        Assert.Equal(["Moss.Skin.latest", "Gone.Hair.2"], LookDependencies.Strippable(Look()));
    }

    [Fact]
    public void What_the_archive_lacks_is_what_the_hub_must_supply()
    {
        Assert.Equal(["Gone.Hair.2", "Deep.Morph.1"], LookDependencies.NotInArchive(Look()));
    }

    [Fact]
    public void The_detail_text_lists_every_dependency_with_its_state()
    {
        Assert.Equal(
            "Dependencies: 3, 3 missing\n  Installed:  Gale.Bob.3\n  Missing, in archive:  Moss.Skin.latest\n  Missing, not in archive:  Gone.Hair.2"
            + "\n  Missing, not in archive:  Deep.Morph.1 (needed by a dependency)",
            LookDependencies.Text(Look()));
        Assert.Equal("Dependencies: none", LookDependencies.Text(new PluginLook()));
        Assert.Equal("Dependencies: 1, all installed\n  Installed:  Gale.Bob.3", LookDependencies.Text(new PluginLook { Dependencies = ["Gale.Bob.3"] }));
    }
}
