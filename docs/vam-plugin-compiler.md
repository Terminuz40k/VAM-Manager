# VaM plugin compiler: what crashes it and how to find out

Notes from getting a multi-file C# plugin to load in Virt-A-Mate 1.x (Unity 2018.1.9, the built-in
Mono runtime). VaM compiles plugin source itself at load time, with a bundled Mono C# compiler
(`DynamicCSharp`, a wrapper around `mcs`). Some valid C# crashes that compiler, and it takes the whole
application down with it, with no compile error and no line number.

## The rules

| Rule | Status |
|---|---|
| **Declare no enums.** Any `enum` in plugin source crashes VaM while it compiles, even one that is declared and never used. | Verified in VaM |
| Use `int` constants in a static class instead: `public static class Kind { public const int Exact = 0; public const int Latest = 1; }`. Callers keep writing `Kind.Exact`; `switch` on the constants works. | Verified in VaM |
| Keep code ASCII. Write other characters as escapes (`'﻿'`, `"♥"`), not raw. Comments may contain anything. | Precaution, not proven: a raw BOM inside a char literal was removed while hunting this crash, before the enum was found. |
| Load the `.cslist`, not one `.cs`. A `.cslist` names the files to compile together, one path per line, relative to the `.cslist`; subfolders such as `Shared/Foo.cs` work. Picking one `.cs` from a multi-file plugin compiles that file alone, which gives `CS0234: The type or namespace name ... does not exist`. | Verified in VaM |
| Write the `.cslist` without a BOM. | Precaution, not proven |

Verified safe in VaM, each on its own:
- auto-properties (`{ get; set; }`, `{ get; private set; }`)
- `int?` with lifted comparisons
- `IList<T>` properties
- `sealed` and `static` classes
- `const` fields
- `IEquatable<T>` / `IComparable<T>`
- lambdas passed to `JSONStorableBool` / `JSONStorableStringChooser`
- `CreateToggle`, `CreatePopup`, `CreateButton`, `CreateTextField`
- `FileManagerSecure.FileExists` / `ReadAllText`

## Recognising the crash

VaM closes with no message. `<VaM>\VaM_Data\output_log.txt` ends with `Crash!!!`, a module list and a
native stack trace like this one:

```
mono_class_from_typeref
mono_reflection_get_custom_attrs_blob
mono_custom_attrs_get_attr
System.Reflection.Emit.TypeBuilder:create_runtime_class
System.Reflection.Emit.TypeBuilder:CreateType ()
Mono.CSharp.TypeDefinition:CloseContainer ()
...
DynamicCSharp.Compiler.McsDriver:Compile (...)
...
MVRPluginManager:SyncPluginUrlInternal (MVRPlugin,bool)
```

`McsDriver:Compile` and `TypeBuilder:CreateType` mean that the compiler crashed while building a type,
so the plugin's code never ran. The trace doesn't say which type. Unity also writes a crash report
under `%LOCALAPPDATA%\Temp\MeshedVR\VaM\Crashes`. VaM rewrites `output_log.txt` at every start, so
copy it before you start VaM again.

## Finding the culprit: probe plugins

Bisect with tiny plugins that only log a line.

1. **Cumulative file probes.** Probe `00` is a bare `MVRScript`. Each later probe adds one more of the
   plugin's source files, in dependency order, each probe with its own `.cslist` and a uniquely
   namespaced probe class. Load them one after another in a single session. The first one that
   crashes names the file. Later probes contain that file too, so stop there.
2. **Construct probes.** Copy each construct the culprit file uses, and nothing else, into its own
   single-file probe: an enum, an auto-property, a nullable, a collection property and so on. Restart
   after each crash and carry on, so you learn every construct that crashes, not just the first.
3. Turn each finding into an automated check: a test that scans the plugin sources for the construct.
   Then fix the code.

A probe looks like this:

```csharp
namespace MyPluginProbe03
{
    public class Probe03 : MVRScript
    {
        public override void Init()
        {
            SuperController.LogMessage("probe 03 compiled OK");
        }
    }
}
```

## Keeping it from coming back

- Build the plugin sources in a separate project at `LangVersion` 7.3 and `netstandard2.0`, against small
  stubs of the VaM API they use (`MVRScript`, `JSONStorable*`, `SuperController`,
  `FileManagerSecure`). That catches syntax and language-version mistakes without starting VaM. It
  can't catch these crashes, because a real compiler accepts the code.
- On a machine with VaM installed, also build the same sources against VaM's own assemblies
  (`<VaM>\VaM_Data\Managed\*.dll`, with `NoStdLib` so VaM's mscorlib replaces .NET's). Then a
  call to a VaM method that doesn't exist, or with the wrong arguments, fails before you load the
  plugin. Never commit those assemblies; reference them from the install. To see what VaM offers,
  list the public types and members of `Assembly-CSharp.dll` with `System.Reflection.MetadataLoadContext`.
- Add a test that fails when plugin sources contain `enum` declarations or non-ASCII characters in code.
- Keep logic that is shared with a desktop app in plain classes. Where the desktop side needs a real
  enum, for example for JSON serialisation, define it outside the shared folder and convert it at
  the boundary.
