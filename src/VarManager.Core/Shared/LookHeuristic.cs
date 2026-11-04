using System.Collections.Generic;

namespace VarManager.Core.Shared
{
    /// <summary>A manual "look" / "not a look" choice, which wins over the heuristic on every rescan.</summary>
    public enum LookOverride
    {
        None,
        Look,
        NotLook,
    }

    /// <summary>One scene in a package: its Person atoms and its props (null when not known).</summary>
    public sealed class LookScene
    {
        public LookScene(int? persons, int? props)
        {
            Persons = persons;
            Props = props;
        }

        /// <summary>Person atoms; null when the scene's JSON couldn't be read.</summary>
        public int? Persons { get; private set; }

        /// <summary>
        /// Atoms that are neither a Person nor staging (VaM's built-in CoreControl, WindowCamera,
        /// PlayerNavigationPanel and VRController, and lights). Null when not known.
        /// </summary>
        public int? Props { get; private set; }
    }

    /// <summary>What the heuristic looks at in a package.</summary>
    public sealed class LookFacts
    {
        public LookFacts(int appearancePresets, IList<LookScene> scenes)
        {
            AppearancePresets = appearancePresets;
            Scenes = scenes ?? new List<LookScene>();
        }

        public int AppearancePresets { get; private set; }

        public IList<LookScene> Scenes { get; private set; }
    }

    /// <summary>Whether a package is a look, why, and whether a manual override decided it.</summary>
    public sealed class LookVerdict
    {
        public LookVerdict(bool isLook, string reason, bool overridden)
        {
            IsLook = isLook;
            Reason = reason;
            Overridden = overridden;
        }

        public bool IsLook { get; private set; }

        public string Reason { get; private set; }

        public bool Overridden { get; private set; }
    }

    /// <summary>
    /// Decides whether a package is a look (docs/SPEC.md, "Look detection"). The rule:
    /// <list type="number">
    /// <item>A package that ships an appearance preset is a look.</item>
    /// <item>Otherwise a package with scenes is a look when its scenes show people and little else:
    /// every readable scene has 1 to <see cref="MaxPersonsPerScene"/> Person atoms and at most
    /// <see cref="MaxPropsPerScene"/> props. Staging atoms (the camera, lights and VaM's built-in
    /// control atoms) don't count as props. Scenes that couldn't be read are left out, and a
    /// prop count that isn't known yet doesn't count against the package.</item>
    /// <item>Anything else is not a look: no presets and no scenes, a scene without people
    /// (an environment), a crowd, or a full set.</item>
    /// </list>
    /// The limits come from real look packages, whose scenes hold one or two Persons, a few lights
    /// and up to four props (a backdrop, a floor). Hair, clothing, morphs and textures don't count
    /// against a package: looks often bundle them. A manual override wins over all of this.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over simple DTOs, no System.IO, C# 7.3.</remarks>
    public static class LookHeuristic
    {
        public const int MaxPersonsPerScene = 2;

        public const int MaxPropsPerScene = 6;

        /// <summary>The heuristic alone, without overrides.</summary>
        public static LookVerdict Detect(LookFacts facts)
        {
            if (facts.AppearancePresets > 0)
                return Yes(facts.AppearancePresets == 1 ? "Ships an appearance preset" : string.Format("Ships {0} appearance presets", facts.AppearancePresets));
            if (facts.Scenes.Count == 0)
                return No("No appearance preset or scene");

            var readable = 0;
            foreach (var scene in facts.Scenes)
            {
                if (scene.Persons == null)
                    continue;
                readable++;
                var persons = scene.Persons.Value;
                if (persons == 0)
                    return No("Has a scene without a person");
                if (persons > MaxPersonsPerScene)
                    return No(string.Format("Has a scene with {0} people", persons));
                if (scene.Props > MaxPropsPerScene)
                    return No(string.Format("Has a scene with {0} props", scene.Props.Value));
            }
            if (readable == 0)
                return No("Its scenes couldn't be read");
            return Yes(facts.Scenes.Count == 1 ? "A scene with people and little else" : "Scenes with people and little else");
        }

        /// <summary>The verdict with a manual override applied: the override wins.</summary>
        public static LookVerdict Resolve(LookFacts facts, LookOverride manual)
        {
            if (manual == LookOverride.Look)
                return new LookVerdict(true, "Marked as a look", true);
            if (manual == LookOverride.NotLook)
                return new LookVerdict(false, "Marked as not a look", true);
            return Detect(facts);
        }

        private static LookVerdict Yes(string reason)
        {
            return new LookVerdict(true, reason, false);
        }

        private static LookVerdict No(string reason)
        {
            return new LookVerdict(false, reason, false);
        }
    }
}
