using System;
using System.Text;
using MVR.FileManagementSecure;
using UnityEngine;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// Var Manager inside VaM (P1): a session plugin that reads the index the desktop app writes to
    /// Saves/PluginData/VarManager/index.json (docs/bridge.md) and shows what it found. The look
    /// browser (P2) and actions (P3) build on this.
    /// </summary>
    /// <remarks>
    /// Compiled by VaM's plugin compiler together with the plugin-compatible sources in Shared/, so
    /// it sticks to the same old C# (see CLAUDE.md, "Shared code constraints").
    /// </remarks>
    public class VarManagerPlugin : MVRScript
    {
        public const string IndexPath = "Saves/PluginData/VarManager/index.json";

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
            if (_index.Error != null)
            {
                _status.val = _index.Error;
                _looks.val = "";
                return;
            }

            var installed = 0;
            var withoutPreset = 0;
            var missing = 0;
            foreach (var look in _index.Looks)
            {
                if (look.Installed)
                    installed++;
                if (look.NeedsPreset)
                    withoutPreset++;
                if (look.MissingDependencies.Count > 0)
                    missing++;
            }
            _status.val = string.Format(
                "{0} looks ({1} installed) from Var Manager, exported {2}.\n{3} have no appearance preset; {4} are missing dependencies.",
                _index.Looks.Count, installed, _index.ExportedAt, withoutPreset, missing);

            var text = new StringBuilder();
            var shown = 0;
            foreach (var look in _index.Looks)
            {
                if (!look.Installed)
                    continue;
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
                if (++shown >= 200)
                {
                    text.Append("\u2026\n");
                    break;
                }
            }
            _looks.val = text.ToString();
        }
    }
}
