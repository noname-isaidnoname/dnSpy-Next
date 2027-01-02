using System;
using System.Collections.Generic;
using System.Linq;
using DnSpy.Core;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class ExtensionTreeProviderTests
{
    private sealed class TestProvider : IAssemblyTreeExtensionProvider
    {
        public int AssemblyCalls { get; private set; }
        public int ModuleCalls { get; private set; }
        public IReadOnlyList<AssemblyTreeNode> GetChildren(LoadedAssembly assembly, ModuleDef? module)
        {
            if (module is null)
            {
                AssemblyCalls++;
                return new[]
                {
                    AssemblyTreeNode.CreateExtensionNode("legacy-assembly-node", "Legacy Assembly Node", assembly, "Folder",
                        new TestContent("Legacy Assembly Node"), null, false),
                };
            }
            ModuleCalls++;
            return new[]
            {
                AssemblyTreeNode.CreateExtensionNode("legacy-module-node", "Legacy Module Node", assembly, "Folder",
                    new TestContent("Legacy Module Node"), null, false),
            };
        }
    }

    private sealed class TestContent : IExtensionTreeNodeContent
    {
        public TestContent(string title) => DocumentTitle = title;
        public string DocumentTitle { get; }
        public bool Activate() => true;
        public string? GetDocumentText() => DocumentTitle + " text";
    }

    [Fact]
    public void ExtensionTreeProvidersContributeAssemblyAndModuleNodesAndCanBeRemoved()
    {
        var provider = new TestProvider();
        AssemblyTreeExtensionPoints.AddProvider(provider);
        try
        {
            using var workspace = new AssemblyWorkspace();
            var loaded = workspace.LoadAssembly(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location);
            var rootChildren = loaded.Tree.GetChildren();
            var legacyAssemblyNode = Assert.Single(rootChildren, c => c.DisplayName == "Legacy Assembly Node");
            var content = Assert.IsAssignableFrom<IExtensionTreeNodeContent>(legacyAssemblyNode.MetadataObject);
            Assert.Equal("Legacy Assembly Node text", content.GetDocumentText());
            Assert.True(provider.AssemblyCalls >= 1);

            var moduleNode = rootChildren.First(c => c.Category == AssemblyNodeCategory.Module);
            var moduleChildren = moduleNode.GetChildren();
            Assert.Contains(moduleChildren, c => c.DisplayName == "Legacy Module Node");
            Assert.True(provider.ModuleCalls >= 1);
        }
        finally
        {
            AssemblyTreeExtensionPoints.RemoveProvider(provider);
        }
        using var workspace2 = new AssemblyWorkspace();
        var loaded2 = workspace2.LoadAssembly(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location);
        Assert.DoesNotContain(loaded2.Tree.GetChildren(), c => c.DisplayName == "Legacy Assembly Node");
    }
}
