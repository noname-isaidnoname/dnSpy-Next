using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class ClassicGacCatalogTests
{
    [Fact]
    public void ClassicGacFindsMonoAndV4LayoutsAndResolverPrefersExactMatch()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-core-gac-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "gac");
        var previous = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        try
        {
            var monoDir = Path.Combine(root, "ClassicLib", "4.0.0.0__b77a5c561934e089");
            var v4Dir = Path.Combine(root, "GAC_MSIL", "ClassicLib", "v4.0_4.1.0.0__b77a5c561934e089");
            Directory.CreateDirectory(monoDir);
            Directory.CreateDirectory(v4Dir);
            WriteAssembly(Path.Combine(monoDir, "ClassicLib.dll"), "ClassicLib", new Version(4, 0, 0, 0));
            WriteAssembly(Path.Combine(v4Dir, "ClassicLib.dll"), "ClassicLib", new Version(4, 1, 0, 0));
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", root);

            Assert.Equal(Path.GetFullPath(Path.Combine(monoDir, "ClassicLib.dll")),
                ClassicGacCatalog.FindInGac("ClassicLib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            Assert.Equal(Path.GetFullPath(Path.Combine(v4Dir, "ClassicLib.dll")),
                ClassicGacCatalog.FindInGac("ClassicLib, Version=4.1.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            Assert.Equal(Path.GetFullPath(Path.Combine(v4Dir, "ClassicLib.dll")),
                ClassicGacCatalog.FindInGac("ClassicLib"));

            var resolver = new WorkspaceAssemblyResolver();
            var resolved = resolver.Resolve(new AssemblyNameInfo("ClassicLib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"), null);
            Assert.NotNull(resolved);
            Assert.Equal("ClassicLib", resolved!.Name);
            Assert.Equal(Path.GetFullPath(Path.Combine(monoDir, "ClassicLib.dll")), resolved.ManifestModule.Location);

            resolver.UseClassicGac = false;
            var resolverNoGac = new WorkspaceAssemblyResolver { UseClassicGac = false };
            var missing = resolverNoGac.Resolve(new AssemblyNameInfo("ClassicLib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"), null);
            Assert.Null(missing);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previous);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void WorkspaceResolverResolvesClassicMscorlibFromGacForFrameworkModule()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-core-gac-ref-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "gac");
        var previous = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        try
        {
            var mscorlibDir = Path.Combine(root, "GAC_MSIL", "mscorlib", "v4.0_4.0.0.0__b77a5c561934e089");
            Directory.CreateDirectory(mscorlibDir);
            var mscorlibPath = Path.Combine(mscorlibDir, "mscorlib.dll");
            WriteAssembly(mscorlibPath, "mscorlib", new Version(4, 0, 0, 0), ("System", "Object"));
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", root);

            var mainPath = Path.Combine(dir, "FrameworkApp.dll");
            var module = new ModuleDefUser("FrameworkApp") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
            var asm = new AssemblyDefUser("FrameworkApp", new Version(1, 0, 0, 0));
            asm.Modules.Add(module);
            module.Types.Add(new TypeDefUser("<Module>"));
            var mscorlibRef = new AssemblyRefUser(new AssemblyNameInfo("mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            module.UpdateRowId(mscorlibRef);
            var objectRef = new TypeRefUser(module, "System", "Object", mscorlibRef);
            var appType = new TypeDefUser("", "Program", objectRef)
            {
                Attributes = TypeAttributes.Public | TypeAttributes.Class,
            };
            module.Types.Add(appType);
            module.Write(mainPath, new ModuleWriterOptions(module));

            using var workspace = new AssemblyWorkspace();
            var loaded = workspace.LoadAssembly(mainPath, new AssemblyLoadOptions { LoadSymbols = false });
            var typeRef = loaded.Module.GetTypeRefs().First(t => t.Name == "Object");
            var resolved = typeRef.ResolveTypeDef();
            Assert.NotNull(resolved);
            Assert.Equal("System.Object", resolved!.FullName);
            Assert.Equal(Path.GetFullPath(mscorlibPath), resolved.Module.Location);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previous);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ClassicGacFullNameMatchesExactVersionCultureAndPublicKeyToken()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-core-gac-exact-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "gac");
        var previous = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        try
        {
            var mono4 = Path.Combine(root, "ExactLib", "4.0.0.0__b77a5c561934e089");
            var v4 = Path.Combine(root, "GAC_MSIL", "ExactLib", "v4.0_4.1.0.0__b77a5c561934e089");
            var v4es = Path.Combine(root, "GAC_MSIL", "ExactLib", "v4.0_4.2.0.0_es_b77a5c561934e089");
            Directory.CreateDirectory(mono4);
            Directory.CreateDirectory(v4);
            Directory.CreateDirectory(v4es);
            WriteAssembly(Path.Combine(mono4, "ExactLib.dll"), "ExactLib", new Version(4, 0, 0, 0));
            WriteAssembly(Path.Combine(v4, "ExactLib.dll"), "ExactLib", new Version(4, 1, 0, 0));
            WriteAssembly(Path.Combine(v4es, "ExactLib.dll"), "ExactLib", new Version(4, 2, 0, 0));
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", root);

            Assert.Equal(Path.GetFullPath(Path.Combine(mono4, "ExactLib.dll")),
                ClassicGacCatalog.FindInGac("ExactLib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            Assert.Equal(Path.GetFullPath(Path.Combine(v4es, "ExactLib.dll")),
                ClassicGacCatalog.FindInGac("ExactLib, Version=4.2.0.0, Culture=es, PublicKeyToken=b77a5c561934e089"));
            Assert.Equal(Path.GetFullPath(Path.Combine(v4, "ExactLib.dll")),
                ClassicGacCatalog.FindInGac("ExactLib, Version=4.1.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            // PublicKeyToken=null must not match a strong-named GAC entry, and a mismatched token
            // must not match either.
            Assert.Null(ClassicGacCatalog.FindInGac("ExactLib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=null"));
            Assert.Null(ClassicGacCatalog.FindInGac("ExactLib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=1234567890abcdef"));
            // Requesting the wrong culture must not return the neutral/culture-specific entry.
            Assert.Null(ClassicGacCatalog.FindInGac("ExactLib, Version=4.1.0.0, Culture=fr, PublicKeyToken=b77a5c561934e089"));
            // Exact-version resolver lookups do not bind an arbitrary unknown version.
            Assert.Null(ClassicGacCatalog.FindInGac("ExactLib, Version=9.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089",
                Array.Empty<string>(), includeSystemRoots: true, exactVersion: true));
            // Simple names still select the highest available version.
            Assert.Equal(Path.GetFullPath(Path.Combine(v4es, "ExactLib.dll")), ClassicGacCatalog.FindInGac("ExactLib"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previous);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ClassicGacReadsWindowsV2AndV4LayoutsOnAnyPlatform()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-core-gac-windows-" + Guid.NewGuid().ToString("N"));
        var windir = Path.Combine(dir, "windows");
        var fixture = Path.Combine(dir, "empty");
        Directory.CreateDirectory(fixture);
        var previousWindir = Environment.GetEnvironmentVariable("WINDIR");
        var previousFixture = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        var previousMono = Environment.GetEnvironmentVariable("MONO_GAC_PREFIX");
        try
        {
            var v2Dir = Path.Combine(windir, "assembly", "GAC_MSIL", "WinLib", "2.0.0.0__b77a5c561934e089");
            var v4Dir = Path.Combine(windir, "Microsoft.NET", "assembly", "GAC_MSIL", "WinLib", "v4.0_4.0.0.0__b77a5c561934e089");
            var v4CultureDir = Path.Combine(windir, "Microsoft.NET", "assembly", "GAC_MSIL", "WinLib", "v4.0_4.0.0.0_es_b77a5c561934e089");
            Directory.CreateDirectory(v2Dir);
            Directory.CreateDirectory(v4Dir);
            Directory.CreateDirectory(v4CultureDir);
            WriteAssembly(Path.Combine(v2Dir, "WinLib.dll"), "WinLib", new Version(2, 0, 0, 0));
            WriteAssembly(Path.Combine(v4Dir, "WinLib.dll"), "WinLib", new Version(4, 0, 0, 0));
            WriteAssembly(Path.Combine(v4CultureDir, "WinLib.dll"), "WinLib", new Version(4, 0, 0, 0));
            Environment.SetEnvironmentVariable("WINDIR", windir);
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", fixture);
            Environment.SetEnvironmentVariable("MONO_GAC_PREFIX", fixture);

            Assert.Equal(Path.GetFullPath(Path.Combine(v2Dir, "WinLib.dll")),
                ClassicGacCatalog.FindInGac("WinLib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            Assert.Equal(Path.GetFullPath(Path.Combine(v4Dir, "WinLib.dll")),
                ClassicGacCatalog.FindInGac("WinLib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            Assert.Equal(Path.GetFullPath(Path.Combine(v4CultureDir, "WinLib.dll")),
                ClassicGacCatalog.FindInGac("WinLib, Version=4.0.0.0, Culture=es, PublicKeyToken=b77a5c561934e089"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINDIR", previousWindir);
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previousFixture);
            Environment.SetEnvironmentVariable("MONO_GAC_PREFIX", previousMono);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void WorkspaceResolverMapsClassicMscorlibToCoreLibWhenNoClassicGacExists()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-core-gac-fallback-" + Guid.NewGuid().ToString("N"));
        var fixture = Path.Combine(dir, "empty");
        Directory.CreateDirectory(fixture);
        var previousGac = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        var previousWindir = Environment.GetEnvironmentVariable("WINDIR");
        var previousMono = Environment.GetEnvironmentVariable("MONO_GAC_PREFIX");
        try
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", fixture);
            Environment.SetEnvironmentVariable("WINDIR", fixture);
            Environment.SetEnvironmentVariable("MONO_GAC_PREFIX", fixture);
            var mainPath = Path.Combine(dir, "FrameworkApp.dll");
            var module = new ModuleDefUser("FrameworkApp") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
            var asm = new AssemblyDefUser("FrameworkApp", new Version(1, 0, 0, 0));
            asm.Modules.Add(module);
            module.Types.Add(new TypeDefUser("<Module>"));
            var mscorlibRef = new AssemblyRefUser(new AssemblyNameInfo("mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
            module.UpdateRowId(mscorlibRef);
            var objectRef = new TypeRefUser(module, "System", "Object", mscorlibRef);
            module.Types.Add(new TypeDefUser("", "Program", objectRef) { Attributes = TypeAttributes.Public | TypeAttributes.Class });
            module.Write(mainPath, new ModuleWriterOptions(module));

            using var workspace = new AssemblyWorkspace();
            var loaded = workspace.LoadAssembly(mainPath, new AssemblyLoadOptions { LoadSymbols = false });
            var resolved = loaded.Module.GetTypeRefs().First(t => t.Name == "Object").ResolveTypeDef();
            Assert.NotNull(resolved);
            Assert.Equal("System.Object", resolved!.FullName);
            Assert.Equal(Path.GetFullPath(typeof(object).Assembly.Location), Path.GetFullPath(resolved.Module.Location));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previousGac);
            Environment.SetEnvironmentVariable("WINDIR", previousWindir);
            Environment.SetEnvironmentVariable("MONO_GAC_PREFIX", previousMono);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void WriteAssembly(string path, string name, Version version, (string Namespace, string Name)? extraType = null)
    {
        var module = new ModuleDefUser(name) { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
        var asm = new AssemblyDefUser(name, version);
        asm.Modules.Add(module);
        if (extraType is { } t)
        {
            module.Types.Add(new TypeDefUser(t.Namespace, t.Name, new TypeRefUser(module, "System", "Object", module.CorLibTypes.AssemblyRef))
            {
                Attributes = TypeAttributes.Public | TypeAttributes.Class,
            });
        }
        var type = new TypeDefUser("", "Widget", new TypeRefUser(module, "System", "Object", module.CorLibTypes.AssemblyRef))
        {
            Attributes = TypeAttributes.Public | TypeAttributes.Class,
        };
        module.Types.Add(type);
        module.Write(path, new ModuleWriterOptions(module));
    }
}
