using System;
using System.Collections.Generic;
using System.Linq;
using MVR.FileManagementSecure;
using UnityEngine;
using UnityEngine.UI;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// Var Manager's Assets tab inside VaM (P7-3): the installed hair and clothing items from the
    /// desktop app's index (P7-1), filtered with <see cref="AssetFilter"/> (P7-2), and Put on / Take
    /// off for the selected Person, the way VaM's own hair and clothing menus do.
    /// </summary>
    /// <remarks>
    /// A second script in the same plugin as <see cref="VarManagerPlugin"/>, so it gets its own tab
    /// and leaves the look browser as it is. Same old C# as the rest of the plugin.
    /// </remarks>
    public class VarManagerPluginAssets : MVRScript
    {
        private const float TileHeight = 300f;

        private static readonly List<string> KindNames = new List<string> { "Hair and clothing", "Hair", "Clothing" };
        private static readonly List<string> GenderNames = new List<string> { "Female and male", "Female", "Male" };
        private static readonly List<string> SortNames = new List<string> { "Name", "Creator", "Most used" };

        private readonly AssetQuery _query = new AssetQuery();
        private readonly List<UIDynamicButton> _tiles = new List<UIDynamicButton>();
        private readonly PluginAsset[] _tileAssets = new PluginAsset[AssetFilter.PageSize];
        private readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _hasImage = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private JSONStorableString _status;
        private JSONStorableString _detail;
        private JSONStorableString _search;
        private PluginIndex _index;
        private List<PluginAsset> _shown = new List<PluginAsset>();
        private PluginAsset _selected;
        private int _page;
        private int _pages = 1;

        public override void Init()
        {
            try
            {
                BuildControls();
                BuildTiles();
                Reload();
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager assets: " + e);
            }
        }

        private void BuildControls()
        {
            _status = new JSONStorableString("Assets status", "");
            CreateTextField(_status).height = 120f;
            _search = new JSONStorableString("Search assets", "", (string text) =>
            {
                _query.Search = text ?? "";
                _page = 0;
                Show();
            });
            InputFor(_search, "Search name, creator, package or tag");
            CreatePopup(new JSONStorableStringChooser("Kind", KindNames, KindNames[0], "Kind", (string name) =>
            {
                _query.Kind = name == "Hair" ? "hair" : name == "Clothing" ? "clothing" : null;
                _page = 0;
                Show();
            }));
            CreatePopup(new JSONStorableStringChooser("Gender", GenderNames, GenderNames[0], "Gender", (string name) =>
            {
                _query.Gender = name == "Female" ? "female" : name == "Male" ? "male" : null;
                _page = 0;
                Show();
            }));
            CreateToggle(new JSONStorableBool("Unused only", false, (bool on) => { _query.UnusedOnly = on; _page = 0; Show(); }));
            CreateToggle(new JSONStorableBool("Include items bundled in looks", false, (bool on) => { _query.IncludeLooks = on; _page = 0; Show(); }));
            CreatePopup(new JSONStorableStringChooser("Sort assets", SortNames, SortNames[0], "Sort", (string name) =>
            {
                var at = SortNames.IndexOf(name);
                _query.Sort = at < 0 ? AssetSort.Name : at;
                _page = 0;
                Show();
            }));
            CreateButton("Previous page").button.onClick.AddListener(() => Turn(-1));
            CreateButton("Next page").button.onClick.AddListener(() => Turn(1));
            CreateButton("Reload Var Manager's index").button.onClick.AddListener(Reload);

            _detail = new JSONStorableString("Asset", "");
            CreateTextField(_detail).height = 300f;
            CreateButton("Put on selected Person").button.onClick.AddListener(() => Wear(true));
            CreateButton("Take off selected Person").button.onClick.AddListener(() => Wear(false));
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
            for (var i = 0; i < AssetFilter.PageSize; i++)
            {
                var tile = CreateButton("", true);
                tile.height = TileHeight;
                tile.buttonImage.preserveAspect = true;
                tile.buttonText.alignment = TextAnchor.LowerCenter;
                var slot = i;
                tile.button.onClick.AddListener(() => Select(_tileAssets[slot]));
                _tiles.Add(tile);
            }
        }

        /// <summary>Reads index.json again; the desktop app rewrites it after every Refresh.</summary>
        public void Reload()
        {
            _hasImage.Clear();
            if (!FileManagerSecure.FileExists(VarManagerPlugin.IndexPath))
            {
                _index = null;
                _status.val = "No index from Var Manager yet.\nStart the Var Manager desktop app and press Refresh; it writes " + VarManagerPlugin.IndexPath + ".";
                Show();
                return;
            }
            _index = BridgeIndexReader.Parse(FileManagerSecure.ReadAllText(VarManagerPlugin.IndexPath));
            if (_index.Error == null && _selected != null)
                _selected = _index.Assets.FirstOrDefault(a => string.Equals(a.Id, _selected.Id, StringComparison.OrdinalIgnoreCase));
            Show();
        }

        private void Show()
        {
            if (_status == null || _tiles.Count == 0)
                return;
            if (_index == null || _index.Error != null || !_index.ListsAssets)
            {
                if (_index != null)
                    _status.val = _index.Error ?? "Update the Var Manager desktop app and press Refresh to list hair and clothing here.";
                _shown = new List<PluginAsset>();
                ShowTiles();
                ShowDetail();
                return;
            }
            var all = AssetFilter.Apply(_index.Assets, new AssetQuery { IncludeLooks = _query.IncludeLooks });
            _shown = AssetFilter.Apply(_index.Assets, _query);
            AssetFilter.Page(_shown, _page, AssetFilter.PageSize, out _pages);
            _page = Math.Min(Math.Max(0, _page), _pages - 1);
            _status.val = string.Format("{0} hair and clothing items from Var Manager, exported {1}.\nShowing {2}. {3}.",
                _index.Assets.Count, _index.ExportedAt, AssetFilter.Summary(_shown.Count, all.Count), LookTile.PageText(_page, _pages));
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
            var page = AssetFilter.Page(_shown, _page, AssetFilter.PageSize, out pages);
            for (var i = 0; i < _tiles.Count; i++)
            {
                var tile = _tiles[i];
                var asset = i < page.Count ? page[i] : null;
                _tileAssets[i] = asset;
                tile.gameObject.SetActive(asset != null);
                if (asset == null)
                    continue;
                tile.label = AssetFilter.TileText(asset);
                tile.buttonImage.sprite = null;
                tile.buttonColor = Color.gray;
                tile.textColor = Color.white;
                LoadImage(i, asset);
            }
        }

        /// <summary>The item's .jpg next to its .vam, through VaM's image loader.</summary>
        private void LoadImage(int slot, PluginAsset asset)
        {
            var path = asset.Thumbnail;
            if (path == null || !HasImage(path))
                return;
            Texture2D texture;
            if (_textures.TryGetValue(path, out texture) && texture != null)
            {
                ShowImage(_tiles[slot], texture);
                return;
            }
            if (_textures.Count > 4 * AssetFilter.PageSize)
                _textures.Clear();
            var queued = new ImageLoaderThreaded.QueuedImage();
            queued.imgPath = path;
            queued.isThumbnail = true;
            queued.callback = (ImageLoaderThreaded.QueuedImage done) =>
            {
                if (done.hadError || done.tex == null)
                    return;
                _textures[path] = done.tex;
                if (_tileAssets[slot] == asset)
                    ShowImage(_tiles[slot], done.tex);
            };
            ImageLoaderThreaded.singleton.QueueThumbnail(queued);
        }

        private bool HasImage(string path)
        {
            bool found;
            if (_hasImage.TryGetValue(path, out found))
                return found;
            try
            {
                found = FileManagerSecure.FileExists(path);
            }
            catch (Exception)
            {
                found = false;
            }
            _hasImage[path] = found;
            return found;
        }

        private static void ShowImage(UIDynamicButton tile, Texture2D texture)
        {
            tile.buttonImage.sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            tile.buttonColor = Color.white;
        }

        private void Select(PluginAsset asset)
        {
            if (asset == null)
                return;
            _selected = asset;
            ShowDetail();
        }

        private void ShowDetail()
        {
            if (_detail == null)
                return;
            if (_selected == null)
            {
                _detail.val = "Pick an item on the right.";
                return;
            }
            var lines = new List<string>
            {
                AssetFilter.Name(_selected),
                AssetFilter.Subtitle(_selected),
                "Package: " + _selected.Package,
                AssetFilter.UsesText(_selected) + (_selected.InLook ? " (bundled in a look)" : ""),
            };
            if (_selected.Tags.Count > 0)
                lines.Add("Tags: " + string.Join(", ", _selected.Tags.ToArray()));
            var person = TargetPerson();
            var selector = Selector(person);
            if (selector == null)
                lines.Add("Select a Person to put it on.");
            else
                lines.Add(person.uid + (IsWorn(selector, _selected) ? " is wearing it." : " isn't wearing it."));
            _detail.val = string.Join("\n", lines.ToArray());
        }

        /// <summary>Puts the selected item on the selected Person, or takes it off.</summary>
        private void Wear(bool on)
        {
            if (_selected == null)
            {
                SuperController.LogMessage("Var Manager: pick a hair or clothing item first.");
                return;
            }
            var person = TargetPerson();
            var selector = Selector(person);
            if (selector == null)
            {
                SuperController.LogMessage("Var Manager: select the Person to put " + AssetFilter.Name(_selected) + " on.");
                return;
            }
            var isMale = selector.selectedCharacter != null && selector.selectedCharacter.isMale;
            var problem = AssetFilter.WearProblem(_selected, isMale);
            if (problem != null)
            {
                SuperController.LogMessage("Var Manager: " + problem);
                return;
            }
            try
            {
                var found = _selected.IsHair ? (object)selector.GetHairItem(_selected.Id) : selector.GetClothingItem(_selected.Id);
                if (found == null)
                {
                    SuperController.LogMessage("Var Manager: VaM doesn't have " + _selected.Id + ". Is " + _selected.Package + " installed and loaded?");
                    return;
                }
                if (_selected.IsHair)
                    selector.SetActiveHairItem(_selected.Id, on, false);
                else
                    selector.SetActiveClothingItem(_selected.Id, on, false);
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't " + (on ? "put on " : "take off ") + _selected.Id + ": " + e.Message);
            }
            ShowDetail();
        }

        private static bool IsWorn(DAZCharacterSelector selector, PluginAsset asset)
        {
            try
            {
                if (asset.IsHair)
                {
                    var hair = selector.GetHairItem(asset.Id);
                    return hair != null && hair.active;
                }
                var clothing = selector.GetClothingItem(asset.Id);
                return clothing != null && clothing.active;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static DAZCharacterSelector Selector(Atom person)
        {
            return person == null ? null : person.GetStorableByID("geometry") as DAZCharacterSelector;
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
    }
}
