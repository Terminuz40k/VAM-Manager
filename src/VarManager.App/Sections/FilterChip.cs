using System.Windows.Input;

namespace VarManager.App.Sections;

/// <summary>An active filter shown as a chip; Remove turns it off.</summary>
public sealed record FilterChip(string Label, ICommand Remove);
