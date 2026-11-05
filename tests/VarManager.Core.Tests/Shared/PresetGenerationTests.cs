using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P4-2 and P4-3: where generated presets go, what is skipped, and the summary.</summary>
public class PresetGenerationTests
{
    private static PluginLook Look(int presets = 0) => new() { FullName = "Kestrel.Hana.1", Creator = "Kestrel", Package = "Hana", Version = 1, AppearancePresets = presets };

    [Fact]
    public void Presets_go_to_the_looks_folders_named_after_scene_and_atom()
    {
        var target = PresetGeneration.Target(Look(), "Saves/scene/sub/Hana Beach.json", "Person 2");

        Assert.Equal("Hana Beach / Person 2", target.Label);
        Assert.Equal("Kestrel.Hana.1:/Saves/scene/sub/Hana Beach.json", target.Scene);
        Assert.Equal("Kestrel.Hana.1:/Saves/scene/sub/Hana Beach.jpg", target.SceneImage);
        Assert.Equal("Custom/Atom/Person/Appearance/Kestrel/Hana/Preset_Hana Beach_Person 2.vap", target.Appearance);
        Assert.Equal("Custom/Atom/Person/Appearance/Kestrel/Hana/Preset_Hana Beach_Person 2.jpg", target.Thumbnail);
        Assert.Equal("Custom/Atom/Person/BreastPhysics/Kestrel/Hana/Preset_Hana Beach_Person 2.vap", target.BreastPhysics);
        Assert.Equal("Custom/Atom/Person/GlutePhysics/Kestrel/Hana/Preset_Hana Beach_Person 2.vap", target.GlutePhysics);
        Assert.Equal(target.Appearance, target.Files.First());
        Assert.Equal("Custom/Atom/Person/Appearance/Kestrel/Hana", PresetGeneration.FolderOf(target.Appearance));
    }

    [Theory]
    [InlineData(1, false, false, true)]
    [InlineData(0, true, false, true)]
    [InlineData(0, false, false, false)]
    [InlineData(1, true, true, false)]
    public void Looks_with_a_preset_are_skipped_unless_forced(int presets, bool generated, bool force, bool skip)
    {
        Assert.Equal(skip, PresetGeneration.Skip(Look(presets), generated, force));
    }

    [Fact]
    public void The_summary_says_what_was_written_skipped_and_failed()
    {
        Assert.Equal("Wrote 4 presets for 3 looks.", PresetGeneration.Summary(4, 3, 0, 0, false));
        Assert.Equal("Wrote 1 preset for 1 look. Skipped 2 that already have one. 1 failed (see the message log). Cancelled.", PresetGeneration.Summary(1, 1, 2, 1, true));
        Assert.Equal("Generating presets: 12 of 340 looks", PresetGeneration.Progress(12, 340));
    }
}
