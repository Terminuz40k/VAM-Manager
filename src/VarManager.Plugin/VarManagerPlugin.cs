using System;
using System.Collections.Generic;
using System.Text;
using MVR.FileManagementSecure;
using UnityEngine;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// Var Manager inside VaM (P1): a session plugin that reads the index the desktop app writes to
    /// Saves/PluginData/VarManager/index.json (docs/bridge.md) and shows what it found. The list can
    /// be narrowed and ordered with the look browser's filters (P2-1); the thumbnail grid (P2-2) and
    /// actions (P3) build on this.
    /// </summary>
    /// <remarks>
    /// Compiled by VaM's plugin compiler together with the plugin-compatible sources in Shared/, so
    /// it sticks to the same old C# (see CLAUDE.md, "Shared code constraints").
    /// </remarks>
    public class VarManagerPlugin : MVRScript
    {
        public const string IndexPath = "Saves/PluginData/VarManager/index.json";

        /// <summary>Looks listed at once; the grid (P2-2) pages instead.</summary>
        public const int MaxListed = 200;

        private static readonly List<string> SortNames = new List<string> { "Favorites first", "Name", "Rating", "Size" };

        private readonly LookQuery _query = new LookQuery();
        private JSONStorableString _status;
        private JSONStorableString _looks;
        private PluginIndex _index;

        public PluginIndex Index
        {
            get { return _index; }
        }

        public override void Init()
        {
            try
            {
                _status = new JSONStorableString("Status", "");
                CreateTextField(_status).height = 120f;
                var reload = CreateButton("Reload Var Manager's index");
                reload.button.onClick.AddListener(Reload);
                CreateToggle(new JSONStorableBool("Favorites only", false, on => { _query.FavoritesOnly = on; Show(); }));
                CreateToggle(new JSONStorableBool("No preset only", false, on => { _query.NoPresetOnly = on; Show(); }));
                CreateToggle(new JSONStorableBool("Missing dependencies only", false, on => { _query.MissingDependenciesOnly = on; Show(); }));
                CreatePopup(new JSONStorableStringChooser("Sort", SortNames, SortNames[0], "Sort", name =>
                {
                    var at = SortNames.IndexOf(name);
                    _query.Sort = at < 0 ? LookSort.Favorites : at;
                    Show();
                }));
                _looks = new JSONStorableString("Looks", "");
                CreateTextField(_looks, true).height = 1100f;
                Reload();
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: " + e);
            }
        }

        /// <summary>Reads index.json again; the desktop app rewrites it after every Refresh.</summary>
        public void Reload()
        {
            if (!FileManagerSecure.FileExists(IndexPath))
            {
                _index = null;
                _status.val = "No index from Var Manager yet.\nStart the Var Manager desktop app and press Refresh; it writes " + IndexPath + ".";
                _looks.val = "";
                return;
            }

            _index = BridgeIndexReader.Parse(FileManagerSecure.ReadAllText(IndexPath));
            // Changes made in VaM that the desktop app hasn't applied yet show at once (P2-3).
            if (_index.Error == null && FileManagerSecure.FileExists(PluginQueue.QueuePath))
            {
                var done = FileManagerSecure.FileExists(PluginQueue.DonePath) ? FileManagerSecure.ReadAllText(PluginQueue.DonePath) : "";
                PluginQueue.ShowPending(_index, PluginQueue.Pending(FileManagerSecure.ReadAllText(PluginQueue.QueuePath), done));
            }
            Show();
        }

        /// <summary>Shows the counts and the looks the filters let through.</summary>
        private void Show()
        {
            if (_status == null || _looks == null)
                return;
            if (_index == null)
                return;
            if (_index.Error != null)
            {
                _status.val = _index.Error;
                _looks.val = "";
                return;
            }

            // Counted per package, as the list shows them (P2-5).
            var packages = LookFilter.OnePerPackage(_index.Looks);
            var installed = 0;
            var withoutPreset = 0;
            var missing = 0;
            foreach (var look in packages)
            {
                if (look.Installed)
                    installed++;
                if (look.NeedsPreset)
                    withoutPreset++;
                if (look.MissingDependencies.Count > 0)
                    missing++;
            }
            var shown = LookFilter.Apply(_index.Looks, _query);
            _status.val = string.Format(
                "{0} looks ({1} installed) from Var Manager, exported {2}.\n{3} have no appearance preset; {4} are missing dependencies.\nShowing {5}.",
                packages.Count, installed, _index.ExportedAt, withoutPreset, missing, LookFilter.Summary(shown.Count, installed));

            var text = new StringBuilder();
            int pages;
            var listed = LookFilter.Page(shown, 0, MaxListed, out pages);
            foreach (var look in listed)
            {
                text.Append(look.FullName);
                if (look.Favorite)
                    text.Append("  \u2665");
                if (look.Rating > 0)
                    text.Append("  ").Append(new string('\u2605', look.Rating));
                if (look.NeedsPreset)
                    text.Append("  (no preset)");
                if (look.MissingDependencies.Count > 0)
                    text.Append("  (").Append(look.MissingDependencies.Count).Append(" missing)");
                text.Append('\n');
            }
            text.Append(LookFilter.More(listed.Count, shown.Count));
            _looks.val = text.ToString();
        }
    }
}
