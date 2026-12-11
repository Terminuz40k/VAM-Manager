using System.Runtime.CompilerServices;
using VarManager.App.Sections;

namespace VarManager.App.Tests.Sections;

/// <summary>
/// The Package Builder saves a typed change after a short delay. In the app that save runs on the UI
/// thread; tests have no UI thread, so it would run on another thread and could collide with the test on
/// a slow machine. The delay never ends in tests: they save with Flush or by opening another project.
/// </summary>
internal static class ProjectSaveDelay
{
    [ModuleInitializer]
    internal static void Initialize() => PackageProjectEditorViewModel.SaveDelay = TimeSpan.FromHours(1);
}
