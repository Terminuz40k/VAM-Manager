using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VarManager.Core.Shared
{
    /// <summary>Where the presets made from one Person atom of a look's scene go, and where its thumbnail comes from.</summary>
    public sealed class PresetTarget
    {
        /// <summary>"Hana Beach / Person", for pickers and the review list.</summary>
        public string Label;

        /// <summary>The scene as a VaM path inside the package ("Kestrel.Hana.1:/Saves/scene/Hana Beach.json").</summary>
        public string Scene;

        public string Atom;

        /// <summary>The scene's thumbnail as a VaM path; copied next to the appearance preset.</summary>
        public string SceneImage;

        public string Appearance;
        public string Thumbnail;
        public string BreastPhysics;
        public string GlutePhysics;

        /// <summary>Every file generation may write for this target, appearance first.</summary>
        public IEnumerable<string> Files
        {
            get { return new[] { Appearance, Thumbnail, BreastPhysics, GlutePhysics }; }
        }
    }

    /// <summary>
    /// Planning and reporting for preset generation (P4-2 one look, P4-3 every look without a preset).
    /// The presets themselves come from <see cref="PresetTransform"/>; files go under
    /// Custom/Atom/Person/{Appearance,BreastPhysics,GlutePhysics}/Creator/Package, named
    /// Preset_Scene_Atom, so VaM lists them in its preset menus.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, C# 7.3. The plugin reads the scenes and writes the files.</remarks>
    public static class PresetGeneration
    {
        /// <param name="sceneEntry">The scene inside the package ("Saves/scene/Hana Beach.json").</param>
        public static PresetTarget Target(PluginLook look, string sceneEntry, string atom)
        {
            var entry = (sceneEntry ?? "").Replace('\\', '/').TrimStart('/');
            var file = PresetTransform.FileName(entry, atom);
            var stem = file.Substring(0, file.Length - ".vap".Length);
            var dot = entry.LastIndexOf('.');
            var sceneStem = dot > entry.LastIndexOf('/') ? entry.Substring(0, dot) : entry;
            var name = entry.Substring(entry.LastIndexOf('/') + 1);
            var nameDot = name.LastIndexOf('.');
            var appearance = PresetTransform.Folder(PresetTransform.AppearanceRoot, look.Creator, look.Package) + "/";
            return new PresetTarget
            {
                Label = (nameDot > 0 ? name.Substring(0, nameDot) : name) + " / " + atom,
                Scene = look.FullName + ":/" + entry,
                Atom = atom,
                SceneImage = look.FullName + ":/" + sceneStem + ".jpg",
                Appearance = appearance + file,
                Thumbnail = appearance + stem + ".jpg",
                BreastPhysics = PresetTransform.Folder(PresetTransform.BreastPhysicsRoot, look.Creator, look.Package) + "/" + file,
                GlutePhysics = PresetTransform.Folder(PresetTransform.GlutePhysicsRoot, look.Creator, look.Package) + "/" + file,
            };
        }

        /// <summary>A look that ships a preset is skipped unless forced; so is one that already has this generated preset.</summary>
        public static bool Skip(PluginLook look, bool alreadyGenerated, bool force)
        {
            return !force && (look.AppearancePresets > 0 || alreadyGenerated);
        }

        /// <summary>The folder part of a file path, for creating it before writing.</summary>
        public static string FolderOf(string path)
        {
            var slash = (path ?? "").LastIndexOf('/');
            return slash > 0 ? path.Substring(0, slash) : "";
        }

        /// <summary>"Wrote 4 presets for 3 looks. Skipped 2. 1 failed (see the message log). Cancelled."</summary>
        public static string Summary(int presets, int looks, int skipped, int failed, bool cancelled)
        {
            var text = new StringBuilder("Wrote ").Append(Count(presets, "preset", "presets")).Append(" for ").Append(Count(looks, "look", "looks")).Append('.');
            if (skipped > 0)
                text.Append(" Skipped ").Append(skipped.ToString(CultureInfo.InvariantCulture)).Append(" that already have one.");
            if (failed > 0)
                text.Append(' ').Append(failed.ToString(CultureInfo.InvariantCulture)).Append(" failed (see the message log).");
            if (cancelled)
                text.Append(" Cancelled.");
            return text.ToString();
        }

        /// <summary>"Generating presets: 12 of 340 looks"</summary>
        public static string Progress(int done, int total)
        {
            return "Generating presets: " + done.ToString(CultureInfo.InvariantCulture) + " of " + Count(total, "look", "looks");
        }

        private static string Count(int count, string one, string many)
        {
            return count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);
        }
    }
}
