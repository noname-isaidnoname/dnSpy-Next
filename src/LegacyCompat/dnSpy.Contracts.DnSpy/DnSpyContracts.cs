// GPLv3-compatible classic dnSpy extension contracts (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com). Classic .x.dll extensions bind to these
// types; the host adapts their exports to the Avalonia rebuild.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Composition;
using dnSpy.Contracts.Decompiler;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Menus;
using dnSpy.Contracts.Settings;
using dnSpy.Contracts.Text;
using System.Windows;
using dnSpy.Contracts.TreeView;

namespace dnSpy.Contracts.Extension
{
    public enum ExtensionEvent { Loaded, AppLoaded, AppExit }

    public sealed class ExtensionInfo
    {
        public string? ShortDescription { get; set; }
        public string? Copyright { get; set; }
    }

    public interface IExtension
    {
        void OnEvent(ExtensionEvent @event, object? obj);
        ExtensionInfo ExtensionInfo { get; }
        IEnumerable<string> MergedResourceDictionaries { get; }
    }

    public interface IExtensionMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportExtensionAttribute : ExportAttribute, IExtensionMetadata
    {
        public ExportExtensionAttribute() : base(typeof(IExtension)) => Order = double.MaxValue;
        public double Order { get; set; }
    }

    public interface IAutoLoaded { }

    public enum AutoLoadedLoadType { BeforeExtensions, AfterExtensions, AfterExtensionsLoaded, AppLoaded }

    public interface IAutoLoadedMetadata
    {
        AutoLoadedLoadType LoadType { get; }
        double Order { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportAutoLoadedAttribute : ExportAttribute, IAutoLoadedMetadata
    {
        public ExportAutoLoadedAttribute() : base(typeof(IAutoLoaded)) => LoadType = AutoLoadedLoadType.AppLoaded;
        public double Order { get; set; }
        public AutoLoadedLoadType LoadType { get; set; }
    }
}

namespace dnSpy.Contracts.App
{
    public static class AppDirectories
    {
        public static string BinDirectory { get; set; } = AppContext.BaseDirectory;
        public static string DataDirectory { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string SettingsFilename { get; set; } = Path.Combine(AppContext.BaseDirectory, "dnSpy.xml");
        public static IEnumerable<string> GetDirectories(string subDir)
        {
            yield return Path.Combine(BinDirectory, subDir);
            if (!string.Equals(BinDirectory, DataDirectory, StringComparison.OrdinalIgnoreCase))
                yield return Path.Combine(DataDirectory, subDir);
        }
    }

    public interface IAppCommandLineArgs
    {
        string? SettingsFilename { get; }
        IEnumerable<string> Filenames { get; }
        bool SingleInstance { get; }
        bool Activate { get; }
        string Language { get; }
        string Culture { get; }
        string SelectMember { get; }
        bool NewTab { get; }
        string? SearchText { get; }
        string SearchFor { get; }
        string SearchIn { get; }
        string Theme { get; }
        bool LoadFiles { get; }
        bool? FullScreen { get; }
        string ShowToolWindow { get; }
        string HideToolWindow { get; }
        bool ShowStartupTime { get; }
        int DebugAttachPid { get; }
        uint DebugEvent { get; }
        ulong JitDebugInfo { get; }
        string DebugAttachProcess { get; }
        string ExtraExtensionDirectory { get; }
        bool HasArgument(string argName);
        string? GetArgumentValue(string argName);
        IEnumerable<(string argument, string value)> GetArguments();
    }

    public interface IAppCommandLineArgsHandler
    {
        double Order { get; }
        void OnNewArgs(IAppCommandLineArgs args);
    }

    [Flags]
    public enum MsgBoxButton
    {
        None = 0,
        OK = 1,
        Yes = 2,
        No = 4,
        Cancel = 8,
    }

    public interface IMessageBoxService
    {
        MsgBoxButton Show(string message, MsgBoxButton buttons = MsgBoxButton.OK, System.Windows.Window? ownerWindow = null);
        MsgBoxButton? ShowIgnorableMessage(Guid guid, string message, MsgBoxButton buttons = MsgBoxButton.OK, System.Windows.Window? ownerWindow = null);
        T? Ask<T>(string labelMessage, string? defaultText = null, string? title = null, Func<string, T>? converter = null, Func<string, string?>? verifier = null, System.Windows.Window? ownerWindow = null);
        void Show(Exception exception, string? msg = null, System.Windows.Window? ownerWindow = null);
    }

    public static class MsgBox
    {
        private static IMessageBoxService? _instance;
        public static IMessageBoxService Instance
        {
            get => _instance ?? throw new InvalidOperationException("MsgBox service is not initialized");
            set => _instance = value;
        }
        public static bool IsAvailable => _instance is not null;
        public static void SetInstance(IMessageBoxService service) => _instance = service ?? throw new ArgumentNullException(nameof(service));
        public static void Reset() => _instance = null;
    }
}

namespace dnSpy.Contracts.Settings
{
    public interface ISettingsSectionProvider
    {
        ISettingsSection[] Sections { get; }
        ISettingsSection CreateSection(string name);
        ISettingsSection GetOrCreateSection(string name);
        void RemoveSection(string name);
        void RemoveSection(ISettingsSection section);
        ISettingsSection[] SectionsWithName(string name);
        ISettingsSection? TryGetSection(string name);
    }

    public interface ISettingsSection : ISettingsSectionProvider
    {
        string Name { get; }
        (string key, string value)[] Attributes { get; }
        void Attribute<T>(string name, T value);
        T? Attribute<T>(string name);
        void RemoveAttribute(string name);
        void CopyFrom(ISettingsSection section);
    }

    public interface ISettingsService
    {
        ISettingsSection[] Sections { get; }
        ISettingsSection GetOrCreateSection(Guid guid);
        void RemoveSection(Guid guid);
        void RemoveSection(ISettingsSection section);
        ISettingsSection RecreateSection(Guid guid);
    }

    public interface ISettingsService2 : ISettingsService
    {
        void Save();
        void Save(string filename);
    }

    public interface ISettingsServiceFactory
    {
        ISettingsService2 Create();
    }
}

namespace dnSpy.Contracts.Settings.Dialog
{
    public static class AppSettingsConstants
    {
        public const double ORDER_ENVIRONMENT = 0;
        public const double ORDER_DECOMPILER = 2000;
        public const double ORDER_DEBUGGER = 3000;
        public const double ORDER_ASMEDITOR = 4000;
        public const double ORDER_MISC = 10000;
    }

    public abstract class AppSettingsPage : INotifyPropertyChanged
    {
        public virtual Guid ParentGuid => Guid.Empty;
        public abstract Guid Guid { get; }
        public abstract double Order { get; }
        public abstract string Title { get; }
        public virtual ImageReference Icon => ImageReference.None;
        public abstract object? UIObject { get; }
        public abstract void OnApply();
        public virtual void OnClosed() { }
        public virtual object? GetStringsObject() => UIObject;
        public virtual string[]? GetSearchStrings() => null;
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string propName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }

    public interface IAppSettingsPage2
    {
        void OnApply(IAppRefreshSettings appRefreshSettings);
    }

    public interface IAppRefreshSettings
    {
        void Add(AppRefreshSettingsKind kind);
    }

    public enum AppRefreshSettingsKind { DecompiledData }

    public interface IAppSettingsPageProvider
    {
        IEnumerable<AppSettingsPage> Create();
    }
}

namespace dnSpy.Contracts.Images
{
    public readonly struct ImageReference : IEquatable<ImageReference>
    {
        public string Name { get; }
        public ImageReference(string name) => Name = name ?? "";
        public static readonly ImageReference None = new("");
        public bool IsNone => string.IsNullOrEmpty(Name);
        public bool Equals(ImageReference other) => string.Equals(Name, other.Name, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is ImageReference other && Equals(other);
        public override int GetHashCode() => Name?.GetHashCode() ?? 0;
        public override string ToString() => Name;
    }

    public interface IDotNetImageService { }

    public static class DsImages
    {
        public static ImageReference Assembly => new("Assembly");
        public static ImageReference AssemblyExe => new("AssemblyExe");
        public static ImageReference EntryPoint => new("EntryPoint");
        public static ImageReference ClassPublic => new("ClassPublic");
        public static ImageReference ClassPrivate => new("ClassPrivate");
        public static ImageReference Method => new("Method");
        public static ImageReference Field => new("Field");
        public static ImageReference Property => new("Property");
        public static ImageReference Event => new("Event");
        public static ImageReference Namespace => new("Namespace");
        public static ImageReference Settings => new("Settings");
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public sealed class DsImagesAttribute : Attribute
    {
        public DsImagesAttribute(string name) => Name = name;
        public string Name { get; }
        public static ImageReference Assembly => DsImages.Assembly;
        public static ImageReference EntryPoint => DsImages.EntryPoint;
    }
}

namespace dnSpy.Contracts.Menus
{
    using dnSpy.Contracts.Images;
    public sealed class GuidObject
    {
        public Guid Guid { get; }
        public object? Object { get; }
        public GuidObject(Guid guid, object? obj)
        {
            Guid = guid;
            Object = obj;
        }
        public GuidObject(string guid, object? obj) : this(Guid.TryParse(guid, out var g) ? g : Guid.Empty, obj) { }
    }

    public interface IMenu { }

    public interface IMenuItemContext
    {
        Guid MenuGuid { get; }
        bool OpenedFromKeyboard { get; }
        GuidObject CreatorObject { get; }
        IEnumerable<GuidObject> GuidObjects { get; }
        T? GetOrCreateState<T>(object key, Func<T> createState) where T : class;
        T? Find<T>();
    }

    public interface IMenuItem
    {
        bool IsVisible(IMenuItemContext context);
        bool IsEnabled(IMenuItemContext context);
        void Execute(IMenuItemContext context);
        string? GetHeader(IMenuItemContext context);
        string? GetInputGestureText(IMenuItemContext context);
        ImageReference? GetIcon(IMenuItemContext context);
        bool IsChecked(IMenuItemContext context);
    }

    public interface IMenuItemMetadata
    {
        string? OwnerGuid { get; }
        string? Guid { get; }
        string? Group { get; }
        double Order { get; }
        string? Header { get; }
        string? InputGestureText { get; }
        string? Icon { get; }
    }

    public interface IMenuMetadata
    {
        string? OwnerGuid { get; }
        string? Guid { get; }
        double Order { get; }
        string? Header { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportMenuItemAttribute : ExportAttribute, IMenuItemMetadata
    {
        public ExportMenuItemAttribute() : base(typeof(IMenuItem)) { }
        public string? OwnerGuid { get; set; }
        public string? Guid { get; set; }
        public string? Group { get; set; }
        public double Order { get; set; }
        public string? Header { get; set; }
        public string? InputGestureText { get; set; }
        public string? Icon { get; set; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportMenuAttribute : ExportAttribute, IMenuMetadata
    {
        public ExportMenuAttribute() : base(typeof(IMenu)) { }
        public string? OwnerGuid { get; set; }
        public string? Guid { get; set; }
        public double Order { get; set; }
        public string? Header { get; set; }
    }

    public abstract class MenuItemBase : IMenuItem
    {
        public abstract void Execute(IMenuItemContext context);
        public virtual bool IsEnabled(IMenuItemContext context) => true;
        public virtual bool IsVisible(IMenuItemContext context) => true;
        public virtual string? GetHeader(IMenuItemContext context) => null;
        public virtual ImageReference? GetIcon(IMenuItemContext context) => null;
        public virtual string? GetInputGestureText(IMenuItemContext context) => null;
        public virtual bool IsChecked(IMenuItemContext context) => false;
    }

    public abstract class MenuItemBase<TContext> : IMenuItem where TContext : class
    {
        protected abstract TContext? CreateContext(IMenuItemContext context);
        protected abstract object CachedContextKey { get; }
        protected TContext? GetCachedContext(IMenuItemContext context)
        {
            var key = CachedContextKey;
            if (key is null)
                return CreateContext(context);
            return context.GetOrCreateState(key, () => CreateContext(context)!);
        }
        void IMenuItem.Execute(IMenuItemContext context)
        {
            var ctx = GetCachedContext(context);
            if (ctx is not null)
                Execute(ctx);
        }
        bool IMenuItem.IsEnabled(IMenuItemContext context)
        {
            var ctx = GetCachedContext(context);
            return ctx is not null && IsEnabled(ctx);
        }
        bool IMenuItem.IsVisible(IMenuItemContext context)
        {
            var ctx = GetCachedContext(context);
            return ctx is not null && IsVisible(ctx);
        }
        string? IMenuItem.GetHeader(IMenuItemContext context)
        {
            var ctx = GetCachedContext(context);
            return ctx is not null ? GetHeader(ctx) : null;
        }
        ImageReference? IMenuItem.GetIcon(IMenuItemContext context)
        {
            var ctx = GetCachedContext(context);
            return ctx is not null ? GetIcon(ctx) : null;
        }
        string? IMenuItem.GetInputGestureText(IMenuItemContext context)
        {
            var ctx = GetCachedContext(context);
            return ctx is not null ? GetInputGestureText(ctx) : null;
        }
        bool IMenuItem.IsChecked(IMenuItemContext context)
        {
            var ctx = GetCachedContext(context);
            return ctx is not null && IsChecked(ctx);
        }
        public abstract void Execute(TContext context);
        public virtual bool IsEnabled(TContext context) => true;
        public virtual bool IsVisible(TContext context) => true;
        public virtual string? GetHeader(TContext context) => null;
        public virtual ImageReference? GetIcon(TContext context) => null;
        public virtual string? GetInputGestureText(TContext context) => null;
        public virtual bool IsChecked(TContext context) => false;
    }

    public static class MenuConstants
    {
        public const string CTX_MENU_GUID = "CB53CCAF-9EE3-411E-A03A-561E7D8470EC";
        public const string APP_MENU_GUID = "3D87660F-DA21-48B9-9022-C76F0E588E1F";
        public const string APP_MENU_FILE_GUID = "DC3B8109-21BB-40E8-9999-FC6526C3DD15";
        public const string APP_MENU_EDIT_GUID = "BC6AE088-F941-4F4B-B976-42A09866C94A";
        public const string APP_MENU_VIEW_GUID = "235BDFD8-A065-4E89-B041-C40A90526AF9";
        public const string APP_MENU_DEBUG_GUID = "62B311D0-D77E-4718-86C3-14BA031C47DF";
        public const string APP_MENU_WINDOW_GUID = "5904BD1D-1EF3-424F-B531-FE6BCF2FC9D4";
        public const string APP_MENU_HELP_GUID = "52504C1B-7C35-464A-A35D-6D9F59E035D9";
        public const string GUIDOBJ_UNKNOWN_GUID = "9BD7C228-91A0-4140-8E8B-AB0450B418CA";
        public const string GUIDOBJ_DOCUMENTS_TREEVIEW_GUID = "F64505EB-6D8B-4332-B697-73B2D1EE6C37";
        public const string GUIDOBJ_DOCUMENTVIEWERCONTROL_GUID = "FF1980C8-049C-4B9C-8298-5B5C30558A97";
        public const string GUIDOBJ_DOCUMENTVIEWER_GUID = "F7088928-7BF0-4044-B631-201F6565077A";
        public const string GUIDOBJ_TREEVIEW_NODES_ARRAY_GUID = "B116BABD-BD8B-4870-968A-D1871CC21638";
        public const string GUIDOBJ_CODE_REFERENCE_GUID = "751F4075-D420-4196-BCF0-A0149A8948A4";
        public const string GUIDOBJ_TEXTEDITORPOSITION_GUID = "F093458D-C95B-4745-8388-047DE348B500";
        public const string GUIDOBJ_LOG_TEXTEDITORCONTROL_GUID = "0D39B0A6-5A4D-4C2B-BB2D-9B3A0F456E2D";
        public const string GROUP_APP_MENU_FILE_EXIT = "90000,5A0C9D8A-1E2D-4C1F-8D32-2A1B4E7B7A11";
        public const string GROUP_APP_MENU_VIEW_WINDOWS = "1000,1C1D7B37-2D47-4D37-9C58-E8E2F6A11A22";
    }
}

namespace dnSpy.Contracts.ToolWindows
{
    public enum ToolWindowContentVisibilityEvent { Added, Removed, Visible, Hidden }

    public abstract class ToolWindowContent : dnSpy.Contracts.Controls.IUIObjectProvider
    {
        public abstract Guid Guid { get; }
        public abstract string Title { get; }
        public abstract object? UIObject { get; }
        public virtual System.Windows.IInputElement? FocusedElement => null;
        public virtual System.Windows.FrameworkElement? ZoomElement => null;
        public virtual object? ToolTip => null;
        public virtual void OnVisibilityChanged(ToolWindowContentVisibilityEvent visEvent) { }
    }
}

namespace dnSpy.Contracts.ToolWindows.App
{
    using dnSpy.Contracts.Images;
    public enum AppToolWindowLocation { Left, Right, Top, Bottom, DefaultHorizontal, DefaultVertical }

    public static class AppToolWindowConstants
    {
        public static readonly double DEFAULT_CONTENT_ORDER_LEFT_FILES = 1000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_ANALYZER = 10000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_OUTPUT = 30000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_SCRIPTING_CSHARP = 21000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_BOOKMARKS = 23000;
    }

    public struct ToolWindowContentInfo
    {
        public Guid Guid { get; set; }
        public AppToolWindowLocation Location { get; set; }
        public double Order { get; set; }
        public bool IsDefault { get; set; }
        public ToolWindowContentInfo(Guid guid, AppToolWindowLocation location = AppToolWindowLocation.DefaultHorizontal, double order = double.MaxValue, bool isDefault = false)
        {
            Guid = guid;
            Location = location;
            Order = order;
            IsDefault = isDefault;
        }
    }

    public interface IToolWindowContentProvider
    {
        IEnumerable<ToolWindowContentInfo> ContentInfos { get; }
        dnSpy.Contracts.ToolWindows.ToolWindowContent? GetOrCreate(Guid guid);
    }

    public interface IDsToolWindowService
    {
        dnSpy.Contracts.ToolWindows.ToolWindowContent? Show(Guid guid, AppToolWindowLocation? location = null);
        void Show(dnSpy.Contracts.ToolWindows.ToolWindowContent content, AppToolWindowLocation? location = null);
        void Close(dnSpy.Contracts.ToolWindows.ToolWindowContent content);
        void Close(Guid guid);
        bool IsShown(dnSpy.Contracts.ToolWindows.ToolWindowContent content);
        bool IsShown(Guid guid);
        bool Owns(IToolWindowGroup toolWindowGroup);
        bool CanMove(dnSpy.Contracts.ToolWindows.ToolWindowContent? content, AppToolWindowLocation location);
        void Move(dnSpy.Contracts.ToolWindows.ToolWindowContent? content, AppToolWindowLocation location);
        bool CanMove(IToolWindowGroup group, AppToolWindowLocation location);
        void Move(IToolWindowGroup group, AppToolWindowLocation location);
    }
}

namespace dnSpy.Contracts.TreeView
{
    public interface ITreeNodeGroup : IComparer<TreeNodeData>
    {
        double Order { get; }
    }

    public interface ITreeNode
    {
        ITreeView TreeView { get; }
        TreeNodeData Data { get; }
        ITreeNode? Parent { get; }
        IList<ITreeNode> Children { get; }
        IEnumerable<TreeNodeData> DataChildren { get; }
        bool LazyLoading { get; set; }
        bool IsExpanded { get; set; }
        bool IsHidden { get; set; }
        bool IsVisible { get; }
        void EnsureChildrenLoaded();
        void AddChild(ITreeNode node);
        IEnumerable<ITreeNode> Descendants();
        IEnumerable<ITreeNode> DescendantsAndSelf();
        void RefreshUI();
        void Update();
        void AddChild(TreeNodeData data);
    }

    public abstract class TreeNodeData
    {
        private ITreeNode? _treeNode;
        public abstract Guid Guid { get; }
        public virtual object? Text => ToString();
        public virtual object? ToolTip => null;
        public virtual ImageReference Icon => ImageReference.None;
        public virtual ITreeNodeGroup? TreeNodeGroup => null;
        public virtual ImageReference? ExpandedIcon => null;
        public virtual bool SingleClickExpandsChildren => false;
        public ITreeNode TreeNode
        {
            get => _treeNode!;
            set => _treeNode = value ?? throw new ArgumentNullException(nameof(value));
        }
        protected TreeNodeData() { }
        public virtual bool ShowExpander(bool defaultValue) => defaultValue;
        public virtual IEnumerable<TreeNodeData> CreateChildren() { yield break; }
        public virtual void Initialize() { }
        public virtual void OnRefreshUI() { }
        public virtual bool Activate() => false;
        public virtual void OnEnsureChildrenLoaded() { }
        public virtual void OnChildrenChanged(TreeNodeData[] added, TreeNodeData[] removed) { }
        public virtual void OnIsVisibleChanged() { }
        public virtual void OnIsExpandedChanged(bool isExpanded) { }
    }

    public sealed class TreeNodeDataProviderContext
    {
        public ITreeNode Owner { get; }
        public TreeNodeDataProviderContext(ITreeNode owner) => Owner = owner;
    }

    public interface ITreeNodeDataProvider
    {
        IEnumerable<TreeNodeData> Create(TreeNodeDataProviderContext context);
    }

    public interface ITreeNodeDataProviderMetadata
    {
        double Order { get; }
        string? Guid { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportTreeNodeDataProviderAttribute : ExportAttribute, ITreeNodeDataProviderMetadata
    {
        public ExportTreeNodeDataProviderAttribute() : base(typeof(ITreeNodeDataProvider)) { Order = double.MaxValue; }
        public double Order { get; set; }
        public string? Guid { get; set; }
    }

    public interface ITreeViewService
    {
        ITreeView Create(Guid guid, TreeViewOptions options);
    }

    public sealed class TreeViewOptions
    {
        public bool CanDragAndDrop { get; set; } = true;
        public bool AllowDrop { get; set; }
        public bool IsVirtualizing { get; set; } = true;
        public System.Windows.Controls.VirtualizationMode VirtualizationMode { get; set; } = System.Windows.Controls.VirtualizationMode.Recycling;
        public System.Windows.Controls.SelectionMode SelectionMode { get; set; } = System.Windows.Controls.SelectionMode.Extended;
        public bool IsGridView { get; set; }
        public ITreeViewListener? TreeViewListener { get; set; }
        public TreeNodeData? RootNode { get; set; }
        public object? ForegroundBrushResourceKey { get; set; }
    }

    public interface ITreeViewListener
    {
        void OnEvent(ITreeView treeView, TreeViewListenerEventArgs e);
    }

    public sealed class TreeViewListenerEventArgs
    {
        public TreeViewListenerEvent Event { get; }
        public object Argument { get; }
        public TreeViewListenerEventArgs(TreeViewListenerEvent @event, object argument) { Event = @event; Argument = argument; }
    }

    public enum TreeViewListenerEvent { NodeCreated, NodeRemoved, NodesRemoved, SelectionChanged }
    public interface ITreeView : IDisposable
    {
        Guid Guid { get; }
        ITreeNode Root { get; }
        ITreeNode Create(TreeNodeData data);
        System.Windows.Controls.Control UIObject { get; }
        void SelectItems(IEnumerable<TreeNodeData> items);
        void SelectAll();
        event EventHandler<TreeViewSelectionChangedEventArgs>? SelectionChanged;
        event EventHandler<TreeViewNodeRemovedEventArgs>? NodeRemoved;
        TreeNodeData? SelectedItem { get; }
        TreeNodeData[] SelectedItems { get; }
        TreeNodeData[] TopLevelSelection { get; }
        void Focus();
        void ScrollIntoView();
        void RefreshAllNodes();
        TreeNodeData? FromImplNode(object? selectedItem);
        object? ToImplNode(TreeNodeData node);
        void CollapseUnusedNodes();
    }
}

namespace dnSpy.Contracts.Documents.TreeView
{
    public enum DocumentNodeWriteOptions { None = 0, Title = 1, ToolTip = 2 }

    public readonly struct NodePathName : IEquatable<NodePathName>
    {
        public Guid Guid { get; }
        public string Name { get; }
        public NodePathName(Guid guid, string? name = null) { Guid = guid; Name = name ?? string.Empty; }
        public bool Equals(NodePathName other) => Guid.Equals(other.Guid) && string.Equals(Name, other.Name, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is NodePathName other && Equals(other);
        public override int GetHashCode() => Guid.GetHashCode() ^ (Name?.GetHashCode(StringComparison.Ordinal) ?? 0);
        public override string ToString() => string.IsNullOrEmpty(Name) ? Guid.ToString() : Guid + " - " + Name;
    }

    public interface IDocumentTreeNodeDataContext
    {
        bool SingleClickExpandsChildren { get; }
        bool SyntaxHighlight { get; }
        bool ShowToken { get; }
        IDecompiler Decompiler { get; }
    }

    public abstract class DocumentTreeNodeData : TreeNodeData
    {
        public IDocumentTreeNodeDataContext Context { get; set; } = null!;
        public abstract NodePathName NodePathName { get; }
        protected virtual ImageReference GetIcon(IDotNetImageService dnImgMgr) => ImageReference.None;
        protected virtual ImageReference? GetExpandedIcon(IDotNetImageService dnImgMgr) => null;
        public override object? Text => ToString();
        public override object? ToolTip => ToString();
        public override ImageReference Icon => ImageReference.None;
        public override ImageReference? ExpandedIcon => null;
        public void Write(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) => WriteCore(output, decompiler, options);
        protected virtual void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) { }
        public string ToString(IDecompiler decompiler, DocumentNodeWriteOptions options = DocumentNodeWriteOptions.None)
        {
            var output = new dnSpy.Contracts.Text.StringBuilderTextColorOutput();
            WriteCore(output, decompiler, options);
            return output.ToString();
        }
        public override string ToString() => ToString(null!, DocumentNodeWriteOptions.None);
        public override void OnRefreshUI() { }
        public override bool Activate() => false;
    }

    public static class DocumentTreeViewConstants
    {
        public const string ROOT_NODE_GUID = "E0D1E8A9-4470-4CB8-8DD7-11708EA6ED44";
        public const string ASSEMBLY_NODE_GUID = "AB10C139-2735-4595-9E47-2EE0EE247C6D";
        public const string MODULE_NODE_GUID = "597B3358-A6F5-47EA-B0D2-57EDD1208333";
        public const string PEDOCUMENT_NODE_GUID = "CBE3DD51-3C13-4E2D-92BB-6AAB6A64028A";
        public const string PE_NODE_GUID = "44DCC53A-BC6D-41C4-B902-DE443A3FEA11";
        public const string NAMESPACE_NODE_GUID = "21FE74FA-4413-4F4F-964C-63DC966D66CC";
        public const string TYPE_NODE_GUID = "EB18E75B-3627-405F-B7A0-B2F38FCDC071";
        public const string METHOD_NODE_GUID = "8CBBC53F-74AB-46C9-B6CB-796225D5E58A";
        public const string FIELD_NODE_GUID = "B4CB8C07-A684-4AF5-8FA2-561DC3E63110";
        public const string PROPERTY_NODE_GUID = "38247C2D-AD67-4664-8118-01D21644031E";
        public const string EVENT_NODE_GUID = "CA3F5F2B-560C-43BD-A3E5-CF504E2184A0";
        public const string UNKNOWN_DOCUMENT_NODE_GUID = "3117F133-58FC-4BE3-ABA6-331D6C962701";
        public const string MESSAGE_NODE_GUID = "C6F57A88-A030-4E8F-BCBC-3F17A3EADE57";
        public const string RESOURCES_FOLDER_NODE_GUID = "1DD75445-9DED-482F-B6EB-4FD13E4A2197";
        public const string REFERENCES_FOLDER_NODE_GUID = "D2C27572-6874-4287-BE59-2D2A28C4D80B";
        public const string TYPE_REFERENCES_FOLDER_NODE_GUID = "83ACAAE4-9259-4604-BC85-B39A35B07FD4";
    }

    public class AssemblyDocumentNode : DsDocumentNode
    {
        public AssemblyDocumentNode(IDsDocument? document = null) : base(document) { }
        public override Guid Guid => new(DocumentTreeViewConstants.ASSEMBLY_NODE_GUID);
    }

    public class ModuleDocumentNode : DsDocumentNode
    {
        public ModuleDocumentNode(IDsDocument? document = null) : base(document) { }
        public override Guid Guid => new(DocumentTreeViewConstants.MODULE_NODE_GUID);
    }

    public interface IMDTokenNode
    {
        dnlib.DotNet.IMDTokenProvider? Reference { get; }
    }

    public class NamespaceNode : DocumentTreeNodeData
    {
        public string Name { get; set; }
        public NamespaceNode(string name) => Name = name;
        public override Guid Guid => new(DocumentTreeViewConstants.NAMESPACE_NODE_GUID);
        public override NodePathName NodePathName => new(Guid, Name);
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.Namespace, string.IsNullOrEmpty(Name) ? "{ }" : Name);
    }

    public class TypeNode : DocumentTreeNodeData, IMDTokenNode
    {
        public dnlib.DotNet.TypeDef TypeDef { get; }
        public TypeNode(dnlib.DotNet.TypeDef type) => TypeDef = type ?? throw new ArgumentNullException(nameof(type));
        public override Guid Guid => new(DocumentTreeViewConstants.TYPE_NODE_GUID);
        public override NodePathName NodePathName => new(Guid, (TypeDef.Namespace?.String ?? "") + "." + TypeDef.Name?.String);
        public dnlib.DotNet.IMDTokenProvider? Reference => TypeDef;
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.Type, TypeDef.FullName);
    }

    public class MethodNode : DocumentTreeNodeData, IMDTokenNode
    {
        public dnlib.DotNet.MethodDef MethodDef { get; }
        public MethodNode(dnlib.DotNet.MethodDef method) => MethodDef = method ?? throw new ArgumentNullException(nameof(method));
        public override Guid Guid => new(DocumentTreeViewConstants.METHOD_NODE_GUID);
        public override NodePathName NodePathName => new(Guid, MethodDef.FullName);
        public dnlib.DotNet.IMDTokenProvider? Reference => MethodDef;
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.InstanceMethod, MethodDef.FullName);
    }

    public class FieldNode : DocumentTreeNodeData, IMDTokenNode
    {
        public dnlib.DotNet.FieldDef FieldDef { get; }
        public FieldNode(dnlib.DotNet.FieldDef field) => FieldDef = field ?? throw new ArgumentNullException(nameof(field));
        public override Guid Guid => new(DocumentTreeViewConstants.FIELD_NODE_GUID);
        public override NodePathName NodePathName => new(Guid, FieldDef.FullName);
        public dnlib.DotNet.IMDTokenProvider? Reference => FieldDef;
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.InstanceField, FieldDef.FullName);
    }

    public class PropertyNode : DocumentTreeNodeData, IMDTokenNode
    {
        public dnlib.DotNet.PropertyDef PropertyDef { get; }
        public PropertyNode(dnlib.DotNet.PropertyDef property) => PropertyDef = property ?? throw new ArgumentNullException(nameof(property));
        public override Guid Guid => new(DocumentTreeViewConstants.PROPERTY_NODE_GUID);
        public override NodePathName NodePathName => new(Guid, PropertyDef.FullName);
        public dnlib.DotNet.IMDTokenProvider? Reference => PropertyDef;
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.InstanceProperty, PropertyDef.FullName);
    }

    public class EventNode : DocumentTreeNodeData, IMDTokenNode
    {
        public dnlib.DotNet.EventDef EventDef { get; }
        public EventNode(dnlib.DotNet.EventDef @event) => EventDef = @event ?? throw new ArgumentNullException(nameof(@event));
        public override Guid Guid => new(DocumentTreeViewConstants.EVENT_NODE_GUID);
        public override NodePathName NodePathName => new(Guid, EventDef.FullName);
        public dnlib.DotNet.IMDTokenProvider? Reference => EventDef;
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.InstanceEvent, EventDef.FullName);
    }
}

namespace dnSpy.Contracts.Documents.Tabs
{
    using dnSpy.Contracts.Documents.TreeView;

    public abstract class DocumentTabContent
    {
        public virtual IEnumerable<DocumentTreeNodeData> Nodes => Array.Empty<DocumentTreeNodeData>();
        public virtual void OnShow(IShowContext ctx) { }
        public virtual void OnHide() { }
        public virtual void OnSelected() { }
        public virtual void OnUnselected() { }
        public abstract string Title { get; }
        public virtual object? ToolTip => null;
        public virtual bool CanClone => true;
        public abstract DocumentTabContent Clone();
        public abstract DocumentTabUIContext CreateUIContext(IDocumentTabUIContextLocator locator);
        public IDocumentTab? DocumentTab { get; set; }
    }

    public abstract class DocumentTabUIContext
    {
        public abstract object? UIObject { get; }
        public virtual object? CreateUIState() => null;
        public virtual void RestoreUIState(object? obj) { }
        public virtual object? DeserializeUIState(ISettingsSection section) => null;
        public virtual void SerializeUIState(ISettingsSection section, object? obj) { }
        public virtual void OnShow() { }
        public virtual void OnHide() { }
        public IDocumentTab? DocumentTab { get; set; }
    }

    public interface IDocumentTabUIContextLocator
    {
        T Get<T>() where T : class;
        T Get<T>(object key, Func<T> creator) where T : class;
        T Get<T>(object key, bool useStrongReference, Func<T> creator) where T : class;
    }

    public interface IShowContext
    {
        DocumentTabUIContext UIContext { get; }
        bool IsRefresh { get; }
        Action<ShowTabContentEventArgs>? OnShown { get; set; }
        object? Tag { get; set; }
    }

    public sealed class ShowTabContentEventArgs
    {
        public bool Success { get; set; }
    }

    public sealed class DocumentTabReferenceResult
    {
        public DocumentTabContent DocumentTabContent { get; }
        public object? UIState { get; }
        public Action<ShowTabContentEventArgs>? OnShownHandler { get; }
        public DocumentTabReferenceResult(DocumentTabContent documentTabContent, object? uiState = null, Action<ShowTabContentEventArgs>? onShownHandler = null)
        {
            DocumentTabContent = documentTabContent ?? throw new ArgumentNullException(nameof(documentTabContent));
            UIState = uiState;
            OnShownHandler = onShownHandler;
        }
    }

    public interface IDocumentTabContentFactoryContext
    {
        DocumentTreeNodeData[] Nodes { get; }
    }

    public interface IDocumentTabContentFactory
    {
        DocumentTabContent? Create(IDocumentTabContentFactoryContext context);
        Guid? Serialize(DocumentTabContent content, ISettingsSection section);
        DocumentTabContent? Deserialize(Guid guid, ISettingsSection section, IDocumentTabContentFactoryContext context);
    }

    public interface IDocumentTabContentFactoryMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDocumentTabContentFactoryAttribute : ExportAttribute, IDocumentTabContentFactoryMetadata
    {
        public ExportDocumentTabContentFactoryAttribute() : base(typeof(IDocumentTabContentFactory)) { }
        public double Order { get; set; }
    }

    public interface IDecompilerTabContent
    {
        IDecompiler Decompiler { get; set; }
    }
}

namespace dnSpy.Contracts.ToolBars
{
    public interface IToolBarItemContext
    {
        Guid ToolBarGuid { get; }
        GuidObject? CreatorObject { get; }
    }

    public interface IToolBarItem
    {
        bool IsVisible(IToolBarItemContext context);
    }

    public interface IToolBarButton : IToolBarItem
    {
        bool IsEnabled(IToolBarItemContext context);
        void Execute(IToolBarItemContext context);
        string? GetHeader(IToolBarItemContext context);
        ImageReference? GetIcon(IToolBarItemContext context);
        string? GetToolTip(IToolBarItemContext context);
    }

    public interface IToolBarObject : IToolBarItem
    {
        object GetUIObject(IToolBarItemContext context, IInputElement? commandTarget);
    }

    public interface IToolBarItemMetadata
    {
        string? OwnerGuid { get; }
        string? Group { get; }
        double Order { get; }
    }

    public abstract class ExportToolBarItemAttribute : ExportAttribute, IToolBarItemMetadata
    {
        protected ExportToolBarItemAttribute(Type contractType) : base(contractType) { }
        public string? OwnerGuid { get; set; }
        public string? Group { get; set; }
        public double Order { get; set; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportToolBarButtonAttribute : ExportToolBarItemAttribute
    {
        public ExportToolBarButtonAttribute() : base(typeof(IToolBarButton)) { }
        public string? Icon { get; set; }
        public string? ToolTip { get; set; }
        public string? Header { get; set; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportToolBarObjectAttribute : ExportToolBarItemAttribute
    {
        public ExportToolBarObjectAttribute() : base(typeof(IToolBarObject)) { }
    }

    public abstract class ToolBarButtonBase : IToolBarButton
    {
        public abstract void Execute(IToolBarItemContext context);
        public virtual bool IsEnabled(IToolBarItemContext context) => true;
        public virtual bool IsVisible(IToolBarItemContext context) => true;
        public virtual string? GetHeader(IToolBarItemContext context) => null;
        public virtual ImageReference? GetIcon(IToolBarItemContext context) => null;
        public virtual string? GetToolTip(IToolBarItemContext context) => null;
    }

    public abstract class ToolBarObjectBase : IToolBarObject
    {
        public abstract object GetUIObject(IToolBarItemContext context, IInputElement? commandTarget);
        public bool IsVisible(IToolBarItemContext context) => true;
    }

    public static class ToolBarConstants
    {
        public const string APP_TB_GUID = "DCDABF16-B5AF-484F-92FD-E852918BF367";
    }
}

namespace dnSpy.Contracts.Output
{
    public interface IOutputTextPane
    {
        Guid Guid { get; }
        string Name { get; }
        void Write(TextColor color, string? text);
        void WriteLine(TextColor color, string? text);
        void WriteLine();
    }

    public interface IOutputService
    {
        IOutputTextPane Create(Guid guid, string name);
        IOutputTextPane? TryGet(Guid guid);
    }
}

namespace dnSpy.Contracts.Themes
{
    public interface IThemeColor
    {
        string Name { get; }
        object? Foreground { get; }
        object? Background { get; }
    }

    public interface ITheme
    {
        Guid Guid { get; }
        string Name { get; }
        string MenuName { get; }
        bool IsHighContrast { get; }
        bool IsDark { get; }
        bool IsLight { get; }
        double Order { get; }
    }

    public interface IThemeService { ITheme Theme { get; } }
}

namespace dnSpy.Contracts.Scripting
{
    public interface IServiceLocator
    {
        T Resolve<T>() where T : class;
        T? TryResolve<T>() where T : class;
    }
}
