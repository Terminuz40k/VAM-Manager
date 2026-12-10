using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MVR.FileManagementSecure;
using UnityEngine;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// The UV set check (Phase 2 T8-3). A generated look's textures are made for one UV set, and a VaM
    /// preset that only sets textures keeps the Person's character, which may use another. Every few
    /// seconds this looks at each Person: when its textures come from a generated look
    /// (Custom/Atom/Person/Textures/VarManager/...) whose job file names a UV set, and the character
    /// uses another, it warns once, naming both, and offers to switch to a character that uses the
    /// look's UV set. It works however the preset was loaded (VaM's own preset menu included).
    /// </summary>
    /// <remarks>
    /// <para>Cheap on a quiet tick: a Person is looked at again only when its character or texture
    /// paths change (read from memory); job files are read only for a texture not seen before, and
    /// what they say is cached, a "no UV set" answer included. A mismatch is shown and logged only
    /// when it has lasted two checks in a row, so a preset still loading doesn't flash a warning.</para>
    /// <para>It also writes which UV set each character uses to Saves/PluginData/VarManager/characters.json
    /// (docs/bridge.md) for the desktop app, once per character selector. Only one instance runs the
    /// check (a static owner): with the plugin loaded twice (session and scene), the second says so.
    /// That guard holds only when VaM compiles both into the same assembly; if it doesn't, each
    /// instance checks on its own. Same old C# as the rest of the plugin.</para>
    /// </remarks>
    public class VarManagerUvCheck
    {
        private const float Interval = 2f;

        /// <summary>Checks in a row a mismatch must last before it is shown and logged.</summary>
        private const int Settle = 2;

        private static readonly string[] Zones = { "face", "torso", "limbs", "genitals" };
        private static readonly string[] Maps = { "Diffuse", "Specular", "Gloss", "Normal", "Decal", "Detail" };

        private static VarManagerUvCheck _owner;
        private static string _charactersWritten;

        private readonly Dictionary<string, PersonState> _persons = new Dictionary<string, PersonState>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _uvSets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<DAZCharacterSelector> _recorded = new HashSet<DAZCharacterSelector>();
        private readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);
        private readonly JSONStorableString _status;
        private float _next;
        private bool _released;
        private string _shown;

        private sealed class PersonState
        {
            public string Signature;
            public string Warning;
            public string LookUvSet;
            public int Checks;
            public bool Logged;
        }

        public VarManagerUvCheck(JSONStorableString status)
        {
            _status = status;
        }

        /// <summary>Called every frame; checks the Persons every <see cref="Interval"/> seconds.</summary>
        public void Tick()
        {
            if (Time.time < _next)
                return;
            _next = Time.time + Interval;
            if (_owner == null || _owner._released)
                _owner = this;
            if (_owner != this)
            {
                Show("UV set check: runs in the other Var Manager plugin loaded in this VaM.");
                return;
            }
            Check();
        }

        /// <summary>The plugin is going away: another instance may take the check over.</summary>
        public void Release()
        {
            _released = true;
            if (_owner == this)
                _owner = null;
        }

        private void Check()
        {
            List<Atom> persons;
            try
            {
                persons = SuperController.singleton.GetAtoms().Where(a => a != null && a.type == "Person").ToList();
            }
            catch (Exception e)
            {
                Once("Var Manager: couldn't list the Persons for the UV set check: " + e.Message);
                return;
            }
            var warnings = new List<string>();
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var atom in persons)
            {
                present.Add(atom.uid);
                try
                {
                    var warning = CheckPerson(atom);
                    if (warning != null)
                        warnings.Add(warning);
                }
                catch (Exception e)
                {
                    Once("Var Manager: UV set check of " + atom.uid + " failed: " + e.Message);
                }
            }
            foreach (var gone in _persons.Keys.Where(k => !present.Contains(k)).ToList())
                _persons.Remove(gone);
            Show(warnings.Count == 0 ? "UV set check: no Person wears a generated look made for another UV set." : string.Join("\n\n", warnings.ToArray()));
        }

        private void Show(string text)
        {
            if (_status == null || text == _shown)
                return;
            _shown = text;
            _status.val = text;
        }

        /// <summary>
        /// The warning to show for one Person, or null. Evaluated again only when its character or
        /// texture paths changed; shown and logged once the mismatch has lasted <see cref="Settle"/> checks.
        /// </summary>
        private string CheckPerson(Atom atom)
        {
            var selector = atom.GetStorableByID("geometry") as DAZCharacterSelector;
            var character = selector == null ? null : selector.selectedCharacter;
            var textures = atom.GetStorableByID("textures");
            if (character == null || textures == null)
            {
                _persons.Remove(atom.uid); // still loading
                return null;
            }
            var urls = new List<string>();
            foreach (var zone in Zones)
            {
                foreach (var map in Maps)
                {
                    var param = textures.GetUrlJSONParam(zone + map + "Url");
                    urls.Add(param == null ? "" : param.val ?? "");
                }
            }
            var signature = (character.displayName ?? "") + "|" + (character.UVname ?? "") + "|" + string.Join("|", urls.ToArray());

            PersonState state;
            if (!_persons.TryGetValue(atom.uid, out state))
            {
                state = new PersonState();
                _persons[atom.uid] = state;
            }
            if (state.Signature != signature)
            {
                state.Signature = signature;
                state.Checks = 0;
                state.Logged = false;
                Record(selector);
                Evaluate(state, atom, selector, character, urls);
            }
            if (state.Warning == null)
                return null;
            if (state.Checks < Settle)
                state.Checks++;
            if (state.Checks < Settle)
                return null;
            if (!state.Logged)
            {
                state.Logged = true;
                SuperController.LogMessage("Var Manager: " + state.Warning);
            }
            return state.Warning;
        }

        private void Evaluate(PersonState state, Atom atom, DAZCharacterSelector selector, DAZCharacter character, List<string> urls)
        {
            state.Warning = null;
            state.LookUvSet = null;
            // Each distinct look folder once, in slot order; the first with a known UV set decides.
            var folders = new List<string>();
            var files = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var url in urls)
            {
                var folder = LookUvSet.GeneratedFolder(url);
                if (folder == null)
                    continue;
                List<string> list;
                if (!files.TryGetValue(folder, out list))
                {
                    list = new List<string>();
                    files[folder] = list;
                    folders.Add(folder);
                }
                list.Add(LookUvSet.FileName(url));
            }
            string lookUvSet = null, look = null;
            foreach (var folder in folders)
            {
                lookUvSet = UvSetOf(folder, files[folder]);
                if (lookUvSet != null)
                {
                    look = folder.Substring(LookUvSet.TexturesRoot.Length);
                    break;
                }
            }
            var personUvSet = character.UVname;
            if (lookUvSet == null || CharacterUvSets.Normalize(personUvSet).Length == 0 || CharacterUvSets.Same(lookUvSet, personUvSet))
                return;
            state.LookUvSet = lookUvSet;
            state.Warning = LookUvSet.Warning(atom.uid, character.displayName, personUvSet, lookUvSet, look, Candidates(selector, lookUvSet, character.isMale));
        }

        /// <summary>
        /// The UV set of the first of <paramref name="files"/> whose job file in <paramref name="folder"/>
        /// names one. Cached per folder and file, a "none" included; the folder's job files are read at
        /// most once per call, and only when a file isn't cached yet.
        /// </summary>
        private string UvSetOf(string folder, List<string> files)
        {
            List<string> jobs = null;
            foreach (var file in files)
            {
                var key = folder + "|" + file;
                string uvSet;
                if (!_uvSets.TryGetValue(key, out uvSet))
                {
                    if (jobs == null)
                        jobs = ReadJobs(folder);
                    uvSet = jobs.Select(j => LookUvSet.FromJob(j, file)).FirstOrDefault(u => u != null);
                    _uvSets[key] = uvSet;
                }
                if (uvSet != null)
                    return uvSet;
            }
            return null;
        }

        private List<string> ReadJobs(string folder)
        {
            var texts = new List<string>();
            try
            {
                if (!FileManagerSecure.DirectoryExists(folder))
                    return texts;
                foreach (var name in FileManagerSecure.GetFiles(folder, "job_*.json"))
                    texts.Add(FileManagerSecure.ReadAllText(Child(folder, name)));
            }
            catch (Exception e)
            {
                Once("Var Manager: couldn't read the job files in " + folder + ": " + e.Message);
            }
            return texts;
        }

        /// <summary>The characters of the Person's gender that use <paramref name="uvSet"/>, by name.</summary>
        private static List<string> Candidates(DAZCharacterSelector selector, string uvSet, bool isMale)
        {
            var known = new List<CharacterUvSet>();
            foreach (var c in AllCharacters(selector))
            {
                if (c.isMale == isMale)
                    known.Add(new CharacterUvSet { Character = c.displayName, UvSet = c.UVname });
            }
            return CharacterUvSets.CharactersFor(known, uvSet);
        }

        private static List<DAZCharacter> AllCharacters(DAZCharacterSelector selector)
        {
            var all = new List<DAZCharacter>();
            if (selector.femaleCharacters != null)
                all.AddRange(selector.femaleCharacters.Where(c => c != null));
            if (selector.maleCharacters != null)
                all.AddRange(selector.maleCharacters.Where(c => c != null));
            return all;
        }

        /// <summary>Writes characters.json once per character selector, when the list differs from what was written last.</summary>
        private void Record(DAZCharacterSelector selector)
        {
            if (_recorded.Contains(selector))
                return;
            var pairs = AllCharacters(selector)
                .Where(c => !string.IsNullOrEmpty(c.displayName))
                .Select(c => new CharacterUvSet { Character = c.displayName, UvSet = c.UVname ?? "", Gender = c.isMale ? CharacterUvSets.Male : CharacterUvSets.Female })
                .ToList();
            if (pairs.Count == 0)
                return; // not loaded yet: tried again on the Person's next change
            if (_recorded.Count > 64)
                _recorded.Clear(); // selectors of Persons long gone
            _recorded.Add(selector);
            var signature = CharacterUvSets.ToJson(pairs, "");
            if (signature == _charactersWritten)
                return;
            _charactersWritten = signature;
            try
            {
                FileManagerSecure.CreateDirectory(PluginQueue.Folder);
                FileManagerSecure.WriteAllText(CharacterUvSets.FilePath,
                    CharacterUvSets.ToJson(pairs, DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)));
            }
            catch (Exception e)
            {
                Once("Var Manager: couldn't write " + CharacterUvSets.FilePath + ": " + e.Message);
            }
        }

        /// <summary>
        /// Switches a warned Person's character to the first one (by name) of its gender that uses the
        /// look's UV set: <paramref name="preferred"/> (the selected Person) when it has a warning, else
        /// the first warned Person by name. Morphs, textures, hair and clothing stay as VaM keeps them
        /// when you pick a character in its Character list.
        /// </summary>
        public void Switch(Atom preferred)
        {
            string uid;
            PersonState state;
            if (preferred != null && _persons.TryGetValue(preferred.uid, out state) && state.Warning != null)
                uid = preferred.uid;
            else
                uid = _persons.Where(p => p.Value.Warning != null).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
            if (uid == null)
            {
                SuperController.LogMessage("Var Manager: no Person wears a generated look made for another UV set; nothing to switch.");
                return;
            }
            var lookUvSet = _persons[uid].LookUvSet;
            var atom = SuperController.singleton.GetAtomByUid(uid);
            var selector = atom == null ? null : atom.GetStorableByID("geometry") as DAZCharacterSelector;
            var current = selector == null ? null : selector.selectedCharacter;
            if (current == null)
            {
                SuperController.LogMessage("Var Manager: " + uid + " has no character loaded yet; try again in a moment.");
                return;
            }
            var name = Candidates(selector, lookUvSet, current.isMale).FirstOrDefault();
            if (name == null)
            {
                SuperController.LogMessage("Var Manager: no character of " + uid + "'s gender uses the UV set \"" + CharacterUvSets.Normalize(lookUvSet) + "\"; pick one in the Character list.");
                return;
            }
            try
            {
                selector.SelectCharacterByName(name, false);
                SuperController.LogMessage("Var Manager: switched " + uid + " from " + current.displayName + " to " + name + ", which uses the UV set \"" + CharacterUvSets.Normalize(lookUvSet) + "\".");
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't switch " + uid + "'s character to " + name + ": " + e.Message);
            }
        }

        private void Once(string message)
        {
            if (_logged.Add(message))
                SuperController.LogError(message);
        }

        /// <summary>A listed name as a full path, whether VaM returned the full path or only the name.</summary>
        private static string Child(string dir, string name)
        {
            var normalized = name.Replace('\\', '/');
            if (normalized.IndexOf(":/", StringComparison.Ordinal) >= 0 || normalized.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                return normalized;
            return dir.TrimEnd('/') + "/" + normalized.TrimStart('/');
        }
    }
}
