// GPLv3-compatible classic dnSpy misc contract shims: Menus, Search, App, Controls, Settings.Dialog, Tabs
// (subset adapted from dnSpy, Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using dnlib.DotNet;
using dnSpy.Contracts.Command;
using dnSpy.Contracts.Documents;
using dnSpy.Contracts.Documents.TreeView;
using dnSpy.Contracts.Decompiler;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.Text.Classification;

namespace dnSpy.Contracts.App
{
    public interface IOpenFromGAC
    {
        string[] GetPaths(Window? ownerWindow = null);
        ModuleDef[] OpenAssemblies(bool isAutoLoaded = false, Window? ownerWindow = null);
    }
}

namespace dnSpy.Contracts.Controls
{
    public interface IZoomable
    {
        double ZoomValue { get; }
    }
}

namespace dnSpy.Contracts.Menus
{
    public interface IContextMenuInitializer
    {
        void Initialize(IMenuItemContext context, ContextMenu menu);
    }

    public interface IContextMenuProvider
    {
        void Show(FrameworkElement? elem);
    }

    public readonly struct GuidObjectsProviderArgs
    {
        public GuidObject CreatorObject { get; }
        public bool OpenedFromKeyboard { get; }
        public GuidObjectsProviderArgs(GuidObject creatorObject, bool openedFromKeyboard)
        {
            CreatorObject = creatorObject;
            OpenedFromKeyboard = openedFromKeyboard;
        }
    }

    public interface IGuidObjectsProvider
    {
        IEnumerable<GuidObject> GetGuidObjects(GuidObjectsProviderArgs args);
    }

    public sealed class CreatedMenuItem
    {
        public IMenuItemMetadata Metadata { get; }
        public IMenuItem MenuItem { get; }
        public CreatedMenuItem(IMenuItemMetadata metadata, IMenuItem menuItem)
        {
            Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
            MenuItem = menuItem ?? throw new ArgumentNullException(nameof(menuItem));
        }
    }

    public interface IMenuItemProvider
    {
        IEnumerable<CreatedMenuItem> Create(IMenuItemContext context);
    }

    public interface IMenuService
    {
        Menu CreateMenu(Guid menuGuid, System.Windows.IInputElement? owner);
        IContextMenuProvider InitializeContextMenu(FrameworkElement elem, string uiGuid, IGuidObjectsProvider guidObjectsProvider, IContextMenuInitializer? contextMenuInitializer = null, string? tag = null);
        IContextMenuProvider InitializeContextMenu(FrameworkElement elem, Guid guid, IGuidObjectsProvider guidObjectsProvider, IContextMenuInitializer? contextMenuInitializer = null, Guid? tag = null);
    }

    public abstract class CommandTargetMenuItemBase : MenuItemBase
    {
        private readonly Guid _group;
        private readonly int _cmdId;
        protected CommandTargetMenuItemBase(StandardIds cmdId) : this(CommandConstants.StandardGroup, (int)cmdId) { }
        protected CommandTargetMenuItemBase(TextEditorIds cmdId) : this(CommandConstants.TextEditorGroup, (int)cmdId) { }
        protected CommandTargetMenuItemBase(Guid group, int cmdId)
        {
            _group = group;
            _cmdId = cmdId;
        }
        protected abstract ICommandTarget? GetCommandTarget(IMenuItemContext context);
        public override bool IsVisible(IMenuItemContext context) => GetCommandTarget(context) is not null;
        public override bool IsEnabled(IMenuItemContext context) => GetCommandTarget(context)?.CanExecute(_group, _cmdId) == CommandTargetStatus.Handled;
        public override void Execute(IMenuItemContext context) => GetCommandTarget(context)?.Execute(_group, _cmdId);
    }

    public abstract class CommandTargetMenuItemBase<TContext> : MenuItemBase<TContext> where TContext : class
    {
        private readonly Guid _group;
        private readonly int _cmdId;
        protected CommandTargetMenuItemBase(StandardIds cmdId) : this(CommandConstants.StandardGroup, (int)cmdId) { }
        protected CommandTargetMenuItemBase(TextEditorIds cmdId) : this(CommandConstants.TextEditorGroup, (int)cmdId) { }
        protected CommandTargetMenuItemBase(Guid group, int cmdId)
        {
            _group = group;
            _cmdId = cmdId;
        }
        protected abstract ICommandTarget? GetCommandTarget(TContext context);
        public override bool IsVisible(TContext context) => GetCommandTarget(context) is not null;
        public override bool IsEnabled(TContext context) => GetCommandTarget(context)?.CanExecute(_group, _cmdId) == CommandTargetStatus.Handled;
        public override void Execute(TContext context) => GetCommandTarget(context)?.Execute(_group, _cmdId);
    }
}

namespace dnSpy.Contracts.Settings.Dialog
{
    public interface IAppSettingsService
    {
        void Show(Window? owner = null);
        void Show(Guid guid, Window? owner = null);
    }

    public interface IAppSettingsPageContainer { }

    public interface IAppSettingsPageContainerMetadata
    {
        string? ParentGuid { get; }
        string Guid { get; }
        double Order { get; }
        string Title { get; }
        string? Icon { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportAppSettingsPageContainerAttribute : ExportAttribute, IAppSettingsPageContainerMetadata
    {
        public ExportAppSettingsPageContainerAttribute(string title, string guid, double order = double.MaxValue, string? parentGuid = null, string? icon = null)
            : base(typeof(IAppSettingsPageContainer))
        {
            ParentGuid = parentGuid;
            Guid = guid ?? throw new ArgumentNullException(nameof(guid));
            Order = order;
            Title = title ?? throw new ArgumentNullException(nameof(title));
            Icon = icon;
        }
        public string? ParentGuid { get; }
        public string Guid { get; }
        public double Order { get; }
        public string Title { get; }
        public string? Icon { get; }
    }
}

namespace dnSpy.Contracts.Tabs
{
    public enum TabContentVisibilityEvent { Added, Removed, Visible, Hidden }

    public interface ITabContent
    {
        object? UIObject { get; }
        string? Title { get; }
        object? ToolTip { get; }
        System.Windows.IInputElement? FocusedElement { get; }
        void OnVisibilityChanged(TabContentVisibilityEvent visEvent);
    }
}

namespace dnSpy.Contracts.Search
{
    [Flags]
    public enum VisibleMembersFlags
    {
        AssemblyDef = 0x00000001,
        ModuleDef = 0x00000002,
        Namespace = 0x00000004,
        TypeDef = 0x00000008,
        FieldDef = 0x00000010,
        MethodDef = 0x00000020,
        PropertyDef = 0x00000040,
        EventDef = 0x00000080,
        AssemblyRef = 0x00000100,
        BaseTypes = 0x00000200,
        DerivedTypes = 0x00000400,
        ModuleRef = 0x00000800,
        ResourceList = 0x00001000,
        NonNetFile = 0x00002000,
        GenericTypeDef = 0x00004000,
        NonGenericTypeDef = 0x00008000,
        EnumTypeDef = 0x00010000,
        InterfaceTypeDef = 0x00020000,
        ClassTypeDef = 0x00040000,
        StructTypeDef = 0x00080000,
        DelegateTypeDef = 0x00100000,
        MethodBody = 0x00200000,
        InstanceConstructor = 0x00400000,
        ParamDefs = 0x00800000,
        ParamDef = 0x01000000,
        Locals = 0x02000000,
        Local = 0x04000000,
        Resource = 0x08000000,
        ResourceElement = 0x10000000,
        Other = 0x20000000,
        Attributes = 0x40000000,
        TypeDefOther = GenericTypeDef | NonGenericTypeDef | EnumTypeDef | InterfaceTypeDef | ClassTypeDef | StructTypeDef | DelegateTypeDef,
        AnyTypeDef = TypeDef | TypeDefOther,
        TreeViewAll = AssemblyDef | ModuleDef | Namespace | TypeDef | FieldDef | MethodDef | PropertyDef | EventDef |
                      AssemblyRef | BaseTypes | DerivedTypes | ModuleRef | ResourceList | NonNetFile | Resource | ResourceElement | Other,
    }

    public sealed class DocumentSearcherOptions
    {
        public static readonly int DEFAULT_MAX_RESULTS = 10000;
        public int MaxResults { get; set; } = DEFAULT_MAX_RESULTS;
        public ISearchComparer? SearchComparer { get; set; }
        public IDocumentTreeNodeFilter? Filter { get; set; }
        public bool SearchDecompiledData { get; set; } = true;
        public bool SearchCompilerGeneratedMembers { get; set; } = true;
        public DocumentSearcherOptions() { }
        public DocumentSearcherOptions Clone() => CopyTo(new DocumentSearcherOptions());
        public DocumentSearcherOptions CopyTo(DocumentSearcherOptions other)
        {
            other.MaxResults = MaxResults;
            other.SearchComparer = SearchComparer;
            other.Filter = Filter;
            other.SearchDecompiledData = SearchDecompiledData;
            other.SearchCompilerGeneratedMembers = SearchCompilerGeneratedMembers;
            return other;
        }
    }

    public interface ISearchComparer
    {
        bool IsMatch(string searchText, object value);
    }

    public interface ISearchResult
    {
        IDsDocument? Document { get; }
        object? Object { get; }
        object? ObjectInfo { get; }
        void RefreshUI();
    }

    public interface ISearchResultReferenceProvider
    {
        object? Reference { get; }
    }

    public sealed class SearchResultEventArgs : EventArgs
    {
        public ISearchResult[] Results { get; }
        public SearchResultEventArgs(ISearchResult[] results) => Results = results;
    }

    public interface IDocumentSearcher
    {
        IDecompiler Decompiler { get; set; }
        bool SyntaxHighlight { get; set; }
        bool TooManyResults { get; }
        ISearchResult? SearchingResult { get; }
        event EventHandler<SearchResultEventArgs>? OnNewSearchResults;
        event EventHandler? OnSearchCompleted;
        void Start(IEnumerable<DsDocumentNode> nodes);
        void Start(IEnumerable<SearchTypeInfo> typeInfos);
        void Cancel();
    }

    public sealed class SearchTypeInfo { }

    public interface IDocumentSearcherProvider
    {
        IDocumentSearcher Create(DocumentSearcherOptions options, IDocumentTreeView documentTreeView);
    }

    public static class SearchComparerFactory
    {
        public static ISearchComparer Create(string searchText, bool isCaseSensitive, bool isRegex, bool isLiteral) => new SimpleSearchComparer(searchText, isCaseSensitive);
        public static ISearchComparer CreateLiteral(string searchText, bool isCaseSensitive, bool isRegex, bool isLiteral) => new SimpleSearchComparer(searchText, isCaseSensitive);
        public static Regex? TryCreateRegEx(string pattern, bool isCaseSensitive = false) => null;
        public static long? TryParseInt64(string text) => long.TryParse(text, out var v) ? v : null;
        public static ulong? TryParseUInt64(string text) => ulong.TryParse(text, out var v) ? v : null;
        private sealed class SimpleSearchComparer : ISearchComparer
        {
            private readonly string _searchText;
            private readonly StringComparison _comparison;
            public SimpleSearchComparer(string searchText, bool isCaseSensitive)
            {
                _searchText = searchText ?? string.Empty;
                _comparison = isCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            }
            public bool IsMatch(string searchText, object value) => (value?.ToString() ?? string.Empty).IndexOf(_searchText, _comparison) >= 0;
        }
    }

    public sealed class EntryPointDocumentTreeNodeFilter : IDocumentTreeNodeFilter
    {
        private readonly ModuleDef? _module;
        private readonly AssemblyDef? _assembly;
        public EntryPointDocumentTreeNodeFilter(ModuleDef module)
        {
            _module = module;
            _assembly = module?.Assembly;
        }
        public DocumentTreeNodeFilterResult GetResult(string name, IDsDocument? document) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(IDsDocument document) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(AssemblyDef asm) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(AssemblyRef asmRef) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(ModuleDef module) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(ModuleRef moduleRef) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(TypeDef type) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(MethodDef method) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(MethodDef method, ParamDef param) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(MethodDef method, dnlib.DotNet.Emit.Local local) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(FieldDef field) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(PropertyDef property) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(EventDef @event) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(ResourcesFolderNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(Documents.TreeView.Resources.ResourceNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(Documents.TreeView.Resources.ResourceElementNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(BaseTypeFolderNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(BaseTypeNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(DerivedTypesFolderNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(DerivedTypeNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResult(ReferencesFolderNode node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResultOther(DocumentTreeNodeData node) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResultAttributes(IHasCustomAttribute provider) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResultBody(MethodDef method) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResultParamDefs(MethodDef method) => new(FilterType.Default, true);
        public DocumentTreeNodeFilterResult GetResultLocals(MethodDef method) => new(FilterType.Default, true);
    }

    public abstract class DocumentTreeNodeFilterBase : IDocumentTreeNodeFilter
    {
        public virtual DocumentTreeNodeFilterResult GetResult(string name, IDsDocument? document) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(IDsDocument document) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(AssemblyDef asm) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(AssemblyRef asmRef) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(ModuleDef module) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(ModuleRef moduleRef) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(TypeDef type) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(MethodDef method) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(MethodDef method, ParamDef param) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(MethodDef method, dnlib.DotNet.Emit.Local local) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(FieldDef field) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(PropertyDef property) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(EventDef @event) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(ResourcesFolderNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(Documents.TreeView.Resources.ResourceNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(Documents.TreeView.Resources.ResourceElementNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(BaseTypeFolderNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(BaseTypeNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(DerivedTypesFolderNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(DerivedTypeNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResult(ReferencesFolderNode node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResultOther(DocumentTreeNodeData node) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResultAttributes(IHasCustomAttribute provider) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResultBody(MethodDef method) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResultParamDefs(MethodDef method) => new(FilterType.Default, true);
        public virtual DocumentTreeNodeFilterResult GetResultLocals(MethodDef method) => new(FilterType.Default, true);
    }

    public sealed class FlagsDocumentTreeNodeFilter : DocumentTreeNodeFilterBase
    {
        private readonly VisibleMembersFlags _flags;
        public FlagsDocumentTreeNodeFilter(VisibleMembersFlags flags) => _flags = flags;
        public static DocumentTreeNodeFilterResult FilterFile(VisibleMembersFlags flags, VisibleMembersFlags allowedFlags) =>
            new((flags & allowedFlags) != 0 ? FilterType.Visible : FilterType.Hide, (flags & allowedFlags) != 0);
        public override DocumentTreeNodeFilterResult GetResult(IDsDocument document) => new(FilterType.Default, true);
        public override DocumentTreeNodeFilterResult GetResult(AssemblyDef asm) => new(FilterType.Default, true);
        public override DocumentTreeNodeFilterResult GetResult(ModuleDef module) => new(FilterType.Default, true);
        public bool HasInstanceConstructors(TypeDef type) => false;
        public bool HasLocals(TypeDef type) => false;
        public bool HasMethodBodies(TypeDef type) => false;
        public bool HasParamDefs(TypeDef type) => false;
        public bool IsDelegate(TypeDef type) => type.IsDelegate;
    }

    public sealed class SameAssemblyDocumentTreeNodeFilter : DocumentTreeNodeFilterBase
    {
        private readonly AssemblyDef? _allowedAsm;
        private readonly ModuleDef? _allowedMod;
        public SameAssemblyDocumentTreeNodeFilter(ModuleDef module, IDocumentTreeNodeFilter filter)
        {
            _allowedMod = module;
            _allowedAsm = module?.Assembly;
        }
        public override DocumentTreeNodeFilterResult GetResult(AssemblyDef asm) => asm == _allowedAsm || asm == _allowedMod?.Assembly ? new(FilterType.Default, true) : new(FilterType.Hide, false);
        public override DocumentTreeNodeFilterResult GetResult(ModuleDef module) => module == _allowedMod ? new(FilterType.Default, true) : new(FilterType.Hide, false);
    }

    public sealed class SameModuleDocumentTreeNodeFilter : DocumentTreeNodeFilterBase
    {
        private readonly ModuleDef? _allowedModule;
        public SameModuleDocumentTreeNodeFilter(ModuleDef module, IDocumentTreeNodeFilter filter) => _allowedModule = module;
        public override DocumentTreeNodeFilterResult GetResult(AssemblyDef asm) => new(FilterType.Default, true);
        public override DocumentTreeNodeFilterResult GetResult(ModuleDef module) => module == _allowedModule ? new(FilterType.Default, true) : new(FilterType.Hide, false);
    }
}

namespace dnSpy.Contracts.ToolWindows.Search
{
    public sealed class SearchColumnDefinition
    {
        public string Id { get; }
        public string LocalizedName { get; }
        public string ShortOptionName { get; }
        public SearchColumnDefinition(string id, string localizedName, string shortOptionName)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            LocalizedName = localizedName ?? throw new ArgumentNullException(nameof(localizedName));
            ShortOptionName = shortOptionName ?? throw new ArgumentNullException(nameof(shortOptionName));
        }
    }

    public sealed class SearchMatcher
    {
        private readonly SearchColumnDefinition[] _definitions;
        private string _searchText = string.Empty;
        public SearchMatcher(SearchColumnDefinition[] definitions) => _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        public void SetSearchText(string searchText) => _searchText = searchText ?? string.Empty;
        public int GetColumnIndex(string shortName)
        {
            for (int i = 0; i < _definitions.Length; i++)
                if (string.Equals(_definitions[i].ShortOptionName, shortName, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }
        public string GetHelpText() => string.Empty;
        public List<Microsoft.VisualStudio.Text.Span> GetMatchSpans(string text, string columnId)
        {
            var list = new List<Microsoft.VisualStudio.Text.Span>();
            if (!string.IsNullOrEmpty(_searchText) && !string.IsNullOrEmpty(text))
            {
                int index = 0;
                while ((index = text.IndexOf(_searchText, index, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    list.Add(new Microsoft.VisualStudio.Text.Span(index, _searchText.Length));
                    index += _searchText.Length;
                    if (_searchText.Length == 0)
                        break;
                }
            }
            return list;
        }
        public bool IsMatchAll(string[] columns)
        {
            if (string.IsNullOrEmpty(_searchText))
                return true;
            foreach (var column in columns)
                if (column.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }
    }

    public class SearchTextClassifierContext : TextClassifierContext
    {
        public SearchMatcher SearchMatcher { get; }
        public SearchTextClassifierContext(SearchMatcher searchMatcher, string text, string? tag, bool colorize, IReadOnlyCollection<SpanData<object>>? colors = null)
            : base(text, tag, colorize, colors) => SearchMatcher = searchMatcher ?? throw new ArgumentNullException(nameof(searchMatcher));
    }

    public abstract class SearchTextClassifierProviderBase : ITextClassifierProvider
    {
        protected Microsoft.VisualStudio.Text.Classification.IClassificationType ListFindMatchHighlightClassificationType { get; }
        protected SearchTextClassifierProviderBase(IThemeClassificationTypeService themeClassificationTypeService) =>
            ListFindMatchHighlightClassificationType = themeClassificationTypeService?.GetClassificationType(TextColor.ListFindMatchHighlight) ?? throw new ArgumentNullException(nameof(themeClassificationTypeService));
        public virtual ITextClassifier? Create(Microsoft.VisualStudio.Utilities.IContentType? contentType) => null;
    }
}

namespace dnSpy.Contracts.Utilities
{
    internal static class Debug2
    {
        public static void Assert(bool condition) { if (!condition) System.Diagnostics.Debug.Assert(false); }
    }
}
