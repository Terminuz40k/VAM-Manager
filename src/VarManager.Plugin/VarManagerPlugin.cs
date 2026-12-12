using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MVR.FileManagementSecure;
using UnityEngine;
using UnityEngine.UI;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// Var Manager inside VaM: a session plugin that reads the index the desktop app writes to
    /// Saves/PluginData/VarManager/index.json (docs/bridge.md) and shows the looks as a paged grid of
    /// thumbnails (P2-2), narrowed and ordered with the look browser's filters (P2-1). Favorites,
    /// ratings and tags go to the desktop app through the queue (P2-3).
    /// </summary>
    /// <remarks>
    /// Compiled by VaM's plugin compiler together with the plugin-compatible sources in Shared/, so
    /// it sticks to the same old C# (see CLAUDE.md, "Shared code constraints"). The left column holds
    /// the controls and the selected look; the right column holds the tiles.
    /// </remarks>
    public class VarManagerPlugin : MVRScript
    {
        public const string IndexPath = "Saves/PluginData/VarManager/index.json";

        private const string Any = "(any)";
        private const float TileHeight = 300f;

        private static readonly List<string> SortNames = new List<string> { "Favorites first", "Name", "Rating", "Size" };
        private static readonly List<string> RatingNames = new List<string> { "No rating", "1", "2", "3", "4", "5" };

        private readonly LookQuery _query = new LookQuery();
        private readonly List<UIDynamicButton> _tiles = new List<UIDynamicButton>();
        private readonly PluginLook[] _tileLooks = new PluginLook[LookTile.PageSize];
        private readonly Dictionary<string, string> _images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _generated = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private JSONStorableString _status;
        private JSONStorableString _detail;
        private JSONStorableString _search;
        private JSONStorableString _tagInput;
        private JSONStorableStringChooser _tagFilter;
        private JSONStorableStringChooser _collectionFilter;
        private JSONStorableStringChooser _rating;
        private JSONStorableStringChooser _presetChooser;
        private List<LookChoice> _presets = new List<LookChoice>();
        private JSONStorableStringChooser _sceneChooser;
        private List<LookChoice> _scenes = new List<LookChoice>();
        private const string EveryPerson = "Every Person";
        private JSONStorableStringChooser _personChooser;
        private List<PresetTarget> _targets = new List<PresetTarget>();
        private readonly Dictionary<string, List<PresetTarget>> _targetCache = new Dictionary<string, List<PresetTarget>>(StringComparer.OrdinalIgnoreCase);
        private bool _force;
        private bool _bulkRunning;
        private bool _cancel;
        private string _lastRun;
        private string _newNotice = "";
        private JSONStorableString _hubList;
        private JSONStorableStringChooser _reviewChooser;
        private readonly List<PresetTarget> _written = new List<PresetTarget>();
        private readonly List<string> _writtenFor = new List<string>();
        private IDictionary<string, IDictionary<string, object>> _physicsDefaults;
        private readonly Dictionary<string, string> _physicsText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _physicsBadge = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private PluginIndex _index;
        private VarManagerUvCheck _uvCheck;
        private List<PluginLook> _shown = new List<PluginLook>();
        private PluginLook _selected;
        private int _page;
        private int _pages = 1;

        public PluginIndex Index
        {
            get { return _index; }
        }

        public override void Init()
        {
            try
            {
                BuildControls();
                BuildTiles();
                LoadPhysicsDefaults();
                Reload();
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: " + e);
            }
        }

        /// <summary>Unity calls this every frame; the UV set check (T8-3) runs every few seconds.</summary>
        public void Update()
        {
            if (_uvCheck != null)
                _uvCheck.Tick();
        }

        /// <summary>Unity calls this when the plugin is removed: another instance may run the UV set check.</summary>
        public void OnDestroy()
        {
            if (_uvCheck != null)
                _uvCheck.Release();
        }

        private void BuildControls()
        {
            _status = new JSONStorableString("Status", "");
            CreateTextField(_status).height = 150f;
            _search = new JSONStorableString("Search", "", (string text) =>
            {
                _query.Search = text ?? "";
                _page = 0;
                Show();
            });
            InputFor(_search, "Search");
            CreateToggle(new JSONStorableBool("Favorites only", false, (bool on) => { _query.FavoritesOnly = on; _page = 0; Show(); }));
            CreateToggle(new JSONStorableBool("No preset only", false, (bool on) => { _query.NoPresetOnly = on; _page = 0; Show(); }));
            CreateToggle(new JSONStorableBool("Missing dependencies only", false, (bool on) => { _query.MissingDependenciesOnly = on; _page = 0; Show(); }));
            CreateToggle(new JSONStorableBool("Include looks that aren't installed", false, (bool on) => { _query.IncludeNotInstalled = on; _page = 0; Show(); }));
            CreatePopup(new JSONStorableStringChooser("Sort", SortNames, SortNames[0], "Sort", (string name) =>
            {
                var at = SortNames.IndexOf(name);
                _query.Sort = at < 0 ? LookSort.Favorites : at;
                _page = 0;
                Show();
            }));
            _tagFilter = new JSONStorableStringChooser("Tag", new List<string> { Any }, Any, "Tag", (string tag) =>
            {
                _query.Tag = tag == Any ? null : tag;
                _page = 0;
                Show();
            });
            CreateScrollablePopup(_tagFilter);
            _collectionFilter = new JSONStorableStringChooser("Collection", new List<string> { Any }, Any, "Collection", (string name) =>
            {
                _query.Collection = name == Any ? null : name;
                _page = 0;
                Show();
            });
            CreateScrollablePopup(_collectionFilter);
            CreateButton("Previous page").button.onClick.AddListener(() => Turn(-1));
            CreateButton("Next page").button.onClick.AddListener(() => Turn(1));
            CreateButton("Reload Var Manager's index").button.onClick.AddListener(Reload);

            _detail = new JSONStorableString("Look", "");
            CreateTextField(_detail).height = 420f;
            _presetChooser = new JSONStorableStringChooser("Preset", new List<string>(), "", "Preset");
            CreateScrollablePopup(_presetChooser);
            CreateButton("Apply to selected Person").button.onClick.AddListener(ApplyToSelected);
            CreateButton("Add as a new Person").button.onClick.AddListener(() => StartCoroutine(AddPerson()));
            _sceneChooser = new JSONStorableStringChooser("Scene", new List<string>(), "", "Scene");
            CreateScrollablePopup(_sceneChooser);
            CreateButton("Open scene").button.onClick.AddListener(OpenScene);
            CreateButton("Read physics defaults from a Person").button.onClick.AddListener(() => ReadPhysicsDefaults(true));
            // Optional (T2-5): only for checking a VaM UV set against its .dsf with vmtex mesh compare.
            CreateButton("Dump Person mesh (UV check, optional)").button.onClick.AddListener(() => VarManagerMeshDump.Dump(TargetPerson()));
            // Optional (T11-8e): the genitals graft mesh, for checking the genitals template with vmtex mesh graft-compare.
            CreateButton("Dump genitals graft mesh (optional)").button.onClick.AddListener(() => VarManagerMeshDump.DumpGraft(TargetPerson()));

            // T8-3: warns when a Person wears a generated look made for another UV set than its character's.
            var uvStatus = new JSONStorableString("UV set check", "");
            CreateTextField(uvStatus).height = 160f;
            _uvCheck = new VarManagerUvCheck(uvStatus);
            CreateButton("Switch character to the look's UV set").button.onClick.AddListener(() => _uvCheck.Switch(TargetPerson()));

            // Preset generation (P4-2): from a Person atom in one of the look's scenes.
            _personChooser = new JSONStorableStringChooser("Make a preset from", new List<string>(), "", "Make a preset from");
            CreateScrollablePopup(_personChooser);
            CreateToggle(new JSONStorableBool("Even if the look has a preset", false, (bool on) => { _force = on; }));
            CreateButton("Generate preset").button.onClick.AddListener(GenerateForSelected);

            // Bulk generation and review (P4-3).
            CreateButton("Generate presets for every look without one").button.onClick.AddListener(() =>
            {
                if (!_bulkRunning)
                    StartCoroutine(GenerateAll());
            });
            CreateButton("Cancel generation").button.onClick.AddListener(() => { _cancel = true; });
            _reviewChooser = new JSONStorableStringChooser("Generated this session", new List<string>(), "", "Generated this session");
            CreateScrollablePopup(_reviewChooser);
            CreateButton("Delete the picked generated preset").button.onClick.AddListener(DeleteGenerated);
            CreateButton("Favorite / unfavorite").button.onClick.AddListener(ToggleFavorite);
            _rating = new JSONStorableStringChooser("Rating", RatingNames, RatingNames[0], "Rating", (string name) =>
            {
                var rating = RatingNames.IndexOf(name);
                if (_selected == null || rating < 0 || rating == _selected.Rating)
                    return;
                var request = PluginQueue.NewRequest(PluginQueue.RatingType, _selected.PackageId, DateTimeOffset.Now);
                request.Rating = rating;
                Queue(request);
            });
            CreatePopup(_rating);
            _tagInput = new JSONStorableString("Tag to add or remove", "");
            InputFor(_tagInput, "Tag to add or remove");
            CreateButton("Add tag").button.onClick.AddListener(() => QueueTag(PluginQueue.AddTag));
            CreateButton("Remove tag").button.onClick.AddListener(() => QueueTag(PluginQueue.RemoveTag));

            // Handed to the desktop app, which stages them on its Pending screen (P6-2).
            CreateButton("Fetch missing from archive").button.onClick.AddListener(FetchMissing);
            CreateButton("Strip missing dependencies").button.onClick.AddListener(StripMissing);
            CreateButton("De-bloat").button.onClick.AddListener(() =>
            {
                if (_selected != null)
                    Queue(PluginQueue.NewRequest(PluginQueue.Debloat, _selected.FullName, DateTimeOffset.Now));
            });

            // What the archive can't supply goes to VaM's Hub downloader, or into a list to copy (P6-3).
            CreateButton("Download missing from the Hub").button.onClick.AddListener(DownloadFromHub);
            _hubList = new JSONStorableString("Not in the archive", "");
            InputFor(_hubList, "Not in the archive (to copy)");
        }

        /// <summary>A one-line text field you can type in.</summary>
        private void InputFor(JSONStorableString storable, string label)
        {
            CreateTextField(new JSONStorableString(label + " label", label)).height = 40f;
            var field = CreateTextField(storable);
            field.height = 50f;
            field.backgroundColor = Color.white;
            var input = field.gameObject.AddComponent<InputField>();
            input.textComponent = field.UItext;
            storable.inputField = input;
        }

        private void BuildTiles()
        {
            for (var i = 0; i < LookTile.PageSize; i++)
            {
                var tile = CreateButton("", true);
                tile.height = TileHeight;
                tile.buttonImage.preserveAspect = true;
                tile.buttonText.alignment = TextAnchor.LowerCenter;
                var slot = i;
                tile.button.onClick.AddListener(() => Select(_tileLooks[slot]));
                _tiles.Add(tile);
            }
        }

        /// <summary>Reads index.json again; the desktop app rewrites it after every Refresh.</summary>
        public void Reload()
        {
            _images.Clear();
            _generated.Clear();
            if (!FileManagerSecure.FileExists(IndexPath))
            {
                _index = null;
                _status.val = "No index from Var Manager yet.\nStart the Var Manager desktop app and press Refresh; it writes " + IndexPath + ".";
                Show();
                return;
            }

            _index = BridgeIndexReader.Parse(FileManagerSecure.ReadAllText(IndexPath));
            // Changes made in VaM that the desktop app hasn't applied yet show at once (P2-3).
            if (_index.Error == null && FileManagerSecure.FileExists(PluginQueue.QueuePath))
            {
                var done = FileManagerSecure.FileExists(PluginQueue.DonePath) ? FileManagerSecure.ReadAllText(PluginQueue.DonePath) : "";
                PluginQueue.ShowPending(_index, PluginQueue.Pending(FileManagerSecure.ReadAllText(PluginQueue.QueuePath), done));
            }
            if (_index.Error == null)
            {
                CheckNewPackages();
                Choices(_tagFilter, _index.Tags);
                Choices(_collectionFilter, _index.Collections);
                // Keep the selection across a reload; the look object is a new one.
                _selected = _selected == null ? null : LookFilter.OnePerPackage(_index.Looks)
                    .FirstOrDefault(l => string.Equals(l.PackageId, _selected.PackageId, StringComparison.OrdinalIgnoreCase));
                LoadChoices();
            }
            Show();
        }

        /// <summary>
        /// Counts packages VaM has that the index doesn't (P2-4): the .var files under AddonPackages, or,
        /// if VaM won't list that folder to a plugin, the packages behind its Saves and Custom shortcuts.
        /// </summary>
        private void CheckNewPackages()
        {
            _newNotice = "";
            if (!_index.ListsInstalledPackages)
            {
                _newNotice = "Update the Var Manager desktop app to see new packages here.";
                return;
            }
            var names = new List<string>();
            try
            {
                CollectPackages("AddonPackages", names, 0);
            }
            catch (Exception e)
            {
                SuperController.LogMessage("Var Manager: couldn't list AddonPackages (" + e.Message + "); using VaM's package shortcuts.");
            }
            if (names.Count == 0)
            {
                try
                {
                    foreach (var dir in new[] { "Saves", "Custom" })
                    {
                        foreach (var shortCut in FileManagerSecure.GetShortCutsForDirectory(dir))
                        {
                            if (!string.IsNullOrEmpty(shortCut.package))
                                names.Add(shortCut.package);
                        }
                    }
                }
                catch (Exception e)
                {
                    SuperController.LogMessage("Var Manager: couldn't ask VaM for its packages: " + e.Message);
                }
            }
            _newNotice = NewPackages.Notice(NewPackages.Find(names, _index).Count);
        }

        private static void CollectPackages(string dir, List<string> into, int depth)
        {
            if (depth > 8 || !FileManagerSecure.DirectoryExists(dir))
                return;
            foreach (var file in FileManagerSecure.GetFiles(dir, "*.var"))
                into.Add(file);
            foreach (var sub in FileManagerSecure.GetDirectories(dir))
                CollectPackages(Child(dir, sub), into, depth + 1);
        }

        private static void Choices(JSONStorableStringChooser chooser, List<string> names)
        {
            var choices = new List<string> { Any };
            choices.AddRange(names);
            chooser.choices = choices;
            if (!choices.Contains(chooser.val))
                chooser.val = Any;
        }

        /// <summary>Shows the counts, the current page of tiles and the selected look.</summary>
        private void Show()
        {
            if (_status == null || _tiles.Count == 0)
                return;
            if (_index == null || _index.Error != null)
            {
                if (_index != null)
                    _status.val = _index.Error;
                _shown = new List<PluginLook>();
                ShowTiles();
                ShowDetail();
                return;
            }

            // Counted per package, as the grid shows them (P2-5).
            var packages = LookFilter.OnePerPackage(_index.Looks);
            var installed = packages.Count(l => l.Installed);
            var withoutPreset = packages.Count(l => l.NeedsPreset && !HasGenerated(l));
            var missing = packages.Count(l => l.MissingDependencies.Count > 0);
            _shown = LookFilter.Apply(_index.Looks, _query, HasGenerated);
            LookFilter.Page(_shown, _page, LookTile.PageSize, out _pages);
            _page = Math.Min(Math.Max(0, _page), _pages - 1);
            _status.val = string.Format(
                "{0} looks ({1} installed) from Var Manager, exported {2}.\n{3} have no appearance preset; {4} are missing dependencies.\nShowing {5}. {6}.",
                packages.Count, installed, _index.ExportedAt, withoutPreset, missing, LookFilter.Summary(_shown.Count, installed), LookTile.PageText(_page, _pages))
                + (_lastRun == null ? "" : "\nLast generation: " + _lastRun)
                + (_newNotice.Length == 0 ? "" : "\n" + _newNotice);
            ShowTiles();
            ShowDetail();
        }

        private void Turn(int by)
        {
            _page = Math.Min(Math.Max(0, _page + by), _pages - 1);
            Show();
        }

        private void ShowTiles()
        {
            int pages;
            var page = LookFilter.Page(_shown, _page, LookTile.PageSize, out pages);
            for (var i = 0; i < _tiles.Count; i++)
            {
                var tile = _tiles[i];
                var look = i < page.Count ? page[i] : null;
                _tileLooks[i] = look;
                tile.gameObject.SetActive(look != null);
                if (look == null)
                    continue;
                string physics;
                tile.label = LookTile.Text(look, PresetOf(look)) + (_physicsBadge.TryGetValue(look.FullName, out physics) ? " \u00b7 " + physics : "");
                tile.buttonImage.sprite = null;
                tile.buttonColor = Color.gray;
                tile.textColor = Color.white;
                LoadImage(i, look);
            }
        }

        private int PresetOf(PluginLook look)
        {
            return LookTile.Preset(look, HasGenerated(look));
        }

        /// <summary>True when P4 wrote presets for the look into Custom/Atom/Person/Appearance/Creator/Package.</summary>
        private bool HasGenerated(PluginLook look)
        {
            if (look.AppearancePresets > 0)
                return false;
            bool found;
            if (_generated.TryGetValue(look.PackageId ?? "", out found))
                return found;
            found = false;
            try
            {
                var folder = PresetTransform.Folder(PresetTransform.AppearanceRoot, look.Creator, look.Package);
                found = FileManagerSecure.DirectoryExists(folder) && FileManagerSecure.GetFiles(folder, "*.vap").Length > 0;
            }
            catch (Exception e)
            {
                SuperController.LogMessage("Var Manager: couldn't look for generated presets of " + look.FullName + ": " + e.Message);
            }
            _generated[look.PackageId ?? ""] = found;
            return found;
        }

        /// <summary>Loads the tile's thumbnail through VaM's image loader, which caches thumbnails itself.</summary>
        private void LoadImage(int slot, PluginLook look)
        {
            var path = ImageOf(look);
            if (path == null)
                return;
            Texture2D texture;
            if (_textures.TryGetValue(path, out texture) && texture != null)
            {
                ShowImage(_tiles[slot], texture);
                return;
            }
            if (_textures.Count > 4 * LookTile.PageSize)
                _textures.Clear();
            var queued = new ImageLoaderThreaded.QueuedImage();
            queued.imgPath = path;
            queued.isThumbnail = true;
            queued.callback = (ImageLoaderThreaded.QueuedImage done) =>
            {
                if (done.hadError || done.tex == null)
                    return;
                _textures[path] = done.tex;
                // The tile may show another look by now.
                if (_tileLooks[slot] == look)
                    ShowImage(_tiles[slot], done.tex);
            };
            ImageLoaderThreaded.singleton.QueueThumbnail(queued);
        }

        private static void ShowImage(UIDynamicButton tile, Texture2D texture)
        {
            tile.buttonImage.sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            tile.buttonColor = Color.white;
        }

        /// <summary>The look's image path, from the files in its preset and scene folders; null when it has none.</summary>
        private string ImageOf(PluginLook look)
        {
            string path;
            if (_images.TryGetValue(look.FullName, out path))
                return path;
            path = null;
            try
            {
                var entries = new List<string>();
                foreach (var folder in LookTile.ImageFolders)
                    Collect(look.FullName + ":/" + folder, entries, 0);
                path = LookTile.Images(look, entries.Select(LookTile.Entry)).FirstOrDefault(p => FileManagerSecure.FileExists(p));
            }
            catch (Exception e)
            {
                SuperController.LogMessage("Var Manager: couldn't find an image for " + look.FullName + ": " + e.Message);
            }
            _images[look.FullName] = path;
            return path;
        }

        /// <summary>Every file under <paramref name="dir"/>, a few folders deep.</summary>
        private static void Collect(string dir, List<string> into, int depth)
        {
            if (depth > 6 || !FileManagerSecure.DirectoryExists(dir))
                return;
            foreach (var file in FileManagerSecure.GetFiles(dir))
                into.Add(Child(dir, file));
            foreach (var sub in FileManagerSecure.GetDirectories(dir))
                Collect(Child(dir, sub), into, depth + 1);
        }

        /// <summary>A listed name as a full path, whether VaM returned the full path or only the name.</summary>
        private static string Child(string dir, string name)
        {
            var normalized = name.Replace('\\', '/');
            if (normalized.IndexOf(":/", StringComparison.Ordinal) >= 0 || normalized.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                return normalized;
            return dir.TrimEnd('/') + "/" + normalized.TrimStart('/');
        }

        private void Select(PluginLook look)
        {
            if (look == null)
                return;
            _selected = look;
            LoadChoices();
            ShowDetail();
        }

        /// <summary>The selected look's presets for the picker: shipped ones in the package, then generated ones (P4).</summary>
        private void LoadChoices()
        {
            _presets = new List<LookChoice>();
            if (_selected != null)
            {
                try
                {
                    var entries = new List<string>();
                    Collect(_selected.FullName + ":/" + PresetTransform.AppearanceRoot, entries, 0);
                    var generated = new List<string>();
                    Collect(PresetTransform.Folder(PresetTransform.AppearanceRoot, _selected.Creator, _selected.Package), generated, 0);
                    _presets = LookPresets.Presets(_selected, entries.Select(LookTile.Entry), generated);
                }
                catch (Exception e)
                {
                    SuperController.LogMessage("Var Manager: couldn't list the presets of " + _selected.FullName + ": " + e.Message);
                }
            }
            var labels = LookPresets.Labels(_presets);
            _presetChooser.choices = labels;
            _presetChooser.valNoCallback = labels.Count > 0 ? labels[0] : "";

            _scenes = _selected == null ? new List<LookChoice>() : LookPresets.Scenes(_selected);
            var scenes = LookPresets.Labels(_scenes);
            _sceneChooser.choices = scenes;
            _sceneChooser.valNoCallback = scenes.Count > 0 ? scenes[0] : "";

            _targets = _selected == null || !_selected.Installed ? new List<PresetTarget>() : TargetsOf(_selected);
            var persons = _targets.Select(t => t.Label).ToList();
            if (persons.Count > 1)
                persons.Insert(0, EveryPerson);
            _personChooser.choices = persons;
            _personChooser.valNoCallback = persons.Count > 0 ? persons[0] : "";
        }

        /// <summary>One target per Person atom in each of the look's scenes, read once per look.</summary>
        private List<PresetTarget> TargetsOf(PluginLook look)
        {
            List<PresetTarget> targets;
            if (_targetCache.TryGetValue(look.FullName, out targets))
                return targets;
            targets = new List<PresetTarget>();
            foreach (var scene in look.Scenes)
            {
                if (string.IsNullOrEmpty(scene.Path) || scene.Persons == 0)
                    continue;
                try
                {
                    var json = FileManagerSecure.ReadAllText(look.FullName + ":/" + scene.Path);
                    foreach (var atom in PresetTransform.PersonAtoms(json))
                        targets.Add(PresetGeneration.Target(look, scene.Path, atom));
                }
                catch (Exception e)
                {
                    SuperController.LogMessage("Var Manager: couldn't read " + look.FullName + ":/" + scene.Path + ": " + e.Message);
                }
            }
            _targetCache[look.FullName] = targets;
            return targets;
        }

        private void GenerateForSelected()
        {
            if (_selected == null)
            {
                SuperController.LogMessage("Var Manager: click a look first.");
                return;
            }
            if (_targets.Count == 0)
            {
                SuperController.LogMessage("Var Manager: " + _selected.FullName + (_selected.Installed ? " has no Person atom in its scenes." : " isn't installed, so VaM can't read its scenes."));
                return;
            }
            var picked = _personChooser.val == EveryPerson ? _targets : _targets.Where(t => t.Label == _personChooser.val).ToList();
            int written = 0, skipped = 0, failed = 0;
            foreach (var target in picked)
            {
                if (PresetGeneration.Skip(_selected, FileManagerSecure.FileExists(target.Appearance), _force))
                {
                    skipped++;
                    continue;
                }
                if (WritePresets(_selected, target))
                    written++;
                else
                    failed++;
            }
            if (written > 0)
                ShowReview();
            SuperController.LogMessage("Var Manager: " + PresetGeneration.Summary(written, written > 0 ? 1 : 0, skipped, failed, false)
                + (skipped > 0 && !_force ? " Tick \"Even if the look has a preset\" to write it anyway." : ""));
            Generated(_selected);
        }

        /// <summary>Writes the appearance preset, the physics presets the atom has, and the scene's thumbnail.</summary>
        private bool WritePresets(PluginLook look, PresetTarget target)
        {
            try
            {
                var presets = PresetTransform.Extract(FileManagerSecure.ReadAllText(target.Scene), target.Atom, look.FullName, _physicsDefaults);
                if (presets == null)
                {
                    SuperController.LogError("Var Manager: " + target.Scene + " has no Person atom " + target.Atom + ".");
                    return false;
                }
                WriteText(target.Appearance, presets.Appearance);
                if (presets.BreastPhysics != null)
                    WriteText(target.BreastPhysics, presets.BreastPhysics);
                if (presets.GlutePhysics != null)
                    WriteText(target.GlutePhysics, presets.GlutePhysics);
                if (FileManagerSecure.FileExists(target.SceneImage))
                {
                    FileManagerSecure.CreateDirectory(PresetGeneration.FolderOf(target.Thumbnail));
                    FileManagerSecure.WriteAllBytes(target.Thumbnail, FileManagerSecure.ReadAllBytes(target.SceneImage));
                }
                if (presets.LeftOut.Count > 0)
                    SuperController.LogMessage("Var Manager: " + target.Label + " of " + look.FullName + ": left out storables it doesn't know: " + string.Join(", ", presets.LeftOut.ToArray()));
                if (!_written.Contains(target))
                {
                    _written.Add(target);
                    _writtenFor.Add(look.FullName);
                }
                return true;
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't make a preset from " + target.Label + " of " + look.FullName + ": " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// One pass over every installed look without a preset (P4-3): a preset from every Person atom in
        /// its scenes. One look per frame, so VaM stays responsive and Cancel works between looks.
        /// </summary>
        private IEnumerator GenerateAll()
        {
            if (_index == null || _index.Error != null)
                yield break;
            _bulkRunning = true;
            _cancel = false;
            var looks = LookFilter.OnePerPackage(_index.Looks).Where(l => l.Installed && l.NeedsPreset).ToList();
            int done = 0, presets = 0, lookCount = 0, skipped = 0, failed = 0;
            foreach (var look in looks)
            {
                if (_cancel)
                    break;
                _status.val = PresetGeneration.Progress(done, looks.Count) + "\nPress Cancel generation to stop after this look.";
                if (HasGenerated(look))
                {
                    skipped++;
                }
                else
                {
                    var wrote = false;
                    foreach (var target in TargetsOf(look))
                    {
                        if (WritePresets(look, target))
                        {
                            presets++;
                            wrote = true;
                        }
                        else
                        {
                            failed++;
                        }
                    }
                    if (wrote)
                    {
                        lookCount++;
                        _generated.Remove(look.PackageId ?? "");
                        _images.Remove(look.FullName);
                    }
                }
                done++;
                yield return null;
            }
            _bulkRunning = false;
            _lastRun = PresetGeneration.Summary(presets, lookCount, skipped, failed, _cancel);
            SuperController.LogMessage("Var Manager: " + _lastRun);
            ShowReview();
            LoadChoices();
            Show();
        }

        /// <summary>The review list: every preset written this session, newest first, to delete the ones you don't want.</summary>
        private void ShowReview()
        {
            var labels = new List<string>();
            for (var i = _written.Count - 1; i >= 0; i--)
                labels.Add(ReviewLabel(i));
            _reviewChooser.choices = labels;
            _reviewChooser.valNoCallback = labels.Count > 0 ? labels[0] : "";
        }

        private string ReviewLabel(int at)
        {
            return _writtenFor[at] + ": " + _written[at].Label;
        }

        /// <summary>Deletes the picked generated preset: its appearance preset, thumbnail and physics presets.</summary>
        private void DeleteGenerated()
        {
            var at = -1;
            for (var i = 0; i < _written.Count; i++)
            {
                if (ReviewLabel(i) == _reviewChooser.val)
                    at = i;
            }
            if (at < 0)
            {
                SuperController.LogMessage("Var Manager: pick a generated preset first.");
                return;
            }
            try
            {
                foreach (var file in _written[at].Files)
                {
                    if (FileManagerSecure.FileExists(file))
                        FileManagerSecure.DeleteFile(file);
                }
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't delete " + _written[at].Appearance + ": " + e.Message);
                return;
            }
            SuperController.LogMessage("Var Manager: deleted the generated preset " + ReviewLabel(at) + ".");
            _written.RemoveAt(at);
            _writtenFor.RemoveAt(at);
            _generated.Clear();
            _images.Clear();
            ShowReview();
            LoadChoices();
            Show();
        }

        private static void WriteText(string path, string text)
        {
            FileManagerSecure.CreateDirectory(PresetGeneration.FolderOf(path));
            FileManagerSecure.WriteAllText(path, text);
        }

        /// <summary>After writing or deleting presets: the look's badge, image and preset list change.</summary>
        private void Generated(PluginLook look)
        {
            _generated.Remove(look.PackageId ?? "");
            _images.Remove(look.FullName);
            LoadChoices();
            Show();
        }

        /// <summary>The defaults kept from an earlier session, or read now from a Person in the scene.</summary>
        private void LoadPhysicsDefaults()
        {
            try
            {
                if (FileManagerSecure.FileExists(PhysicsDefaults.Path))
                    _physicsDefaults = PhysicsDefaults.FromJson(FileManagerSecure.ReadAllText(PhysicsDefaults.Path));
            }
            catch (Exception e)
            {
                SuperController.LogMessage("Var Manager: couldn't read " + PhysicsDefaults.Path + ": " + e.Message);
            }
            if (_physicsDefaults == null)
                ReadPhysicsDefaults(false);
        }

        /// <summary>
        /// Reads each breast and glute parameter's default from a Person atom (P5-2). A parameter's
        /// default doesn't change when its value does, so any Person will do.
        /// </summary>
        private void ReadPhysicsDefaults(bool asked)
        {
            var atom = TargetPerson() ?? SuperController.singleton.GetAtoms().FirstOrDefault(a => a.type == "Person");
            if (atom == null)
            {
                if (asked)
                    SuperController.LogMessage("Var Manager: add a Person atom to the scene, then read the physics defaults again.");
                return;
            }
            var defaults = new Dictionary<string, IDictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var id in PhysicsDefaults.Storables)
                {
                    var storable = atom.GetStorableByID(id);
                    if (storable == null)
                        continue;
                    var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    foreach (var name in storable.GetFloatParamNames())
                        values[name] = (double)storable.GetFloatJSONParam(name).defaultVal;
                    foreach (var name in storable.GetBoolParamNames())
                        values[name] = storable.GetBoolJSONParam(name).defaultVal;
                    if (values.Count > 0)
                        defaults[id] = values;
                }
                if (defaults.Count == 0)
                {
                    SuperController.LogError("Var Manager: " + atom.uid + " has none of the breast and glute physics storables.");
                    return;
                }
                FileManagerSecure.WriteAllText(PhysicsDefaults.Path, PhysicsDefaults.ToJson(defaults, atom.uid, DateTimeOffset.Now));
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't read the physics defaults from " + atom.uid + ": " + e);
                return;
            }
            _physicsDefaults = defaults;
            _physicsText.Clear();
            _physicsBadge.Clear();
            if (asked)
                SuperController.LogMessage("Var Manager: read the physics defaults from " + atom.uid + ".");
            Show();
        }

        /// <summary>The look's physics against the defaults, per Person atom in its scenes; worked out once per look.</summary>
        private string PhysicsOf(PluginLook look)
        {
            if (_physicsDefaults == null)
                return "Physics: add a Person to the scene and press Read physics defaults to compare.";
            if (!look.Installed)
                return "Physics: install the look to compare its physics.";
            string text;
            if (_physicsText.TryGetValue(look.FullName, out text))
                return text;
            var atoms = new List<List<PhysicsChange>>();
            var lines = new StringBuilder();
            foreach (var scene in LookPresets.Scenes(look))
            {
                try
                {
                    var json = FileManagerSecure.ReadAllText(scene.Path);
                    foreach (var person in PresetTransform.PersonAtoms(json))
                    {
                        var changes = PhysicsDiff.ForAtom(json, person, _physicsDefaults);
                        atoms.Add(changes);
                        lines.Append('\n').Append(PhysicsDefaults.Text(scene.Label + " / " + person, changes));
                    }
                }
                catch (Exception e)
                {
                    lines.Append('\n').Append(scene.Label).Append(": couldn't be read (").Append(e.Message).Append(')');
                }
            }
            var badge = atoms.Count == 0 ? "Physics: no Person in its scenes" : PhysicsDefaults.Badge(atoms);
            text = badge + lines;
            _physicsText[look.FullName] = text;
            if (atoms.Count > 0)
                _physicsBadge[look.FullName] = badge;
            return text;
        }

        /// <summary>Loads the picked scene from inside the look's package, replacing the current scene (P3-2).</summary>
        private void OpenScene()
        {
            var at = LookPresets.Labels(_scenes).IndexOf(_sceneChooser.val);
            if (at < 0)
            {
                SuperController.LogMessage(_selected == null ? "Var Manager: click a look first." : "Var Manager: " + _selected.FullName + " has no scene.");
                return;
            }
            if (!_selected.Installed)
            {
                SuperController.LogMessage("Var Manager: " + _selected.FullName + " isn't installed, so VaM can't open its scene. Enable it in Var Manager first.");
                return;
            }
            SuperController.singleton.Load(_scenes[at].Path);
        }

        private LookChoice ChosenPreset()
        {
            var at = LookPresets.Labels(_presets).IndexOf(_presetChooser.val);
            if (at >= 0)
                return _presets[at];
            SuperController.LogMessage(_selected == null
                ? "Var Manager: click a look first."
                : "Var Manager: " + _selected.FullName + " has no appearance preset to apply. Generate one first.");
            return null;
        }

        private void ApplyToSelected()
        {
            var preset = ChosenPreset();
            if (preset == null)
                return;
            var atom = TargetPerson();
            if (atom == null)
            {
                SuperController.LogMessage("Var Manager: select the Person to apply the look to, or use Add as a new Person.");
                return;
            }
            Apply(atom, preset);
        }

        /// <summary>The selected atom if it is a Person, else the scene's only Person; null when that's unclear.</summary>
        private static Atom TargetPerson()
        {
            var selected = SuperController.singleton.GetSelectedAtom();
            if (selected != null && selected.type == "Person")
                return selected;
            var persons = SuperController.singleton.GetAtoms().Where(a => a.type == "Person").ToList();
            return persons.Count == 1 ? persons[0] : null;
        }

        private IEnumerator AddPerson()
        {
            var preset = ChosenPreset();
            if (preset == null)
                yield break;
            var uid = "Person";
            for (var n = 2; SuperController.singleton.GetAtomByUid(uid) != null; n++)
                uid = "Person#" + n;
            yield return SuperController.singleton.AddAtomByType("Person", uid, true, true, true);
            var atom = SuperController.singleton.GetAtomByUid(uid);
            if (atom == null)
            {
                SuperController.LogError("Var Manager: VaM didn't add the Person atom.");
                yield break;
            }
            Apply(atom, preset);
        }

        /// <summary>Loads the preset with the Person's own appearance preset manager, as VaM's preset menu does.</summary>
        private static void Apply(Atom atom, LookChoice preset)
        {
            try
            {
                var presets = atom.GetStorableByID("AppearancePresets");
                if (presets == null)
                {
                    SuperController.LogError("Var Manager: " + atom.uid + " has no appearance presets.");
                    return;
                }
                if (presets.IsPresetFilePathAction("LoadPresetWithPath"))
                {
                    presets.CallPresetFileAction("LoadPresetWithPath", preset.Path);
                }
                else
                {
                    presets.GetUrlJSONParam("presetBrowsePath").val = SuperController.singleton.NormalizePath(preset.Path);
                    presets.CallAction("LoadPreset");
                }
                SuperController.LogMessage("Var Manager: applied " + preset.Label + " to " + atom.uid + ".");
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't apply " + preset.Path + ": " + e);
            }
        }

        private void ShowDetail()
        {
            if (_selected == null)
            {
                _detail.val = "Click a look to see it here.";
                _rating.valNoCallback = RatingNames[0];
                return;
            }
            var look = _selected;
            var text = new StringBuilder();
            text.Append(look.FullName).Append('\n');
            text.Append(LookTile.Text(look, PresetOf(look))).Append("\n\n");
            if (!string.IsNullOrEmpty(look.Note))
                text.Append("Note: ").Append(PluginText.Note(look.Note)).Append("\n\n");
            text.Append("Why it's a look: ").Append(look.LookReason).Append('\n');
            text.Append("Size: ").Append((look.Size / 1048576.0).ToString("N1", CultureInfo.InvariantCulture)).Append(" MB\n");
            text.Append("Appearance presets: ").Append(look.AppearancePresets).Append('\n');
            text.Append("Scenes: ").Append(look.Scenes.Count).Append('\n');
            if (look.Tags.Count > 0)
                text.Append("Tags: ").Append(string.Join(", ", look.Tags.ToArray())).Append('\n');
            if (look.Collections.Count > 0)
                text.Append("Collections: ").Append(string.Join(", ", look.Collections.ToArray())).Append('\n');
            text.Append('\n').Append(LookDependencies.Text(look)).Append('\n');
            text.Append('\n').Append(PhysicsOf(look)).Append('\n');
            _detail.val = text.ToString();
            _rating.valNoCallback = RatingNames[Math.Min(5, Math.Max(0, look.Rating))];
        }

        private void ToggleFavorite()
        {
            if (_selected == null)
                return;
            var request = PluginQueue.NewRequest(PluginQueue.FavoriteType, _selected.PackageId, DateTimeOffset.Now);
            request.Favorite = !_selected.Favorite;
            Queue(request);
        }

        private void QueueTag(string type)
        {
            var tag = (_tagInput.val ?? "").Trim();
            if (_selected == null || tag.Length == 0)
                return;
            var request = PluginQueue.NewRequest(type, _selected.PackageId, DateTimeOffset.Now);
            request.Tag = tag;
            Queue(request);
            _tagInput.val = "";
        }

        /// <summary>
        /// Hands the missing dependencies the archive doesn't hold to VaM's Hub downloader. The list also
        /// goes into the copy field, which is all that's left when the Hub is off or refuses.
        /// </summary>
        private void DownloadFromHub()
        {
            if (_selected == null)
            {
                SuperController.LogMessage("Var Manager: click a look first.");
                return;
            }
            var names = HubList.Names(LookDependencies.NotInArchive(_selected));
            _hubList.val = HubList.Text(names);
            if (names.Count == 0)
            {
                SuperController.LogMessage("Var Manager: everything " + _selected.FullName + " is missing is in the archive. Use Fetch missing from archive.");
                return;
            }
            try
            {
                var downloader = MVR.Hub.HubDownloader.singleton;
                if (downloader == null || !downloader.HubDownloaderEnabled)
                {
                    SuperController.LogMessage("Var Manager: VaM's Hub is off (User Preferences, Security). The list to copy is under Not in the archive.");
                    return;
                }
                var started = downloader.DownloadPackages(
                    () => SuperController.LogMessage("Var Manager: the Hub finished downloading " + names.Count + " package(s). Press Refresh in Var Manager afterwards."),
                    (string error) => SuperController.LogError("Var Manager: the Hub couldn't download them: " + error),
                    names.ToArray());
                SuperController.LogMessage(started
                    ? "Var Manager: asked the Hub for " + string.Join(", ", names.ToArray()) + "."
                    : "Var Manager: the Hub didn't take the list. Copy it from Not in the archive.");
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't use the Hub downloader: " + e.Message + ". Copy the list from Not in the archive.");
            }
        }

        /// <summary>One restore request per missing dependency the archive holds.</summary>
        private void FetchMissing()
        {
            if (_selected == null)
                return;
            var requests = _selected.RestorableFromArchive
                .Select(r => PluginQueue.NewRequest(PluginQueue.RestoreFromArchive, r, DateTimeOffset.Now)).ToList();
            if (requests.Count == 0)
            {
                SuperController.LogMessage("Var Manager: the archive holds none of " + _selected.FullName + "'s missing dependencies.");
                return;
            }
            Queue(requests.ToArray());
        }

        private void StripMissing()
        {
            if (_selected == null)
                return;
            var strippable = LookDependencies.Strippable(_selected);
            if (strippable.Count == 0)
            {
                SuperController.LogMessage("Var Manager: " + _selected.FullName + " lists no missing dependencies of its own.");
                return;
            }
            var request = PluginQueue.NewRequest(PluginQueue.Strip, _selected.FullName, DateTimeOffset.Now);
            request.Dependencies = strippable;
            Queue(request);
        }

        /// <summary>Adds requests to queue.json for the desktop app, then shows them on the look at once.</summary>
        private void Queue(params PluginRequest[] requests)
        {
            try
            {
                var queue = FileManagerSecure.FileExists(PluginQueue.QueuePath) ? FileManagerSecure.ReadAllText(PluginQueue.QueuePath) : null;
                foreach (var request in requests)
                    queue = PluginQueue.Append(queue, request);
                FileManagerSecure.WriteAllText(PluginQueue.QueuePath, queue);
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't write " + PluginQueue.QueuePath + ": " + e.Message);
                return;
            }
            Reload();
        }
    }
}
