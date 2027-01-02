using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class LegacyExtensionRegistryTests
{
    private sealed class TestHost : IExtensionHost
    {
        public string AppVersion => "1.0.0";
        public void RegisterFeature(ExtensionFeature feature) { }
        public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) { }
    }

    [Fact]
    public void RegistrySkipsClassicXdlExtensionsTargetingDnSpyContracts()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-classic-skip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "Classic.Sample.x.dll");
            var references = new List<MetadataReference>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string path)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !seen.Add(path)) return;
                references.Add(MetadataReference.CreateFromFile(path));
            }
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
                foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                    if (Path.GetFileNameWithoutExtension(path) is "System.Private.CoreLib" or "System.Runtime" or "netstandard")
                        Add(path);
            Add(typeof(dnSpy.Contracts.Extension.IExtension).Assembly.Location);
            Add(typeof(System.ComponentModel.Composition.ExportAttribute).Assembly.Location);
            var compilation = CSharpCompilation.Create(
                "Classic.Sample.x",
                new[] { CSharpSyntaxTree.ParseText("public class ClassicExtension : dnSpy.Contracts.Extension.IAutoLoaded {}") },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var emitted = compilation.Emit(file);
            if (!emitted.Success)
                throw new InvalidOperationException(string.Join("; ", emitted.Diagnostics.Select(d => d.ToString())));

            var registry = new ExtensionRegistry();
            registry.Discover(new TestHost(), Array.Empty<Assembly>(), dir);
            Assert.Empty(registry.Extensions);
            Assert.Empty(registry.DiscoveredAssemblies);
            Assert.Empty(registry.Failures);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
