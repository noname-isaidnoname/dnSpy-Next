using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;
using System.Runtime.Loader;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnSpySample = DnSpy.SampleLibrary;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class ExportSaveParityTests
{
    private static string SamplePath => typeof(dnSpySample.TaskBoard).Assembly.Location;

    private static string CreateTempDir(string prefix = "dnspy-parity")
    {
        var path = Path.Combine(Path.GetTempPath(), prefix, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + fileName);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await process.WaitForExitAsync(cts.Token);
        var output = await stdout + Environment.NewLine + await stderr;
        return (process.ExitCode, output);
    }

    private static string CreateModifiedAssembly(string targetPath, Action<ModuleDefMD> modify)
    {
        var options = new ModuleCreationOptions { TryToLoadPdbFromDisk = false };
        using var module = ModuleDefMD.Load(SamplePath, options);
        modify(module);
        using (var stream = File.Create(targetPath))
        {
            var writerOptions = new ModuleWriterOptions(module)
            {
                Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
            };
            writerOptions.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
            module.Write(stream, writerOptions);
        }
        return targetPath;
    }

    private static byte[] CreateResourcesBytes()
    {
        using var stream = new MemoryStream();
        using (var writer = new ResourceWriter(stream))
        {
            writer.AddResource("Greeting", "Hello");
            writer.AddResource("Number", 42);
            writer.Generate();
            return stream.ToArray();
        }
    }

    // ---------------------------------------------------------------------
    // Export to Project
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Export_SdkStyle_CreatesSolutionProjectAndBuilds()
    {
        var root = CreateTempDir("dnspy-export-sdk");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var guid = Guid.Parse("12345678-1234-1234-1234-123456789abc");
            var progress = new List<ProjectExportProgress>();
            var options = new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = true,
                SolutionFilename = "ParitySolution.sln",
                UseSdkStyleProjectFormat = true,
                ProjectVersion = ProjectVersion.VS2022,
                ProjectGuid = guid,
                UnpackResources = true,
                CreateResX = true,
                DecompileXaml = false,
            };

            var result = new ProjectExporter().Export(
                assembly,
                options,
                new SynchronousProgress<ProjectExportProgress>(progress.Add));

            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            Assert.Empty(result.Errors);
            Assert.Empty(result.Warnings);
            Assert.NotNull(result.SolutionFile);
            Assert.True(File.Exists(result.SolutionFile));
            Assert.Single(result.ProjectFiles);
            Assert.EndsWith(".csproj", result.ProjectFile, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(Path.GetFullPath(root), Path.GetDirectoryName(result.ProjectFile));
            Assert.True(File.Exists(result.ProjectFile));

            var projectText = File.ReadAllText(result.ProjectFile);
            Assert.Contains("<Project Sdk=", projectText);
            Assert.Contains("<TargetFramework>net11.0</TargetFramework>", projectText);
            Assert.Contains(guid.ToString("B").ToUpperInvariant(), projectText);
            Assert.Contains("<RootNamespace>DnSpy.SampleLibrary</RootNamespace>", projectText);
            Assert.Contains("<AssemblyName>DnSpy.SampleLibrary</AssemblyName>", projectText);
            Assert.Contains("<Nullable>enable</Nullable>", projectText);

            var solutionText = File.ReadAllText(result.SolutionFile!);
            Assert.Contains("Format Version 12.00", solutionText);
            Assert.Contains("# Visual Studio Version 17", solutionText);
            Assert.Contains("VisualStudioVersion = 17.0.31903.59", solutionText);
            Assert.Contains("DnSpy.SampleLibrary\\DnSpy.SampleLibrary.csproj", solutionText);
            Assert.Contains(guid.ToString("B").ToUpperInvariant(), solutionText);

            Assert.NotEmpty(progress);
            var last = progress[^1];
            Assert.True(last.Total > 0);
            Assert.True(last.Completed > 0);
            Assert.True(progress.Select(p => p.Completed).SequenceEqual(progress.Select(p => p.Completed).OrderBy(v => v)));

            var build = await RunProcessAsync("dotnet", "build", result.SolutionFile!, "--nologo", "-v:q");
            Assert.True(build.ExitCode == 0, build.Output);
            Assert.True(Directory.EnumerateFiles(Path.GetDirectoryName(result.ProjectFile)!, "DnSpy.SampleLibrary.dll", SearchOption.AllDirectories).Any());
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Export_VisualBasicProject_NativeSourcesCompile()
    {
        var root = CreateTempDir("dnspy-export-vb-build");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var options = new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = false,
                UseSdkStyleProjectFormat = true,
                Language = ProjectExportLanguage.VisualBasic,
                UnpackResources = false,
                CreateResX = false,
                DecompileXaml = false,
                IncludeDebugInfo = true,
            };

            var result = new ProjectExporter().Export(assembly, options);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            Assert.Empty(result.Warnings);
            Assert.EndsWith(".vbproj", result.ProjectFile, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(result.Files, f => f.EndsWith("TaskBoard.vb", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(result.Files, f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            var projectText = File.ReadAllText(result.ProjectFile);
            Assert.Contains("<OptionStrict>On</OptionStrict>", projectText);
            var taskBoard = File.ReadAllText(Path.Combine(result.ProjectDirectory, result.Files.First(f => f.EndsWith("TaskBoard.vb", StringComparison.OrdinalIgnoreCase))));
            Assert.Contains("Public NotInheritable Class TaskBoard", taskBoard);
            Assert.Contains("Public Async Function BuildReportAsync", taskBoard);
            var extensions = File.ReadAllText(Path.Combine(result.ProjectDirectory, result.Files.First(f => f.EndsWith("TaskBoardExtensions.vb", StringComparison.OrdinalIgnoreCase))));
            Assert.Contains("System.Linq.Enumerable.GroupBy", extensions);
            Assert.Contains("RaiseEvent ItemAdded", File.ReadAllText(Path.Combine(result.ProjectDirectory, result.Files.First(f => f.EndsWith("InMemoryTaskRepository.vb", StringComparison.OrdinalIgnoreCase)))));
            var assemblyInfo = File.ReadAllText(Path.Combine(result.ProjectDirectory, result.Files.First(f => f.EndsWith("AssemblyInfo.vb", StringComparison.OrdinalIgnoreCase))));
            Assert.Contains("<Assembly: AssemblyTitle(\"DnSpy.SampleLibrary\")>", assemblyInfo);
            Assert.DoesNotContain("conversion failed", assemblyInfo, StringComparison.OrdinalIgnoreCase);

            var build = await RunProcessAsync("dotnet", "build", result.ProjectFile, "--nologo", "-v:q");
            Assert.True(build.ExitCode == 0, build.Output);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Export_LegacyStyle_CreatesClassicProjectAndBuilds()
    {
        var root = CreateTempDir("dnspy-export-legacy");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var guid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var options = new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = true,
                SolutionFilename = "Legacy.sln",
                UseSdkStyleProjectFormat = false,
                ProjectVersion = ProjectVersion.VS2010,
                ProjectGuid = guid,
                DecompileXaml = false,
            };

            var result = new ProjectExporter().Export(assembly, options);

            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            Assert.Empty(result.Warnings);
            Assert.NotNull(result.SolutionFile);
            var projectText = File.ReadAllText(result.ProjectFile);
            Assert.Contains("ToolsVersion=\"4.0\"", projectText);
            Assert.Contains("http://schemas.microsoft.com/developer/msbuild/2003", projectText);
            Assert.DoesNotContain("<Project Sdk=", projectText);
            Assert.Contains("<Compile Include=", projectText);
            Assert.Contains("<TargetFramework>net11.0</TargetFramework>", projectText);
            Assert.Contains("<ProjectGuid>" + guid.ToString("B").ToUpperInvariant() + "</ProjectGuid>", projectText);
            Assert.Contains("<RootNamespace>DnSpy.SampleLibrary</RootNamespace>", projectText);

            var solutionText = File.ReadAllText(result.SolutionFile!);
            Assert.Contains("Format Version 11.00", solutionText);
            Assert.Contains("# Visual Studio 2010", solutionText);

            var build = await RunProcessAsync("dotnet", "build", result.ProjectFile, "--nologo", "-v:q");
            Assert.True(build.ExitCode == 0, build.Output);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Export_LegacyFormat_VersionChangesToolsVersionAndSolutionHeader()
    {
        var root = CreateTempDir("dnspy-export-version");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var options = new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = true,
                SolutionFilename = "VS2013.sln",
                UseSdkStyleProjectFormat = false,
                ProjectVersion = ProjectVersion.VS2013,
                ProjectGuid = Guid.NewGuid(),
                DecompileXaml = false,
            };

            var result = new ProjectExporter().Export(assembly, options);

            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            Assert.Contains("ToolsVersion=\"12.0\"", File.ReadAllText(result.ProjectFile));
            var solutionText = File.ReadAllText(result.SolutionFile!);
            Assert.Contains("# Visual Studio 2013", solutionText);
            Assert.Contains("VisualStudioVersion = 12.0.21005.1", solutionText);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Export_MultiModule_CreatesSolutionAndProjectReferences()
    {
        var root = CreateTempDir("dnspy-export-multi");
        var sourceDir = CreateTempDir("dnspy-export-multi-src");
        try
        {
            var secondPath = Path.Combine(sourceDir, "SecondModule.dll");
            CreateModifiedAssembly(secondPath, module =>
            {
                module.Assembly!.Name = "SecondModule";
                module.Name = "SecondModule.dll";
                var sampleRef = new AssemblyRefUser("DnSpy.SampleLibrary", new Version(1, 0, 0, 0));
                var typeRef = new TypeRefUser(module, "DnSpy.SampleLibrary", "TaskBoard", sampleRef);
                var holder = new TypeDefUser("SecondModule", "RefHolder", module.CorLibTypes.Object.TypeDefOrRef);
                holder.Fields.Add(new FieldDefUser("Board", new FieldSig(typeRef.ToTypeSig())));
                module.Types.Add(holder);
            });

            using var workspace = new AssemblyWorkspace();
            var first = workspace.LoadAssembly(SamplePath);
            var second = workspace.LoadAssembly(secondPath);
            var baseGuid = Guid.Parse("00000000-0000-0000-0000-00000000ffff");
            var options = new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = true,
                SolutionFilename = "Multi.sln",
                UseSdkStyleProjectFormat = true,
                ProjectGuid = baseGuid,
                DecompileXaml = false,
            };

            var result = new ProjectExporter().Export([first, second], options);

            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            Assert.Equal(2, result.ProjectFiles.Count);
            Assert.All(result.ProjectFiles, f => Assert.True(File.Exists(f)));
            Assert.NotNull(result.SolutionFile);
            var solutionText = File.ReadAllText(result.SolutionFile!);
            Assert.Equal(2, solutionText.Split("EndProject").Length - 1);
            Assert.Contains("DnSpy.SampleLibrary\\DnSpy.SampleLibrary.csproj", solutionText);
            Assert.Contains("SecondModule\\SecondModule.csproj", solutionText);

            var firstProject = result.ProjectFiles.First(f => File.ReadAllText(f).Contains("<AssemblyName>DnSpy.SampleLibrary</AssemblyName>"));
            var secondProject = result.ProjectFiles.First(f => File.ReadAllText(f).Contains("<AssemblyName>SecondModule</AssemblyName>"));
            var firstText = File.ReadAllText(firstProject);
            var secondText = File.ReadAllText(secondProject);
            // Module GUID assignment follows the exporter's path-sorted module order, which
            // depends on where the checkout lives, so identify which module got the base GUID.
            var expectedSecondGuid = Guid.Parse("00000000-0000-0000-0000-000000010000");
            var baseText = baseGuid.ToString("B").ToUpperInvariant();
            bool firstIsBase = firstText.Contains(baseText, StringComparison.OrdinalIgnoreCase);
            var firstGuid = firstIsBase ? baseGuid : expectedSecondGuid;
            var secondGuid = firstIsBase ? expectedSecondGuid : baseGuid;
            Assert.Contains(firstGuid.ToString("B").ToUpperInvariant(), firstText);
            Assert.Contains(secondGuid.ToString("B").ToUpperInvariant(), secondText);
            Assert.NotEqual(firstGuid, secondGuid);
            Assert.Contains("<ProjectReference Include=\"..\\DnSpy.SampleLibrary\\DnSpy.SampleLibrary.csproj\">", secondText);
            Assert.Contains("<Project>" + firstGuid.ToString("B").ToUpperInvariant() + "</Project>", secondText);
        }
        finally
        {
            TryDelete(root);
            TryDelete(sourceDir);
        }
    }

    [Fact]
    public void Export_ResourcesAndBaml_RESPECT_OPTIONS_AND_CALLBACKS()
    {
        var root = CreateTempDir("dnspy-export-resources");
        var sourceDir = CreateTempDir("dnspy-export-resources-src");
        try
        {
            var resourceBytes = CreateResourcesBytes();
            var resourceAssemblyPath = Path.Combine(sourceDir, "ResourceModule.dll");
            CreateModifiedAssembly(resourceAssemblyPath, module =>
            {
                module.Resources.Add(new EmbeddedResource("Text/note.txt", System.Text.Encoding.UTF8.GetBytes("hello resource")));
                module.Resources.Add(new EmbeddedResource("Fake.baml", [1, 2, 3, 4]));
                module.Resources.Add(new EmbeddedResource("Res/Strings.resources", resourceBytes));
            });

            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(resourceAssemblyPath);

            // Resources unpacked + .resx + BAML decompiled through callback.
            var callbackCalls = new List<string>();
            var options = new ProjectExportOptions
            {
                TargetDirectory = Path.Combine(root, "full"),
                CreateSolution = false,
                SolutionFilename = null,
                UseSdkStyleProjectFormat = true,
                ProjectGuid = Guid.NewGuid(),
                UnpackResources = true,
                CreateResX = true,
                DecompileXaml = true,
                BamlDecompiler = (asm, resourceName, entryName, data, ct) =>
                {
                    callbackCalls.Add(resourceName);
                    Assert.Equal([1, 2, 3, 4], data);
                    return ProjectExportBamlResult.Ok("<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />");
                },
            };
            var full = new ProjectExporter().Export(assembly, options);
            Assert.True(full.Success, string.Join(Environment.NewLine, full.Errors));
            Assert.Empty(full.Warnings);
            Assert.Contains("Fake.baml", callbackCalls);
            Assert.Contains(full.Files, f => f.EndsWith("Fake.xaml", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(full.Files, f => f.EndsWith("Fake.baml", StringComparison.OrdinalIgnoreCase));
            var xaml = File.ReadAllText(Path.Combine(full.ProjectDirectory, full.Files.First(f => f.EndsWith("Fake.xaml", StringComparison.OrdinalIgnoreCase))));
            Assert.Contains("<UserControl", xaml);
            Assert.Contains(full.Files, f => f.EndsWith(".resx", StringComparison.OrdinalIgnoreCase));
            var resxPath = Path.Combine(full.ProjectDirectory, full.Files.First(f => f.EndsWith(".resx", StringComparison.OrdinalIgnoreCase)));
            var resx = File.ReadAllText(resxPath);
            Assert.Contains("Greeting", resx);
            Assert.Contains("Hello", resx);
            Assert.Contains(full.Files, f => f.EndsWith("note.txt", StringComparison.OrdinalIgnoreCase));
            var projectText = File.ReadAllText(full.ProjectFile);
            Assert.Contains("Fake.xaml", projectText);
            Assert.Contains("SubType", projectText);
            Assert.Contains("Designer", projectText);

            // CreateResX false writes raw .resources; DecompileXaml false writes raw .baml (no warnings).
            var rawOptions = new ProjectExportOptions
            {
                TargetDirectory = Path.Combine(root, "raw"),
                CreateSolution = false,
                UseSdkStyleProjectFormat = true,
                ProjectGuid = Guid.NewGuid(),
                UnpackResources = true,
                CreateResX = false,
                DecompileXaml = false,
                BamlDecompiler = options.BamlDecompiler,
            };
            var raw = new ProjectExporter().Export(assembly, rawOptions);
            Assert.True(raw.Success, string.Join(Environment.NewLine, raw.Errors));
            Assert.Empty(raw.Warnings);
            Assert.Contains(raw.Files, f => f.EndsWith("Fake.baml", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(raw.Files, f => f.EndsWith("Fake.xaml", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(raw.Files, f => f.EndsWith(".resources", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(raw.Files, f => f.EndsWith(".resx", StringComparison.OrdinalIgnoreCase));

            // DecompileXaml true without callback falls back to raw BAML and reports a warning.
            var fallbackOptions = new ProjectExportOptions
            {
                TargetDirectory = Path.Combine(root, "fallback"),
                CreateSolution = false,
                UseSdkStyleProjectFormat = true,
                ProjectGuid = Guid.NewGuid(),
                UnpackResources = true,
                DecompileXaml = true,
                BamlDecompiler = null,
            };
            var fallback = new ProjectExporter().Export(assembly, fallbackOptions);
            Assert.True(fallback.Success, string.Join(Environment.NewLine, fallback.Errors));
            Assert.NotEmpty(fallback.Warnings);
            Assert.Contains(fallback.Warnings, w => w.Contains("BAML", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(fallback.Files, f => f.EndsWith("Fake.baml", StringComparison.OrdinalIgnoreCase));

            // UnpackResources false writes embedded resources raw (baseline behavior).
            var noResourcesOptions = new ProjectExportOptions
            {
                TargetDirectory = Path.Combine(root, "none"),
                CreateSolution = false,
                UseSdkStyleProjectFormat = true,
                ProjectGuid = Guid.NewGuid(),
                UnpackResources = false,
                DecompileXaml = true,
                BamlDecompiler = options.BamlDecompiler,
            };
            var none = new ProjectExporter().Export(assembly, noResourcesOptions);
            Assert.True(none.Success, string.Join(Environment.NewLine, none.Errors));
            Assert.Contains(none.Files, f => f.EndsWith("Fake.baml", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(none.Files, f => f.EndsWith("Strings.resources", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(none.Files, f => f.EndsWith("note.txt", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(none.Files, f => f.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDelete(root);
            TryDelete(sourceDir);
        }
    }

    [Fact]
    public async Task Export_Validation_ReportsErrorsAndCancels()
    {
        var root = CreateTempDir("dnspy-export-validation");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var exporter = new ProjectExporter();

            Assert.Throws<ArgumentException>(() => exporter.Export(assembly, new ProjectExportOptions { TargetDirectory = "" }));
            Assert.Throws<InvalidOperationException>(() => exporter.Export(assembly, new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = true,
                SolutionFilename = " ",
            }));

            var file = Path.Combine(root, "existing-file.txt");
            File.WriteAllText(file, "x");
            Assert.Throws<InvalidOperationException>(() => exporter.Export(assembly, new ProjectExportOptions { TargetDirectory = file }));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exporter.ExportAsync(
                [assembly],
                new ProjectExportOptions { TargetDirectory = Path.Combine(root, "cancel"), CreateSolution = false },
                cancellationToken: cts.Token));

            Assert.Equal(ProjectExportValidator.MissingDestinationFolder, ProjectExportValidator.ValidateDirectory(""));
            Assert.Equal(ProjectExportValidator.DestinationFolderIsFile, ProjectExportValidator.ValidateDirectory(file));
            Assert.Equal(ProjectExportValidator.MissingFilename, ProjectExportValidator.ValidateSolutionFilename(true, ""));
            Assert.Null(ProjectExportValidator.ValidateSolutionFilename(false, ""));
            Assert.Equal(ProjectExportValidator.InvalidGuid, ProjectExportValidator.ValidateProjectGuidText("nope", out _));
            Assert.Null(ProjectExportValidator.ValidateProjectGuidText("", out var blankGuid));
            Assert.Null(blankGuid);
            Assert.Null(ProjectExportValidator.ValidateProjectGuidText("12345678-1234-1234-1234-123456789abc", out var parsed));
            Assert.Equal(Guid.Parse("12345678-1234-1234-1234-123456789abc"), parsed);
            Assert.Equal("DnSpy.SampleLibrary.sln", ProjectExportValidator.DefaultSolutionFilename([assembly]));
            Assert.Contains("One file will be decompiled", ProjectExportValidator.CreateFilesToExportMessage(1));
            Assert.Contains("2 files will be decompiled", ProjectExportValidator.CreateFilesToExportMessage(2));
        }
        finally
        {
            TryDelete(root);
        }
    }

    // ---------------------------------------------------------------------
    // Save Module options / AssemblyEditor.SaveAs overload
    // ---------------------------------------------------------------------

    [Fact]
    public void ModuleSaveOptions_Defaults_KeepPreserveAllAndMapToDnlibOptions()
    {
        using var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(SamplePath);
        var options = ModuleSaveOptions.CreateDefault(assembly.Module);

        Assert.True(options.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
        Assert.True(options.ShareMethodBodies);
        Assert.Equal(assembly.Module.Kind, options.ModuleKind);
        Assert.Equal(ModuleSaveOptions.CanWritePdb(assembly.Module), options.WritePdb);
        Assert.Null(options.GetValidationError(assembly.Module));

        var writerOptions = options.CreateWriterOptions(assembly.Module);
        Assert.IsType<ModuleWriterOptions>(writerOptions);
        Assert.True(writerOptions.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
        Assert.Equal(options.ModuleKind, writerOptions.ModuleKind);
        Assert.Equal(options.PEHeadersOptions.Subsystem, writerOptions.PEHeadersOptions.Subsystem);
        Assert.Equal(options.PEHeadersOptions.TimeDateStamp, writerOptions.PEHeadersOptions.TimeDateStamp);
        Assert.Equal(options.Cor20HeaderOptions.Flags, writerOptions.Cor20HeaderOptions.Flags);
        Assert.Equal(options.WritePdb, writerOptions.WritePdb);

        var clone = options.Clone();
        clone.PEHeadersOptions.TimeDateStamp = 123;
        clone.MetadataOptions.Flags = MetadataFlags.KeepOldMaxStack;
        Assert.NotEqual(options.PEHeadersOptions.TimeDateStamp, clone.PEHeadersOptions.TimeDateStamp);
        Assert.True(options.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
        Assert.False(clone.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
    }

    [Fact]
    public void SaveAs_DefaultOptions_MatchesLegacyAndPreservesTokens()
    {
        var dir = CreateTempDir("dnspy-save-default");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var originalType = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
            var originalToken = originalType.Token;
            var originalMethod = originalType.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify").Token;

            var legacyPath = Path.Combine(dir, "legacy.dll");
            var optionsPath = Path.Combine(dir, "options.dll");
            var editor = new AssemblyEditor();
            editor.SaveAs(assembly, legacyPath);
            var options = ModuleSaveOptions.CreateDefault(assembly.Module);
            options.WritePdb = false;
            editor.SaveAs(assembly, optionsPath, options);

            Assert.True(File.Exists(legacyPath));
            Assert.True(File.Exists(optionsPath));
            using var legacy = ModuleDefMD.Load(legacyPath);
            using var custom = ModuleDefMD.Load(optionsPath);
            foreach (var module in new[] { legacy, custom })
            {
                var type = module.Types.First(t => t.FullName == "DnSpy.SampleLibrary.TaskBoard");
                Assert.Equal((uint)originalToken, type.MDToken.Raw);
                Assert.Contains(type.Methods, m => m.Name == "Classify" && m.MDToken.Raw == (uint)originalMethod);
            }
            Assert.False(assembly.IsDirty);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void SaveAs_CustomPEAndCor20Options_RoundTripsAndRuns()
    {
        var dir = CreateTempDir("dnspy-save-custom");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var editor = new AssemblyEditor();
            var options = ModuleSaveOptions.CreateDefault(assembly.Module);
            options.WritePdb = false;
            options.PEHeadersOptions.TimeDateStamp = 0x12345678;
            options.PEHeadersOptions.Subsystem = dnlib.PE.Subsystem.WindowsGui;
            options.PEHeadersOptions.DllCharacteristics = dnlib.PE.DllCharacteristics.DynamicBase | dnlib.PE.DllCharacteristics.HighEntropyVA | dnlib.PE.DllCharacteristics.NxCompat;
            options.Cor20HeaderOptions.Flags = dnlib.DotNet.MD.ComImageFlags.ILOnly;
            options.MetadataOptions.Flags |= MetadataFlags.KeepOldMaxStack | MetadataFlags.AlwaysCreateStringsHeap;
            options.MetadataOptions.MetadataHeaderOptions.VersionString = "v4.0.30319";

            var savedPath = Path.Combine(dir, "custom.dll");
            editor.SaveAs(assembly, savedPath, options);
            Assert.True(File.Exists(savedPath));

            using (var stream = File.OpenRead(savedPath))
            using (var pe = new PEReader(stream))
            {
                var headers = pe.PEHeaders;
                Assert.NotNull(headers.PEHeader);
                Assert.NotNull(headers.CorHeader);
                Assert.Equal(System.Reflection.PortableExecutable.Subsystem.WindowsGui, headers.PEHeader!.Subsystem);
                Assert.Equal((System.Reflection.PortableExecutable.DllCharacteristics)(ushort)(dnlib.PE.DllCharacteristics.DynamicBase | dnlib.PE.DllCharacteristics.HighEntropyVA | dnlib.PE.DllCharacteristics.NxCompat), headers.PEHeader.DllCharacteristics);
                Assert.Equal(0x12345678, headers.CoffHeader.TimeDateStamp);
                Assert.True((headers.CorHeader!.Flags & CorFlags.ILOnly) != 0);
            }

            using (var reloaded = ModuleDefMD.Load(savedPath))
            {
                var type = reloaded.Types.First(t => t.FullName == "DnSpy.SampleLibrary.TaskBoard");
                Assert.NotNull(type);
                Assert.Contains(type.Methods, m => m.Name == "Classify");
                Assert.Contains(type.Methods, m => m.Name == "BuildReportAsync");
            }

            var alc = new AssemblyLoadContext("dnspy-saved-roundtrip", isCollectible: true);
            try
            {
                var loaded = alc.LoadFromAssemblyPath(savedPath);
                var workItemType = loaded.GetType("DnSpy.SampleLibrary.WorkItem", throwOnError: true)!;
                var priorityType = loaded.GetType("DnSpy.SampleLibrary.Priority", throwOnError: true)!;
                var item = Activator.CreateInstance(workItemType, 7, "Saved item", Enum.Parse(priorityType, "High"))!;
                Assert.Equal("#7 [High] Saved item", item.ToString());
            }
            finally
            {
                alc.Unload();
            }
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void ModuleSaveOptions_CustomFlagsAndMetadata_WriteAndReload()
    {
        var dir = CreateTempDir("dnspy-save-metadata");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var editor = new AssemblyEditor();
            var options = ModuleSaveOptions.CreateDefault(assembly.Module);
            options.WritePdb = false;
            options.ShareMethodBodies = false;
            options.AddCheckSum = true;
            options.PEHeadersOptions.Characteristics = options.PEHeadersOptions.Characteristics | dnlib.PE.Characteristics.LargeAddressAware;
            options.MetadataOptions.Flags = MetadataFlags.PreserveAll | MetadataFlags.KeepOldMaxStack | MetadataFlags.AlwaysCreateGuidHeap;
            options.MetadataOptions.PreserveOtherMetadataStreams = true;
            options.MetadataOptions.MetadataHeaderOptions.Signature = 0x424A5342;
            options.MetadataOptions.MetadataHeaderOptions.MajorVersion = 1;
            options.MetadataOptions.MetadataHeaderOptions.MinorVersion = 1;
            options.MetadataOptions.TablesHeapOptions.MajorVersion = 2;
            options.MetadataOptions.TablesHeapOptions.MinorVersion = 0;

            var writerOptions = options.CreateWriterOptions(assembly.Module);
            Assert.True(writerOptions.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
            Assert.True(writerOptions.MetadataOptions.Flags.HasFlag(MetadataFlags.KeepOldMaxStack));
            Assert.True(writerOptions.MetadataOptions.Flags.HasFlag(MetadataFlags.AlwaysCreateGuidHeap));
            Assert.Equal((uint?)0x424A5342, writerOptions.MetadataOptions.MetadataHeaderOptions.Signature);
            Assert.False(writerOptions.ShareMethodBodies);
            Assert.True(writerOptions.AddCheckSum);

            var savedPath = Path.Combine(dir, "metadata.dll");
            editor.SaveAs(assembly, savedPath, options);
            Assert.True(File.Exists(savedPath));
            using var reloaded = ModuleDefMD.Load(savedPath);
            Assert.NotNull(reloaded.Types.FirstOrDefault(t => t.FullName == "DnSpy.SampleLibrary.TaskBoard"));
            Assert.Contains("v4.0.30319", reloaded.Metadata.VersionString);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void SaveAs_DefaultOptions_WritesPdbWhenLoaded()
    {
        var dir = CreateTempDir("dnspy-save-pdb");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            Assert.NotNull(assembly.Module.PdbState);
            var options = ModuleSaveOptions.CreateDefault(assembly.Module);
            Assert.True(options.WritePdb);
            var savedPath = Path.Combine(dir, "withpdb.dll");
            new AssemblyEditor().SaveAs(assembly, savedPath, options);
            Assert.True(File.Exists(savedPath));
            Assert.True(File.Exists(Path.ChangeExtension(savedPath, ".pdb")), "Expected PDB next to saved assembly");
            Assert.DoesNotContain(Directory.GetFiles(dir), f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

            options.WritePdb = false;
            var noPdbPath = Path.Combine(dir, "nopdb.dll");
            new AssemblyEditor().SaveAs(assembly, noPdbPath, options);
            Assert.True(File.Exists(noPdbPath));
            Assert.False(File.Exists(Path.ChangeExtension(noPdbPath, ".pdb")));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void ModuleSaveOptions_Validation_RejectsUnsupportedOptions()
    {
        using var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(SamplePath, new AssemblyLoadOptions { LoadSymbols = false });
        Assert.Null(assembly.Module.PdbState);

        var options = ModuleSaveOptions.CreateDefault(assembly.Module);
        Assert.False(options.WritePdb);
        options.WritePdb = true;
        Assert.Contains("PDB", options.GetValidationError(assembly.Module)!, StringComparison.OrdinalIgnoreCase);
        var editor = new AssemblyEditor();
        var dir = CreateTempDir("dnspy-save-invalid");
        try
        {
            Assert.Throws<InvalidOperationException>(() => editor.SaveAs(assembly, Path.Combine(dir, "bad.dll"), options));

            options.WritePdb = false;
            options.MetadataOptions.MetadataHeaderOptions.VersionString = new string('x', 300);
            Assert.Contains("VersionString", options.GetValidationError(assembly.Module)!);
            options.MetadataOptions.MetadataHeaderOptions.VersionString = "v4.0.30319";
            options.PEHeadersOptions.FileAlignment = 0;
            Assert.Contains("FileAlignment", options.GetValidationError(assembly.Module)!);
            options.PEHeadersOptions.FileAlignment = 512;
            options.PEHeadersOptions.NumberOfRvaAndSizes = 17;
            Assert.Contains("NumberOfRvaAndSizes", options.GetValidationError(assembly.Module)!);
            options.PEHeadersOptions.NumberOfRvaAndSizes = 16;
            options.UseMixedMode = true;
            Assert.Contains("Mixed-mode", options.GetValidationError(assembly.Module)!, StringComparison.OrdinalIgnoreCase);
            options.UseMixedMode = false;
            Assert.Null(options.GetValidationError(assembly.Module));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void SaveAs_SamePathWithOptions_ClearsInMemoryEdits()
    {
        var dir = CreateTempDir("dnspy-save-same");
        try
        {
            var sourceCopy = Path.Combine(dir, "DnSpy.SampleLibrary.dll");
            File.Copy(SamplePath, sourceCopy, overwrite: true);
            var pdb = Path.ChangeExtension(SamplePath, ".pdb");
            if (File.Exists(pdb))
                File.Copy(pdb, Path.ChangeExtension(sourceCopy, ".pdb"), overwrite: true);
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(sourceCopy);
            var editor = new AssemblyEditor();
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
            Assert.True(editor.Rename(typeNode, "RenamedWorkItem").Success);
            Assert.True(assembly.HasInMemoryEdits);
            var options = ModuleSaveOptions.CreateDefault(assembly.Module);
            options.WritePdb = false;
            editor.SaveAs(assembly, sourceCopy, options);
            Assert.False(assembly.IsDirty);
            Assert.False(assembly.HasInMemoryEdits);
            using var reloaded = ModuleDefMD.Load(sourceCopy);
            Assert.Contains(reloaded.Types, t => t.FullName == "DnSpy.SampleLibrary.RenamedWorkItem");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void SaveAs_InvalidPathAnd_CancelledWrite_Throws()
    {
        using var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(SamplePath);
        var editor = new AssemblyEditor();
        Assert.Throws<InvalidOperationException>(() => editor.SaveAs(assembly, "", ModuleSaveOptions.CreateDefault(assembly.Module)));
        Assert.Throws<InvalidOperationException>(() => editor.SaveAs(assembly, "   "));
        var dir = CreateTempDir("dnspy-save-dir");
        try
        {
            Assert.Throws<IOException>(() => editor.SaveAs(assembly, dir));
            Assert.Throws<IOException>(() => editor.SaveAs(assembly, dir, ModuleSaveOptions.CreateDefault(assembly.Module)));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void ModuleSaveOptions_ModuleKindMapping()
    {
        using var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(SamplePath);
        var options = ModuleSaveOptions.CreateDefault(assembly.Module);
        options.ModuleKind = ModuleKind.Windows;
        options.PEHeadersOptions.Subsystem = dnlib.PE.Subsystem.WindowsGui;
        var writer = options.CreateWriterOptions(assembly.Module);
        Assert.Equal(ModuleKind.Windows, writer.ModuleKind);
        Assert.Equal(dnlib.PE.Subsystem.WindowsGui, writer.PEHeadersOptions.Subsystem);

        options.ModuleKind = ModuleKind.NetModule;
        options.PEHeadersOptions.Subsystem = dnlib.PE.Subsystem.WindowsCui;
        writer = options.CreateWriterOptions(assembly.Module);
        Assert.Equal(ModuleKind.NetModule, writer.ModuleKind);
        Assert.Equal(dnlib.PE.Subsystem.WindowsCui, writer.PEHeadersOptions.Subsystem);
    }


    [Fact]
    public async Task Export_Cli_SingleAssembly_WritesOneCanonicalTreeAndReportsActualFileCount()
    {
        var root = CreateTempDir("dnspy-export-cli-single");
        try
        {
            var cliPath = typeof(DnSpy.Cli.Program).Assembly.Location;
            var run = await RunProcessAsync("dotnet", cliPath, "export", SamplePath, "-o", root,
                "--sdk-project", "--no-sln", "--no-resources", "--no-baml");
            Assert.True(run.ExitCode == 0, run.Output);

            var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToList();
            Assert.NotEmpty(files);
            Assert.Single(files, f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files, f => f.StartsWith("DnSpy.SampleLibrary/", StringComparison.Ordinal));
            Assert.DoesNotContain(files, f => !f.Contains('/'));
            Assert.Single(files, f => f.EndsWith("TaskBoard.cs", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(files.Count, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            var match = System.Text.RegularExpressions.Regex.Match(run.Output, @"\((\d+) files\)");
            Assert.True(match.Success, run.Output);
            Assert.Equal(files.Count, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            var projectLine = run.Output.Split('\n').First(l => l.TrimStart().StartsWith("Project: ", StringComparison.Ordinal));
            Assert.Contains("DnSpy.SampleLibrary", projectLine);
            Assert.Contains("DnSpy.SampleLibrary.csproj", projectLine);
            Assert.True(File.Exists(projectLine[(projectLine.IndexOf("Project: ", StringComparison.Ordinal) + "Project: ".Length)..].Trim()));
        }
        finally
        {
            TryDelete(root);
        }
    }


    [Fact]
    public void Export_UserGacPaths_OmitsHintPathForReferencesInUserGac()
    {
        var root = CreateTempDir("dnspy-export-usergac-out");
        var srcDir = CreateTempDir("dnspy-export-usergac-src");
        var gacDir = CreateTempDir("dnspy-export-usergac-gac");
        try
        {
            var depPath = Path.Combine(gacDir, "GacDep.dll");
            using (var dep = ModuleDefMD.Load(SamplePath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
            {
                dep.Assembly!.Name = "GacDep";
                dep.Name = "GacDep.dll";
                using var stream = File.Create(depPath);
                dep.Write(stream, new ModuleWriterOptions(dep) { Logger = DummyLogger.NoThrowInstance });
            }
            var mainPath = CreateModifiedAssembly(Path.Combine(srcDir, "Main.dll"), module =>
            {
                var asmRef = new AssemblyRefUser("GacDep", new Version(1, 0, 0, 0));
                var typeRef = new TypeRefUser(module, "DnSpy.SampleLibrary", "TaskBoard", asmRef);
                var holder = new TypeDefUser("GacHolder", "Holder", module.CorLibTypes.Object.TypeDefOrRef);
                holder.Fields.Add(new FieldDefUser("Board", new FieldSig(typeRef.ToTypeSig())));
                module.Types.Add(holder);
                module.UpdateRowId(holder);
            });
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(mainPath, new AssemblyLoadOptions { SearchDirectories = new[] { gacDir } });
            var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = false,
                UseSdkStyleProjectFormat = false,
                ProjectVersion = ProjectVersion.VS2010,
                UnpackResources = false,
                DecompileXaml = false,
                UserGacPaths = new[] { gacDir },
            });
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            var doc = System.Xml.Linq.XDocument.Load(result.ProjectFile);
            var reference = doc.Descendants().First(e => e.Name.LocalName == "Reference" && (string?)e.Attribute("Include") == "GacDep");
            Assert.Null(reference.Elements().FirstOrDefault(e => e.Name.LocalName == "HintPath"));
        }
        finally
        {
            TryDelete(root);
            TryDelete(srcDir);
            TryDelete(gacDir);
        }
    }


    [Fact]
    public void Export_AppliesDecompilerPreferencesToCSharpSources()
    {
        var root = CreateTempDir("dnspy-export-prefs");
        try
        {
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(SamplePath);
            var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
            {
                TargetDirectory = root,
                CreateSolution = false,
                UseSdkStyleProjectFormat = true,
                UnpackResources = false,
                DecompileXaml = false,
                Preferences = new DecompilerPreferences
                {
                    ShowTokenAndRvaComments = false,
                    IndentationString = "  ",
                    HexadecimalNumbers = true,
                },
            });
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            var taskBoardRel = result.Files.First(f => f.EndsWith("TaskBoard.cs", StringComparison.OrdinalIgnoreCase));
            var taskBoard = File.ReadAllText(Path.Combine(root, taskBoardRel));
            Assert.DoesNotContain("// Token: 0x", taskBoard);
            Assert.Contains("\n  public", taskBoard);
            Assert.Contains("0x64", taskBoard);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public SynchronousProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}
