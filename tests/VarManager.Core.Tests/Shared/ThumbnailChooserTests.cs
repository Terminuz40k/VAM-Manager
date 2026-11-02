using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

public class ThumbnailChooserTests
{
    [Fact]
    public void Prefers_the_preset_image_over_the_scene_image()
    {
        string[] entries =
        [
            "meta.json",
            "Saves/scene/Scene.json", "Saves/scene/Scene.jpg",
            "Custom/Atom/Person/Appearance/Me/Look/Preset_Look.vap", "Custom/Atom/Person/Appearance/Me/Look/Preset_Look.jpg",
        ];

        Assert.Equal("Custom/Atom/Person/Appearance/Me/Look/Preset_Look.jpg", ThumbnailChooser.Choose(entries));
    }

    [Fact]
    public void Falls_back_to_the_scene_image()
    {
        string[] entries = ["Saves/scene/B.json", "Saves/scene/B.jpg", "Saves/scene/A.json", "Saves/scene/A.jpg"];

        Assert.Equal("Saves/scene/A.jpg", ThumbnailChooser.Choose(entries));
    }

    [Fact]
    public void Legacy_look_presets_count_as_presets()
    {
        string[] entries = ["Saves/scene/S.json", "Saves/scene/S.jpg", "Saves/Person/appearance/Old.json", "Saves/Person/appearance/Old.jpg"];

        Assert.Equal("Saves/Person/appearance/Old.jpg", ThumbnailChooser.Choose(entries));
    }

    [Fact]
    public void Textures_and_lone_images_are_not_thumbnails()
    {
        string[] entries =
        [
            "Custom/Atom/Person/Textures/Me/skin.jpg",
            "Custom/Atom/Person/Appearance/Me/orphan.jpg",
            "Saves/scene/NoScene.jpg",
            "Custom/Hair/Me/Hair.jpg",
        ];

        Assert.Null(ThumbnailChooser.Choose(entries));
    }

    [Fact]
    public void Matching_is_case_insensitive_and_keeps_the_entry_spelling()
    {
        string[] entries = ["saves/Scene/Night.JSON", "saves/Scene/Night.JPG"];

        Assert.Equal("saves/Scene/Night.JPG", ThumbnailChooser.Choose(entries));
    }

    [Fact]
    public void A_given_item_gets_its_own_image()
    {
        string[] entries =
        [
            "Custom/Atom/Person/Appearance/Me/A.vap", "Custom/Atom/Person/Appearance/Me/A.jpg",
            "Custom/Atom/Person/Appearance/Me/B.vap", "Custom/Atom/Person/Appearance/Me/B.jpg",
            "Custom/Atom/Person/Appearance/Me/C.vap",
        ];

        Assert.Equal("Custom/Atom/Person/Appearance/Me/B.jpg", ThumbnailChooser.Choose(entries, "Custom/Atom/Person/Appearance/Me/B.vap"));
        Assert.Null(ThumbnailChooser.Choose(entries, "Custom/Atom/Person/Appearance/Me/C.vap"));
    }

    [Fact]
    public void No_entries_means_no_thumbnail()
    {
        Assert.Null(ThumbnailChooser.Choose([]));
    }
}
