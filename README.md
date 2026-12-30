<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Data/Logo/LogoNameOnDark.svg">
    <img src="Data/Logo/LogoNameOnLight.svg" width="460" alt="Fluxion Code">
  </picture>
</p>

<p align="center">
  <strong>A fast C# IDE for Windows, drawn on the GPU.</strong><br>
  It opens your existing solutions, and fits the Fluxion editor in look and function.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-11%20SDK-512BD4?logo=dotnet&logoColor=white" alt=".NET 11 SDK">
  <img src="https://img.shields.io/badge/platform-Windows%20x64-0078D4" alt="Platform: Windows x64">
  <img src="https://img.shields.io/badge/license-MIT%20OR%20Apache--2.0-blue" alt="License: MIT OR Apache-2.0">
  <img src="https://img.shields.io/badge/status-early%20development-orange" alt="Status: early development">
</p>

![Fluxion Code with its own solution open: the solution tree, a C# file with the code map, and the outline](.github/images/main.png)

<table>
  <tr>
    <td width="50%"><img src=".github/images/search.png" alt="One search box over files, symbols, text, commands and settings"></td>
    <td width="50%"><img src=".github/images/light.png" alt="The light theme, with a terminal below the code"></td>
  </tr>
</table>

## Features

- **C#**: completion, signatures, live errors and warnings, quick fixes, rename, references and formatting, with the
  compiler and analyzers of the installed .NET SDK.
- **Solutions**: open `.sln` and `.slnx`, create new ones, edit projects from the tree, manage NuGet packages, and build,
  test and run with launch profiles.
- **Find and go**: one box for files, symbols, text, commands and settings; bookmarks, recent places, and a way from a
  type to its tests and back.
- **Editing**: several carets, macros, folding, sticky scroll, a code map, and split editors in any number of windows.
- **Git and terminal**: changes beside the code, side-by-side comparison, commits, and shells in tabs.
- **Fluxion**: open Fluxion projects, go to the scripts the editor points to, and follow the editor's theme.
- **Customizable**: themes, keys, layout, settings and texts are data files. The interface is available in English and
  Hungarian.

The language service, builds and shells run in processes of their own, so the window stays responsive while they work.
Other languages have syntax colors, folding and search, but no language service. There is no debugger yet.

## Building

You need Windows x64, the .NET 11 SDK, the .NET 10 runtime and Zig 0.17. The IDE is built together with the Fluxion
libraries, whose repositories are expected beside its own:

```powershell
$libraries = 'ui', 'font', 'platform', 'rhi', 'shader', 'image', 'ecs', 'id', 'vfs'
foreach ($name in @('code-ide', 'engine', 'debugdraw') + $libraries) { git clone "https://github.com/kisstp2006/fluxion-$name.git" }
foreach ($name in $libraries) { Push-Location "fluxion-$name"; zig build native -Doptimize=ReleaseFast; Pop-Location }
```

Then start it, or publish it as a program that includes .NET:

```powershell
dotnet run --project fluxion-code-ide/Code/Applications/Desktop -c Release
dotnet publish fluxion-code-ide/Code/Applications/Desktop -c Release -o FluxionCode
```

C# support needs the .NET SDK in a published copy as well.

## Main keys

| Keys | |
| --- | --- |
| `Ctrl+T` | Search everywhere |
| `Ctrl+Shift+P` | Command palette |
| `F12`, `Shift+F12` | Definition, references |
| `Ctrl+.` | Quick fixes |
| `F2` | Rename |
| `F5`, `F6` | Run, build |
| ``Ctrl+` `` | Terminal |

## Repository

| Folder | Holds |
| --- | --- |
| `Code/Applications` | The desktop program |
| `Code/EditorCore` | Text, carets, undo, search and syntax, without a window |
| `Code/RendererCore` | The code view and the terminal view |
| `Code/Terminal` | Shells and their screens |
| `Code/Tooling` | The C# language host, the build logger, and what they exchange with the IDE |
| `Code/Workbench` | The shell: tabs, panels, pages, search, Git and settings |
| `Data/Base` | Themes, keys, layout, settings, texts, icons and templates |
| `UnitTests`, `IntegrationTests`, `Tools` | Checks and benchmarks |

Each unit test project is a program: `dotnet run --project UnitTests/EditorCoreTest`.

## License

Licensed under either the [Apache License 2.0](LICENSE-APACHE) or the [MIT license](LICENSE-MIT), at your option. The
notices of the parts made by others are in [`Data/Base/Credits`](Data/Base/Credits), and in the program under Help → About.
