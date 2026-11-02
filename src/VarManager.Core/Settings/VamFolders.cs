namespace VarManager.Core.Settings;

/// <summary>The folders inside a VaM install that the app works with, derived from the VaM root.</summary>
public sealed record VamFolders(string Root)
{
    public string AddonPackages => Path.Combine(Root, "AddonPackages");

    public string Saves => Path.Combine(Root, "Saves");

    public string Custom => Path.Combine(Root, "Custom");

    /// <summary>Shared folder for the plugin bridge (D13).</summary>
    public string PluginData => Path.Combine(Saves, "PluginData", "VarManager");
}
