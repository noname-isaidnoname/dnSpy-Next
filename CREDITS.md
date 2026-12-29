# Credits and third-party licenses

dnSpy Next is an independent cross-platform rebuild inspired by [dnSpy](https://github.com/dnSpy/dnSpy)
and [dnSpyEx](https://github.com/dnSpyEx/dnSpy), which are licensed under the GNU General Public
License v3. dnSpy Next itself is distributed under the GPLv3 (see `LICENSE`).

Components used by this rebuild:

| Component | Use | License |
| --- | --- | --- |
| [dnSpy / dnSpyEx](https://github.com/dnSpyEx/dnSpy) | Behavioral and visual reference; several icons from `dnSpy.Images`; BAML decompiler logic adapted into `DnSpy.Extension.BamlDecompiler`; AsmEditor concepts and baseline UI flow | GPLv3 |
| [ICSharpCode.Decompiler](https://github.com/icsharpcode/ILSpy) 11.3.0 (`ICSharpCode.Decompiler` NuGet) | C# decompiler and IL disassembler | MIT |
| [dnlib](https://github.com/0xd4d/dnlib) 4.5.0 | Metadata reading/writing and assembly editing | MIT |
| [Avalonia](https://avaloniaui.net/) 12.2.2 | Cross-platform XAML UI framework | MIT |
| [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) 12.0.0 | Editable code editor control used by AsmEditor | MIT |
| [Roslyn](https://github.com/dotnet/roslyn) 5.13.0 (`Microsoft.CodeAnalysis.CSharp`, `.Scripting`) | C# compilation for AsmEditor and C# Interactive | MIT |
| [Microsoft.NETCore.ILAsm](https://www.nuget.org/packages/runtime.linux-x64.Microsoft.NETCore.ILAsm) 11.0.1 | Native ILAsm used for whole-module IL round-tripping | MIT |
| [netcoredbg](https://github.com/Samsung/netcoredbg) 3.2.0-1092 | Debug engine (Debug Adapter Protocol) vendored under `tools/netcoredbg/` | MIT |
| [Microsoft.Diagnostics.NETCore.Client](https://www.nuget.org/packages/Microsoft.Diagnostics.NETCore.Client) 0.2.750501 | Runtime diagnostics IPC | MIT |
| [xUnit.net](https://xunit.net/) | Test framework | Apache-2.0 |
| [Inter](https://rsms.me/inter/) font via Avalonia.Fonts.Inter | UI typeface | SIL Open Font License 1.1 |

The upstream dnSpy/dnSpyEx repositories are used only as a reference; dnSpy Next is an independent
rebuild that targets Linux and Windows on .NET 11 and adds features and behavior changes
beyond upstream dnSpy/dnSpyEx.
