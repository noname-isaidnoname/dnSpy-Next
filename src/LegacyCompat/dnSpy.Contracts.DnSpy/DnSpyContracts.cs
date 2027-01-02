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
        void Open(string filename) { }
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
        public static readonly Guid REFRESH_LANGUAGE_SHOWMEMBER = new Guid("64819A35-1DA1-4485-BFF0-C9C702147550");
        public static readonly Guid DISABLE_MEMORY_MAPPED_IO = new Guid("D34E66D2-524C-4B6C-87CE-ED8ECCC32C59");

        public const double ORDER_ENVIRONMENT = 0;
        public const double ORDER_DECOMPILER = 1000;
        public const double ORDER_COMPILER = 1500;
        public const double ORDER_DEBUGGER = 2000;
        public const double ORDER_DISASSEMBLER = 2500;
        public const double ORDER_DOCUMENT_VIEWER = 3000;
        public const double ORDER_CODE_EDITOR = 4000;
        public const double ORDER_REPL = 5000;
        public const double ORDER_OUTPUT = 6000;
        public const double ORDER_ASSEMBLY_EXPLORER = 7000;
        public const double ORDER_BAML = 8000;
        public const double ORDER_HEXEDITOR = 9000;
        public const double ORDER_BACKGROUNDIMAGE = 10000;
        public const double ORDER_BOOKMARKS = 11000;
        public const double ORDER_ENVIRONMENT_GENERAL = 0;
        public const double ORDER_ENVIRONMENT_FONT = 1000;
        public const double ORDER_DECOMPILER_SETTINGS_ILSPY_CSHARP = 10000;
        public const double ORDER_DECOMPILER_SETTINGS_ILSPY_IL = 11000;
        public const double ORDER_COMPILER_SETTINGS_CSHARP = 10000;
        public const double ORDER_COMPILER_SETTINGS_VISUALBASIC = 11000;
        public const double ORDER_CODE_EDITOR_LANGUAGES = 10000;
        public const double ORDER_CODE_EDITOR_LANGUAGES_GENERAL = 1000;
        public const double ORDER_CODE_EDITOR_LANGUAGES_SCROLLBARS = 2000;
        public const double ORDER_CODE_EDITOR_LANGUAGES_TABS = 3000;
        public const double ORDER_CODE_EDITOR_LANGUAGES_ADVANCED = 4000;
        public const double ORDER_DOCUMENT_VIEWER_DEFAULT_GENERAL = 1000;
        public const double ORDER_DOCUMENT_VIEWER_DEFAULT_SCROLLBARS = 2000;
        public const double ORDER_DOCUMENT_VIEWER_DEFAULT_TABS = 3000;
        public const double ORDER_DOCUMENT_VIEWER_DEFAULT_ADVANCED = 4000;
        public const double ORDER_OUTPUT_DEFAULT_GENERAL = 1000;
        public const double ORDER_OUTPUT_DEFAULT_SCROLLBARS = 2000;
        public const double ORDER_OUTPUT_DEFAULT_TABS = 3000;
        public const double ORDER_OUTPUT_DEFAULT_ADVANCED = 4000;
        public const double ORDER_REPL_LANGUAGES = 10000;
        public const double ORDER_REPL_LANGUAGES_GENERAL = 1000;
        public const double ORDER_REPL_LANGUAGES_SCROLLBARS = 2000;
        public const double ORDER_REPL_LANGUAGES_TABS = 3000;
        public const double ORDER_REPL_LANGUAGES_ADVANCED = 4000;
        public const double ORDER_HEX_EDITOR_NAMES = 10000;
        public const double ORDER_HEX_EDITOR_NAMES_GENERAL = 1000;
        public const double ORDER_HEX_EDITOR_NAMES_SCROLLBARS = 2000;
        public const double ORDER_HEX_EDITOR_NAMES_ADVANCED = 3000;

        public const string GUID_ENVIRONMENT = "66B8E553-3961-4B0D-8948-F399FA78A809";
        public const string GUID_DECOMPILER = "E380FC93-BACB-4125-8AF1-ADFAEA4D1307";
        public const string GUID_COMPILER = "3ABE6BCF-06FE-4D75-AFA0-1E75577D8BCD";
        public const string GUID_DISASSEMBLER = "9B8D176A-7BEE-46B4-995A-727C82FF7DAF";
        public const string GUID_DISASSEMBLER_CODESTYLE = "48477544-423A-46CB-B9C4-AFBC73A1DBD3";
        public const string GUID_CODE_EDITOR = "E1BA254B-C5EA-4305-801A-9336BDFA33FB";
        public const string GUID_CODE_EDITOR_CSHARP_ROSLYN = "A5170115-EC2C-495E-BBAC-0A67E311CAF6";
        public const string GUID_CODE_EDITOR_VISUAL_BASIC_ROSLYN = "A863FFDA-2AD2-4DB4-B5D4-B2363F3D450F";
        public const string GUID_DOCUMENT_VIEWER = "DEFBC59F-8FB1-4DC1-8067-B006BE07B6DA";
        public const string GUID_OUTPUT = "26FAD694-0964-476C-AA73-7EE94FBAFFA3";
        public const string GUID_REPL = "6AF674BC-0AB4-4A0C-9F41-6F83ED992DAB";
        public const string GUID_REPL_CSHARP_ROSLYN = "4A391B5A-8A9F-485E-9E48-76FEEAD0176B";
        public const string GUID_REPL_VISUAL_BASIC_ROSLYN = "7C275A4E-348E-4620-A292-60DAC69AFF7D";
        public const string GUID_HEX_EDITOR = "81B4DA71-3489-4A2D-BE18-9D0BA0D49E71";
        public const string GUID_HEX_EDITOR_DEFAULT = "1B88E778-3CF6-4E06-BCD1-12FC0E651089";
        public const string GUID_HEX_EDITOR_DEBUGGER_MEMORY = "6C458D3B-4288-47F4-BD34-4F96AE98CEE6";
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
        void Add(Guid guid, object? value = null);
        bool Has(Guid guid);
        object? GetValue(Guid guid);
    }

    public interface IAppSettingsModifiedListener
    {
        void OnSettingsModified(IAppRefreshSettings appRefreshSettings);
    }

    public interface IAppSettingsModifiedListenerMetadata
    {
        double Order { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportAppSettingsModifiedListenerAttribute : ExportAttribute, IAppSettingsModifiedListenerMetadata
    {
        public ExportAppSettingsModifiedListenerAttribute() : base(typeof(IAppSettingsModifiedListener)) => Order = double.MaxValue;
        public double Order { get; set; }
    }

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

    public interface IDotNetImageService
    {
        ImageReference GetImageReference(dnlib.DotNet.AssemblyDef assembly) => DsImages.Assembly;
        ImageReference GetImageReference(dnlib.DotNet.ModuleDef module) => DsImages.Assembly;
        ImageReference GetImageReference(dnlib.DotNet.TypeDef type) => DsImages.ClassPublic;
        ImageReference GetImageReference(dnlib.DotNet.MethodDef method) => DsImages.Method;
        ImageReference GetImageReference(dnlib.DotNet.FieldDef field) => DsImages.Field;
        ImageReference GetImageReference(dnlib.DotNet.PropertyDef property) => DsImages.Property;
        ImageReference GetImageReference(dnlib.DotNet.EventDef @event) => DsImages.Event;
        ImageReference GetNamespaceImageReference() => DsImages.Namespace;
        ImageReference GetImageReferenceParameter() => DsImages.Parameter;
    }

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
        public static ImageReference Add => new("Add");
        public static ImageReference AddReference => new("AddReference");
        public static ImageReference AdvancedBreakpointDisabled => new("AdvancedBreakpointDisabled");
        public static ImageReference AdvancedBreakpointEnabled => new("AdvancedBreakpointEnabled");
        public static ImageReference AdvancedTracepointDisabled => new("AdvancedTracepointDisabled");
        public static ImageReference AdvancedTracepointEnabled => new("AdvancedTracepointEnabled");
        public static ImageReference AssemblyError => new("AssemblyError");
        public static ImageReference AutoSizeOptimize => new("AutoSizeOptimize");
        public static ImageReference AutosWindow => new("AutosWindow");
        public static ImageReference Backwards => new("Backwards");
        public static ImageReference Binary => new("Binary");
        public static ImageReference BinaryFile => new("BinaryFile");
        public static ImageReference Bookmark => new("Bookmark");
        public static ImageReference BookmarkDisabled => new("BookmarkDisabled");
        public static ImageReference BookmarkGroupDisabled => new("BookmarkGroupDisabled");
        public static ImageReference BookmarkMainMenuItem => new("BookmarkMainMenuItem");
        public static ImageReference BoundBreakpoint => new("BoundBreakpoint");
        public static ImageReference Branch => new("Branch");
        public static ImageReference BreakpointDisabled => new("BreakpointDisabled");
        public static ImageReference BreakpointEnabled => new("BreakpointEnabled");
        public static ImageReference BreakpointError => new("BreakpointError");
        public static ImageReference BreakpointsWindow => new("BreakpointsWindow");
        public static ImageReference BreakpointWarning => new("BreakpointWarning");
        public static ImageReference BuildSolution => new("BuildSolution");
        public static ImageReference CallReturnInstructionPointer => new("CallReturnInstructionPointer");
        public static ImageReference CallReturnInstructionPointerAlert => new("CallReturnInstructionPointerAlert");
        public static ImageReference CallStackWindow => new("CallStackWindow");
        public static ImageReference Cancel => new("Cancel");
        public static ImageReference CheckDot => new("CheckDot");
        public static ImageReference ClassInternal => new("ClassInternal");
        public static ImageReference ClassProtected => new("ClassProtected");
        public static ImageReference ClassShortcut => new("ClassShortcut");
        public static ImageReference ClearBookmark => new("ClearBookmark");
        public static ImageReference ClearBreakpointGroup => new("ClearBreakpointGroup");
        public static ImageReference ClearWindowContent => new("ClearWindowContent");
        public static ImageReference CloseAll => new("CloseAll");
        public static ImageReference CloseDocumentGroup => new("CloseDocumentGroup");
        public static ImageReference CloseSolution => new("CloseSolution");
        public static ImageReference ConstantInternal => new("ConstantInternal");
        public static ImageReference ConstantPrivate => new("ConstantPrivate");
        public static ImageReference ConstantProtected => new("ConstantProtected");
        public static ImageReference ConstantPublic => new("ConstantPublic");
        public static ImageReference ConstantSealed => new("ConstantSealed");
        public static ImageReference ConstantShortcut => new("ConstantShortcut");
        public static ImageReference Copy => new("Copy");
        public static ImageReference CopyItem => new("CopyItem");
        public static ImageReference CorrelationScope => new("CorrelationScope");
        public static ImageReference CSFileNode => new("CSFileNode");
        public static ImageReference CSInteractiveWindow => new("CSInteractiveWindow");
        public static ImageReference CSProjectNode => new("CSProjectNode");
        public static ImageReference CurrentInstructionPointer => new("CurrentInstructionPointer");
        public static ImageReference CurrentInstructionPointerPaused => new("CurrentInstructionPointerPaused");
        public static ImageReference CurrentInstructionPointerStopped => new("CurrentInstructionPointerStopped");
        public static ImageReference Cursor => new("Cursor");
        public static ImageReference Cut => new("Cut");
        public static ImageReference DelegateInternal => new("DelegateInternal");
        public static ImageReference DelegatePrivate => new("DelegatePrivate");
        public static ImageReference DelegateProtected => new("DelegateProtected");
        public static ImageReference DelegatePublic => new("DelegatePublic");
        public static ImageReference DelegateShortcut => new("DelegateShortcut");
        public static ImageReference DeleteBreakpoint => new("DeleteBreakpoint");
        public static ImageReference DeleteWatch => new("DeleteWatch");
        public static ImageReference Dialog => new("Dialog");
        public static ImageReference DisableAllBreakpoints => new("DisableAllBreakpoints");
        public static ImageReference DisassemblyWindow => new("DisassemblyWindow");
        public static ImageReference DownloadNoColor => new("DownloadNoColor");
        public static ImageReference DraggedCurrentInstructionPointer => new("DraggedCurrentInstructionPointer");
        public static ImageReference DraggedInstructionPointerPaused => new("DraggedInstructionPointerPaused");
        public static ImageReference Edit => new("Edit");
        public static ImageReference Editor => new("Editor");
        public static ImageReference EnableAllBreakpoints => new("EnableAllBreakpoints");
        public static ImageReference EnumerationInternal => new("EnumerationInternal");
        public static ImageReference EnumerationItemInternal => new("EnumerationItemInternal");
        public static ImageReference EnumerationItemPrivate => new("EnumerationItemPrivate");
        public static ImageReference EnumerationItemProtected => new("EnumerationItemProtected");
        public static ImageReference EnumerationItemPublic => new("EnumerationItemPublic");
        public static ImageReference EnumerationItemSealed => new("EnumerationItemSealed");
        public static ImageReference EnumerationItemShortcut => new("EnumerationItemShortcut");
        public static ImageReference EnumerationPrivate => new("EnumerationPrivate");
        public static ImageReference EnumerationProtected => new("EnumerationProtected");
        public static ImageReference EnumerationPublic => new("EnumerationPublic");
        public static ImageReference EnumerationShortcut => new("EnumerationShortcut");
        public static ImageReference EventInternal => new("EventInternal");
        public static ImageReference EventPrivate => new("EventPrivate");
        public static ImageReference EventProtected => new("EventProtected");
        public static ImageReference EventPublic => new("EventPublic");
        public static ImageReference EventSealed => new("EventSealed");
        public static ImageReference EventShortcut => new("EventShortcut");
        public static ImageReference ExceptionInternal => new("ExceptionInternal");
        public static ImageReference ExceptionPrivate => new("ExceptionPrivate");
        public static ImageReference ExceptionProtected => new("ExceptionProtected");
        public static ImageReference ExceptionPublic => new("ExceptionPublic");
        public static ImageReference ExceptionSettings => new("ExceptionSettings");
        public static ImageReference ExceptionShortcut => new("ExceptionShortcut");
        public static ImageReference ExtensionMethod => new("ExtensionMethod");
        public static ImageReference FieldInternal => new("FieldInternal");
        public static ImageReference FieldPrivate => new("FieldPrivate");
        public static ImageReference FieldProtected => new("FieldProtected");
        public static ImageReference FieldPublic => new("FieldPublic");
        public static ImageReference FieldSealed => new("FieldSealed");
        public static ImageReference FieldShortcut => new("FieldShortcut");
        public static ImageReference FileSystemWatcher => new("FileSystemWatcher");
        public static ImageReference Fill => new("Fill");
        public static ImageReference Filter => new("Filter");
        public static ImageReference FolderClosed => new("FolderClosed");
        public static ImageReference FolderOpened => new("FolderOpened");
        public static ImageReference Forwards => new("Forwards");
        public static ImageReference GoToNext => new("GoToNext");
        public static ImageReference GoToNextInList => new("GoToNextInList");
        public static ImageReference GoToSourceCode => new("GoToSourceCode");
        public static ImageReference Image => new("Image");
        public static ImageReference Import => new("Import");
        public static ImageReference IntellisenseKeyword => new("IntellisenseKeyword");
        public static ImageReference InterfaceInternal => new("InterfaceInternal");
        public static ImageReference InterfacePrivate => new("InterfacePrivate");
        public static ImageReference InterfaceProtected => new("InterfaceProtected");
        public static ImageReference InterfacePublic => new("InterfacePublic");
        public static ImageReference InterfaceShortcut => new("InterfaceShortcut");
        public static ImageReference Label => new("Label");
        public static ImageReference Library => new("Library");
        public static ImageReference LocalsWindow => new("LocalsWindow");
        public static ImageReference LocalVariable => new("LocalVariable");
        public static ImageReference MarkupTag => new("MarkupTag");
        public static ImageReference MemoryWindow => new("MemoryWindow");
        public static ImageReference Metadata => new("Metadata");
        public static ImageReference MethodInternal => new("MethodInternal");
        public static ImageReference MethodPrivate => new("MethodPrivate");
        public static ImageReference MethodProtected => new("MethodProtected");
        public static ImageReference MethodPublic => new("MethodPublic");
        public static ImageReference MethodSealed => new("MethodSealed");
        public static ImageReference MethodShortcut => new("MethodShortcut");
        public static ImageReference ModuleFile => new("ModuleFile");
        public static ImageReference ModuleInternal => new("ModuleInternal");
        public static ImageReference ModulePrivate => new("ModulePrivate");
        public static ImageReference ModuleProtected => new("ModuleProtected");
        public static ImageReference ModulePublic => new("ModulePublic");
        public static ImageReference ModulesWindow => new("ModulesWindow");
        public static ImageReference MoveUp => new("MoveUp");
        public static ImageReference NewClass => new("NewClass");
        public static ImageReference NewDocument => new("NewDocument");
        public static ImageReference NewEvent => new("NewEvent");
        public static ImageReference NewField => new("NewField");
        public static ImageReference NewImage => new("NewImage");
        public static ImageReference NewItem => new("NewItem");
        public static ImageReference NewMethod => new("NewMethod");
        public static ImageReference NewProperty => new("NewProperty");
        public static ImageReference NewWindow => new("NewWindow");
        public static ImageReference NextBookmark => new("NextBookmark");
        public static ImageReference NextBookmarkInFile => new("NextBookmarkInFile");
        public static ImageReference NextBookmarkInFolder => new("NextBookmarkInFolder");
        public static ImageReference NuGet => new("NuGet");
        public static ImageReference OneLevelUp => new("OneLevelUp");
        public static ImageReference Open => new("Open");
        public static ImageReference OpenFolder => new("OpenFolder");
        public static ImageReference OperatorInternal => new("OperatorInternal");
        public static ImageReference OperatorPrivate => new("OperatorPrivate");
        public static ImageReference OperatorProtected => new("OperatorProtected");
        public static ImageReference OperatorPublic => new("OperatorPublic");
        public static ImageReference OperatorSealed => new("OperatorSealed");
        public static ImageReference OperatorShortcut => new("OperatorShortcut");
        public static ImageReference Output => new("Output");
        public static ImageReference Parameter => new("Parameter");
        public static ImageReference Paste => new("Paste");
        public static ImageReference Pause => new("Pause");
        public static ImageReference PreviousBookmark => new("PreviousBookmark");
        public static ImageReference PreviousBookmarkInFile => new("PreviousBookmarkInFile");
        public static ImageReference PreviousBookmarkInFolder => new("PreviousBookmarkInFolder");
        public static ImageReference Process => new("Process");
        public static ImageReference PropertyInternal => new("PropertyInternal");
        public static ImageReference PropertyPrivate => new("PropertyPrivate");
        public static ImageReference PropertyProtected => new("PropertyProtected");
        public static ImageReference PropertySealed => new("PropertySealed");
        public static ImageReference PropertyShortcut => new("PropertyShortcut");
        public static ImageReference QuestionMark => new("QuestionMark");
        public static ImageReference Redo => new("Redo");
        public static ImageReference Reference => new("Reference");
        public static ImageReference Refresh => new("Refresh");
        public static ImageReference RemoveCommand => new("RemoveCommand");
        public static ImageReference Restart => new("Restart");
        public static ImageReference Run => new("Run");
        public static ImageReference RunOutline => new("RunOutline");
        public static ImageReference Save => new("Save");
        public static ImageReference SaveAll => new("SaveAll");
        public static ImageReference Search => new("Search");
        public static ImageReference Select => new("Select");
        public static ImageReference Snippet => new("Snippet");
        public static ImageReference Solution => new("Solution");
        public static ImageReference SortAscending => new("SortAscending");
        public static ImageReference SourceFileGroup => new("SourceFileGroup");
        public static ImageReference SplitScreenHorizontally => new("SplitScreenHorizontally");
        public static ImageReference SplitScreenVertically => new("SplitScreenVertically");
        public static ImageReference StatusError => new("StatusError");
        public static ImageReference StatusHelp => new("StatusHelp");
        public static ImageReference StatusHidden => new("StatusHidden");
        public static ImageReference StatusInformation => new("StatusInformation");
        public static ImageReference StatusWarning => new("StatusWarning");
        public static ImageReference StepInto => new("StepInto");
        public static ImageReference StepOut => new("StepOut");
        public static ImageReference StepOver => new("StepOver");
        public static ImageReference Stop => new("Stop");
        public static ImageReference String => new("String");
        public static ImageReference StructureInternal => new("StructureInternal");
        public static ImageReference StructurePrivate => new("StructurePrivate");
        public static ImageReference StructureProtected => new("StructureProtected");
        public static ImageReference StructurePublic => new("StructurePublic");
        public static ImageReference StructureShortcut => new("StructureShortcut");
        public static ImageReference TableViewNameOnly => new("TableViewNameOnly");
        public static ImageReference Template => new("Template");
        public static ImageReference TemplateInternal => new("TemplateInternal");
        public static ImageReference TemplatePrivate => new("TemplatePrivate");
        public static ImageReference TemplateProtected => new("TemplateProtected");
        public static ImageReference TemplateShortcut => new("TemplateShortcut");
        public static ImageReference TerminateProcess => new("TerminateProcess");
        public static ImageReference TextFile => new("TextFile");
        public static ImageReference Thread => new("Thread");
        public static ImageReference ToggleAllBreakpoints => new("ToggleAllBreakpoints");
        public static ImageReference ToolstripPanelBottom => new("ToolstripPanelBottom");
        public static ImageReference ToolstripPanelLeft => new("ToolstripPanelLeft");
        public static ImageReference ToolstripPanelRight => new("ToolstripPanelRight");
        public static ImageReference ToolstripPanelTop => new("ToolstripPanelTop");
        public static ImageReference TracepointDisabled => new("TracepointDisabled");
        public static ImageReference TracepointEnabled => new("TracepointEnabled");
        public static ImageReference TracepointError => new("TracepointError");
        public static ImageReference TracepointWarning => new("TracepointWarning");
        public static ImageReference Type => new("Type");
        public static ImageReference Undo => new("Undo");
        public static ImageReference UndoCheckBoxList => new("UndoCheckBoxList");
        public static ImageReference UserDefinedDataType => new("UserDefinedDataType");
        public static ImageReference VBFileNode => new("VBFileNode");
        public static ImageReference VBInteractiveWindow => new("VBInteractiveWindow");
        public static ImageReference VBProjectNode => new("VBProjectNode");
        public static ImageReference Watch => new("Watch");
        public static ImageReference WordWrap => new("WordWrap");
        public static ImageReference WPFFile => new("WPFFile");
        public static ImageReference XMLFile => new("XMLFile");
        public static ImageReference XMLSchema => new("XMLSchema");
        public static ImageReference XSLTransform => new("XSLTransform");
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
    public readonly struct GuidObject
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
        public const string APP_MENU_DEBUG_WINDOWS_GUID = "7F95892B-975D-4217-A497-2EB0504489F4";
        public const string APP_MENU_VIEW_BOOKMARKS_GUID = "69DBE925-ED20-43D5-B1EF-EBAB0BAE9E9A";
        public const string GLYPHMARGIN_GUID = "53F9F2FF-5AF8-4FC6-B849-74AB88EFB367";
        public const double ORDER_APP_MENU_FILE = 0;
        public const double ORDER_APP_MENU_EDIT = 1000;
        public const double ORDER_APP_MENU_VIEW = 2000;
        public const double ORDER_APP_MENU_DEBUG = 10000;
        public const double ORDER_APP_MENU_WINDOW = 1000000;
        public const double ORDER_APP_MENU_HELP = 1001000;
        public static readonly string GUIDOBJ_UNKNOWN_GUID = "9BD7C228-91A0-4140-8E8B-AB0450B418CA";
        public static readonly string GUIDOBJ_DOCUMENTS_TREEVIEW_GUID = "F64505EB-6D8B-4332-B697-73B2D1EE6C37";
        public static readonly string GUIDOBJ_ANALYZER_TREEVIEW_GUID = "4C7D6317-C84A-42E6-A582-FCE3ED35EBE6";
        public static readonly string GUIDOBJ_SEARCH_GUID = "7B460F9C-424D-48B3-8FD3-72CEE8DD58E5";
        public static readonly string GUIDOBJ_TREEVIEW_NODES_ARRAY_GUID = "B116BABD-BD8B-4870-968A-D1871CC21638";
        public static readonly string GUIDOBJ_SEARCHRESULT_GUID = "50CD0058-6406-4ACA-A386-1A4E07561C62";
        public static readonly string GUIDOBJ_CODE_REFERENCE_GUID = "751F4075-D420-4196-BCF0-A0149A8948A4";
        public static readonly string GUIDOBJ_DOCUMENTS_TABCONTROL_GUID = "AB1B4BCE-D8C1-43BE-8822-C124FBCAC260";
        public static readonly string GUIDOBJ_TABGROUP_GUID = "87B2F94A-D80B-45FD-BB31-71E390CA6C01";
        public static readonly string GUIDOBJ_TOOLWINDOWGROUP_GUID = "3E9743F1-A2E0-4C5A-B463-3E8CF6D677E4";
        public static readonly string GUIDOBJ_TOOLWINDOW_TABCONTROL_GUID = "33FEE79F-7998-4D63-8E6F-B3AD86134960";
        public static readonly string GUIDOBJ_DOCUMENTVIEWERCONTROL_GUID = "FF1980C8-049C-4B9C-8298-5B5C30558A97";
        public static readonly string GUIDOBJ_DOCUMENTVIEWER_GUID = "F7088928-7BF0-4044-B631-201F6565077A";
        public static readonly string GUIDOBJ_TEXTEDITORPOSITION_GUID = "F093458D-C95B-4745-8388-047DE348B500";
        public static readonly string GUIDOBJ_HEXEDITORPOSITION_GUID = "DF87FB1F-D902-4365-BA52-655A7B27C94A";
        public static readonly string GUIDOBJ_ASMEDITOR_HEXVIEW_GUID = "95F0CEE5-44D0-468A-B214-69F91B76A84C";
        public static readonly string GUIDOBJ_DEBUGGER_MEMORY_HEXVIEW_GUID = "8AD6778E-015E-4520-8B77-A6A2E23FFCFF";
        public static readonly string GUIDOBJ_GLYPHMARGIN_GUID = "60A3ECC3-3714-418E-8C26-D33F00EA31B4";
        public static readonly string GUIDOBJ_REPL_TEXTEDITORCONTROL_GUID = "18953907-F276-43F8-B267-DFEA192DD9B8";
        public static readonly string GUIDOBJ_REPL_EDITOR_GUID = "530F5283-6FCF-49EC-A7D1-52D456C9C846";
        public static readonly string GUIDOBJ_WPF_TEXTVIEW_GUID = "2579A07D-C6F5-4A13-B0FB-2C8828278C0C";
        public static readonly string GUIDOBJ_WPF_TEXTVIEW_HOST_GUID = "C1F6C5AB-1E0F-4BF3-A787-39AA78F0F7A1";
        public static readonly string GUIDOBJ_WPF_TEXTVIEW_MARGIN_GUID = "36C94DC4-05AA-4F2B-A6C4-02EFE187AAA3";
        public static readonly string GUIDOBJ_WPF_HEXVIEW_HOST_GUID = "D63537FA-9D09-44E0-A345-41B7457CFD69";
        public static readonly string GUIDOBJ_WPF_HEXVIEW_GUID = "2A57190E-B129-4083-8427-EC2DC6C53D55";
        public static readonly string GUIDOBJ_WPF_HEXVIEW_MARGIN_GUID = "9CFD1794-C39A-4529-89BF-03C0C6E1714F";
        public static readonly string GUIDOBJ_MARGIN_POINT_GUID = "FEAC116C-FA91-42D9-A646-BD8F3A6A6EFD";
        public static readonly string GUIDOBJ_LOG_TEXTEDITORCONTROL_GUID = "898C7BE5-EDAE-42E5-A97F-1FA73C18ED36";
        public static readonly string GUIDOBJ_LOG_EDITOR_GUID = "7ED3CA27-F8F2-4EB8-B9CA-690B27243403";
        public static readonly string GUIDOBJ_OUTPUT_SERVICE_GUID = "FB4F524A-7096-46CD-BCE2-EC2550EFCC92";
        public static readonly string GUIDOBJ_ACTIVE_OUTPUT_TEXTPANE_GUID = "5787A5D8-80DE-437F-A44A-6FD0138DBB57";
        public static readonly string GUIDOBJ_CODE_EDITOR_GUID = "297907F8-38BE-4C8C-90D1-3400BB0EB36E";
        public static readonly string GUIDOBJ_BREAKPOINT_GUID = "A229BFE6-0445-4B5C-9D4B-E590995B9D93";
        public static readonly string GUIDOBJ_BOOKMARK_GUID = "71BD1A39-50A8-43C2-B88A-8986D0C674B4";
        public static readonly string GUIDOBJ_VARIABLES_WINDOW_TREEVIEW_GUID = "6415325D-11CC-48C7-9E7B-15D363B7D18E";
        public static readonly string GUIDOBJ_DBGVALUENODES_ARRAY_GUID = "8A90931A-6C56-4C6D-BAEF-F2A3338EED36";
        public const string GROUP_APP_MENU_FILE_SAVE = "0,557C4B2D-5966-41AF-BFCA-D0A36DB5D6D8";
        public const string GROUP_APP_MENU_FILE_OPEN = "1000,636D9C45-00A9-461F-8947-E01755929A5B";
        public const string GROUP_APP_MENU_FILE_EXIT = "1000000,6EBA065B-5A1E-4DD4-B91A-339F2D2ED66E";
        public const string GROUP_APP_MENU_EDIT_UNDO = "0,3DFFD4E1-CFD9-442D-B1E5-E1E98AB8766B";
        public const string GROUP_APP_MENU_EDIT_FIND = "1000,240D24B1-1A37-41B8-8A9A-94CD72C08145";
        public const string GROUP_APP_MENU_EDIT_ASMED_DELETE = "2000,F483414D-5CA0-4CE3-9FB2-BFB21987D9F4";
        public const string GROUP_APP_MENU_EDIT_ASMED_MISC = "3000,3DCA360E-3CCD-4F27-AF50-A254CD5F9C83";
        public const string GROUP_APP_MENU_EDIT_ASMED_NEW = "4000,178A6FD0-2F22-466D-8F2E-664E5531F50B";
        public const string GROUP_APP_MENU_EDIT_ASMED_SETTINGS = "5000,69EA4DD7-8220-43A5-9812-F1EC221AD7D8";
        public const string GROUP_APP_MENU_EDIT_HEX = "6000,6D8CA476-8D3D-468E-A895-40F3A9D5A25C";
        public const string GROUP_APP_MENU_EDIT_HEX_MD = "7000,36F0A9CA-5D14-4F56-8F64-ED3628FB5F30";
        public const string GROUP_APP_MENU_EDIT_HEX_GOTO_MD = "8000,1E0213F3-0578-43D9-A12D-14AE30EFD0EA";
        public const string GROUP_APP_MENU_EDIT_HEX_COPY = "9000,32791A7F-4CFC-49D2-B066-A611A9E362DB";
        public const string GROUP_APP_MENU_VIEW_OPTS = "0,FCBA133F-F62B-4DB2-BEC9-5AE11C95873B";
        public const string GROUP_APP_MENU_VIEW_WINDOWS = "1000,599D070A-521E-4A1B-80DB-62C9B0AB48FA";
        public const string GROUP_APP_MENU_VIEW_OPTSDLG = "1000000,AAA7FF98-47CD-4ABF-8824-EE20A283EEB3";
        public const string GROUP_APP_MENU_BOOKMARKS_WINDOWS = "0,73401CB5-1573-4868-96C9-6141EF39F44F";
        public const string GROUP_APP_MENU_BOOKMARKS_COMMANDS1 = "1000,F6008A3C-8EBF-459F-8446-6D96D02060DC";
        public const string GROUP_APP_MENU_BOOKMARKS_COMMANDS2 = "2000,10E117AF-68CF-47ED-AEA9-80CDDEDA3C16";
        public const string GROUP_APP_MENU_BOOKMARKS_COMMANDS3 = "3000,2E6C9563-FF9F-433B-B03A-A5CFA4228A78";
        public const string GROUP_APP_MENU_THEMES_THEMES = "0,AAE0CE90-DB6E-4E8D-9E1B-9BF7ABBDBB32";
        public const string GROUP_APP_MENU_DEBUG_WINDOWS = "-1000,B4D89733-91AC-4C2F-8808-3AEBD2A686C9";
        public const string GROUP_APP_MENU_DEBUG_START = "0,118A7201-7560-443E-B2F6-7F6369A253A2";
        public const string GROUP_APP_MENU_DEBUG_CONTINUE = "1000,E9AEB324-1425-4CBF-8998-B1796A16AA06";
        public const string GROUP_APP_MENU_DEBUG_STEP_CURRENTPROCESS = "1999,D7C0F536-DD76-428C-8E87-A9D27D4C19A9";
        public const string GROUP_APP_MENU_DEBUG_STEP = "2000,5667E48E-5E33-46E9-9661-98B979D65F5D";
        public const string GROUP_APP_MENU_DEBUG_BREAKPOINTS = "3000,2684EC1B-45A7-4412-BCBF-81345845FF54";
        public const string GROUP_APP_MENU_DEBUG_OPTIONS = "1000000,F3B4A871-C8D8-40CA-A881-7BEF2328145C";
        public const string GROUP_APP_MENU_DEBUG_WINDOWS_SETTINGS = "0,37136731-930E-4D87-8144-03DB3217668D";
        public const string GROUP_APP_MENU_DEBUG_WINDOWS_VALUES = "3000,BC7F81CF-49A1-4F59-B789-56EEDAA375BE";
        public const string GROUP_APP_MENU_DEBUG_WINDOWS_WATCH_SUB = "0,2248FFD3-0377-4434-B293-378DDD605DF3";
        public const string GROUP_APP_MENU_DEBUG_WINDOWS_INFO = "6000,2721D995-74E5-4AA8-9E32-FBB2EDCE768F";
        public const string GROUP_APP_MENU_DEBUG_WINDOWS_MEMORY = "7000,246D698C-04F2-4998-88FB-46853D62E290";
        public const string GROUP_APP_MENU_DEBUG_WINDOWS_MEMORY_SUB = "0,3B088B70-F2D6-4388-8B5D-397372CEAC9F";
        public const string GROUP_APP_MENU_WINDOW_WINDOW = "0,27A8834B-D6BF-4267-803D-15DECAFAEA05";
        public const string GROUP_APP_MENU_WINDOW_TABGROUPS = "1000,3890B3CB-2DE5-4745-A8F8-61A379485345";
        public const string GROUP_APP_MENU_WINDOW_TABGROUPSCLOSE = "2000,11548593-C399-4EA8-B944-60603BE1FD4B";
        public const string GROUP_APP_MENU_WINDOW_TABGROUPSVERT = "3000,7E948EE4-59EA-47F2-B1C8-C5A5DB6F13B9";
        public const string GROUP_APP_MENU_WINDOW_ALLWINDOWS = "1000000,0BBFA4E5-3C54-41E9-BC74-69ADDC09CECC";
        public const string GROUP_APP_MENU_HELP_LINKS = "0,35CCC7A7-D1C0-4F70-AAFC-7E7CD90B4735";
        public const string GROUP_APP_MENU_HELP_ABOUT = "1000000,835F06B5-67FB-4D01-8920-9D9E2FED9238";
        public const string GROUP_CTX_DOCVIEWER_TABS = "0,3576E74B-8D4D-47EE-9925-462B1007C879";
        public const string GROUP_CTX_DOCVIEWER_DEBUG = "1000,46C39BDA-35F5-4416-AAE2-A2FE05645F79";
        public const string GROUP_CTX_DOCVIEWER_ASMED_SAVE = "2000,57ED92C1-3292-47DD-99CD-FB777DDF1276";
        public const string GROUP_CTX_DOCVIEWER_ASMED_DELETE = "3000,7A3E4F42-37A5-4A85-B403-62E6CD091E1D";
        public const string GROUP_CTX_DOCVIEWER_ASMED_NEW = "4000,15776B90-55EF-4ABE-9EC8-FB4A1E49A76F";
        public const string GROUP_CTX_DOCVIEWER_ASMED_SETTINGS = "5000,4E4FF711-D262-452D-BA1A-38A6D9951CE2";
        public const string GROUP_CTX_DOCVIEWER_ASMED_ILED = "6000,5DD87F08-FB00-4D00-9503-29590A8079CE";
        public const string GROUP_CTX_DOCVIEWER_TOKENS = "7000,096957CB-B94D-4A47-AC6D-DBF4C63C6955";
        public const string GROUP_CTX_DOCVIEWER_HEX = "9000,81BEEEAD-9498-4AD5-B387-006E93FD4014";
        public const string GROUP_CTX_DOCVIEWER_HEX_MD = "10000,0BE33A51-E400-4E3D-9B48-FF91E4A78303";
        public const string GROUP_CTX_DOCVIEWER_HEX_COPY = "12000,E18271DD-7571-4509-9A7D-37E283BCF7C2";
        public const string GROUP_CTX_DOCVIEWER_DEBUGRT = "13000,5A9207C0-C0E5-464D-B7A2-FB29ADA9C090";
        public const string GROUP_CTX_DOCVIEWER_OTHER = "14000,47308D41-FCAD-4518-9859-AD67C2B912BB";
        public const string GROUP_CTX_DOCVIEWER_EDITOR = "15000,FD52ABD1-6DB2-48C3-A5DB-809ECE5EBBB2";
        public const string GROUP_CTX_HEXVIEW_SHOW = "0,261BB98C-6C43-4258-9C4E-7A3702298DE0";
        public const string GROUP_CTX_HEXVIEW_EDIT = "1000,63AE7AC9-B507-4474-9BB3-9B64B2036D34";
        public const string GROUP_CTX_HEXVIEW_MISC = "10000,73D6E16B-6AF4-4F6D-8515-6D63ECDBFA3F";
        public const string GROUP_CTX_HEXVIEW_COPY = "99000,34DCFAE6-7D6A-428A-8E71-5151616A08A3";
        public const string GROUP_CTX_HEXVIEW_OPTS = "100000,0794156A-1EDE-45EC-9C41-48E27DE14085";
        public const string GROUP_CTX_HEXVIEW_FIND = "101000,8BD504DA-A927-4CBC-9E77-C873560C530F";
        public const string GROUP_CTX_TABS_CLOSE = "0,FABC0864-6B57-4C49-A1AF-6015F7CFB5F4";
        public const string GROUP_CTX_TABS_GROUPS = "1000,1F89B1F4-8A1F-41FC-8B19-AF3F36AE806E";
        public const string GROUP_CTX_TABS_GROUPSCLOSE = "2000,80871274-20F2-4A51-8697-C3439781CA40";
        public const string GROUP_CTX_TABS_GROUPSVERT = "3000,15174C91-6EA8-47E3-880E-FCDF607974F1";
        public const string GROUP_CTX_TOOLWINS_CLOSE = "0,D6F31BC9-2474-44B9-8786-D3044F6F402C";
        public const string GROUP_CTX_TOOLWINS_GROUPS = "1000,32E1C678-7889-499D-8BC3-C22160E7E2AC";
        public const string GROUP_CTX_TOOLWINS_GROUPSCLOSE = "2000,61D665C4-B55D-45BF-B592-85D174C0A1E7";
        public const string GROUP_CTX_TOOLWINS_GROUPSVERT = "3000,3F438576-672F-4865-B581-759D5DC678D5";
        public const string GROUP_CTX_SEARCH_TABS = "0,249A0912-68BE-4468-931A-055726958EA4";
        public const string GROUP_CTX_SEARCH_TOKENS = "1000,8B57D21D-8109-424A-A337-DB61BE361ED4";
        public const string GROUP_CTX_SEARCH_DEBUG = "2000,AC4A027D-7C4C-422A-A619-BF6DFF4DE7F9";
        public const string GROUP_CTX_SEARCH_OTHER = "5000,255AE50D-3638-4128-808D-FC8910BA9279";
        public const string GROUP_CTX_SEARCH_OPTIONS = "10000,2A261412-7DCD-4CD1-B936-783C67476E99";
        public const string GROUP_CTX_ANALYZER_TABS = "0,BC8D4C75-B5BC-4964-9A3C-E9EE33F928B0";
        public const string GROUP_CTX_ANALYZER_TOKENS = "1000,E3FB23EB-EFA8-4C80-ACCD-DCB714BBAFC7";
        public const string GROUP_CTX_ANALYZER_DEBUG = "2000,9DE7F11A-7F72-43E2-AB6E-E8E8587B956F";
        public const string GROUP_CTX_ANALYZER_OTHER = "5000,A766D535-4069-4AF7-801E-F4B87A2D0F84";
        public const string GROUP_CTX_ANALYZER_OPTIONS = "10000,FD6E5D84-A83C-4D0A-8A77-EE755DE76999";
        public const string GROUP_CTX_DOCUMENTS_TABS = "0,3FEF128B-8320-4ED0-B03B-0932FCCDA98E";
        public const string GROUP_CTX_DOCUMENTS_ASMED_SAVE = "1000,9495E6B9-0C5C-484A-9354-A5D19A5010DE";
        public const string GROUP_CTX_DOCUMENTS_ASMED_DELETE = "2000,17B24EE5-C1C0-441D-9B6F-C7632AF4C539";
        public const string GROUP_CTX_DOCUMENTS_ASMED_MISC = "3000,928EDD44-E4A9-4EA9-93FF-55709943A088";
        public const string GROUP_CTX_DOCUMENTS_ASMED_NEW = "4000,05FD56B0-CAF9-48E1-9CED-5221E8A13140";
        public const string GROUP_CTX_DOCUMENTS_ASMED_SETTINGS = "5000,2247C4DB-73B8-4926-96EB-1C16EAF4A3E4";
        public const string GROUP_CTX_DOCUMENTS_ASMED_ILED = "6000,9E0E8539-751E-47EA-A0E9-EAB3A45724E3";
        public const string GROUP_CTX_DOCUMENTS_TOKENS = "7000,C98101AD-1A59-42AE-B446-16545F39DC7A";
        public const string GROUP_CTX_DOCUMENTS_DEBUGRT = "9000,9A151E30-AC16-4745-A819-24AA199E82CB";
        public const string GROUP_CTX_DOCUMENTS_DEBUG = "10000,080A553F-F066-41DC-9CC6-B4CCF2C48675";
        public const string GROUP_CTX_DOCUMENTS_OTHER = "11000,15776535-8A1D-4255-8C3D-331163324C7C";
        public const string GROUP_CTX_BOOKMARKS_COPY = "0,1633C2A1-5A65-41FF-B83D-E6B0E1B565EC";
        public const string GROUP_CTX_BOOKMARKS_CODE = "1000,3932F616-AD0B-4310-A4DE-678AF7E9C149";
        public const string GROUP_CTX_BOOKMARKS_SETTINGS = "2000,12AFA15C-7D72-41FB-A65C-92367D8091A2";
        public const string GROUP_CTX_BOOKMARKS_CMDS1 = "3000,4287B6E2-256F-4A8A-9041-EA7BE393C18A";
        public const string GROUP_CTX_BOOKMARKS_EXPORT = "5000,565EDE0D-4139-486E-A486-CD6B3657E5FF";
        public const string GROUP_CTX_BOOKMARKS_OPTS = "10000,1D7EEE8F-CD29-4F4E-A4A8-6906680B0601";
        public const string GROUP_CTX_DBG_CODEBPS_COPY = "0,FB604477-5E55-4B55-91A4-0E06762FED83";
        public const string GROUP_CTX_DBG_CODEBPS_CODE = "1000,5918522A-B51A-430D-8351-561FF0618AB3";
        public const string GROUP_CTX_DBG_CODEBPS_SETTINGS = "1500,466C6110-9CD4-4D64-B532-8DCFC61C01EC";
        public const string GROUP_CTX_DBG_CODEBPS_CMDS1 = "2000,3F86C3D0-9FCF-4DF8-93D7-2C1D202DC22D";
        public const string GROUP_CTX_DBG_CODEBPS_EXPORT = "4000,51A2286D-423B-447D-82B7-4A8AAE9D1203";
        public const string GROUP_CTX_DBG_CODEBPS_OPTS = "10000,E326374F-8D4F-4CC4-B454-BB3F2C585299";
        public const string GROUP_CTX_DBG_MODULEBPS_COPY = "0,648E5B4C-BADE-4226-9B18-EE983438728E";
        public const string GROUP_CTX_DBG_MODULEBPS_CMDS1 = "1000,F07E3763-5827-4DE1-95A3-EEBD224B711A";
        public const string GROUP_CTX_DBG_MODULEBPS_CMDS2 = "2000,2AE615AA-3786-424A-8C90-B028032DFD6C";
        public const string GROUP_CTX_DBG_MODULEBPS_EXPORT = "4000,B6A97E72-7CAD-4C36-951A-A8BF1F9BCFBA";
        public const string GROUP_CTX_DBG_CALLSTACK_COPY = "0,FA7DD7BA-CC6B-46F4-8838-F8015B586911";
        public const string GROUP_CTX_DBG_CALLSTACK_FRAME = "1000,5F24F714-41CB-4111-89C1-BCA9734115B0";
        public const string GROUP_CTX_DBG_CALLSTACK_BPS = "1500,C3FC3901-808B-472F-BB71-9AC7E75F1413";
        public const string GROUP_CTX_DBG_CALLSTACK_HEXOPTS = "2000,66C60524-E129-491D-A8A8-7939B567BC3A";
        public const string GROUP_CTX_DBG_CALLSTACK_OPTS = "3000,8B40E062-CACD-4BF0-BFE2-6003400E9DC8";
        public const string GROUP_CTX_DBG_EXCEPTIONS_COPY = "0,836ECA3F-DD93-4843-B752-B81D4A67F1A7";
        public const string GROUP_CTX_DBG_EXCEPTIONS_ADD = "1000,27050687-6367-48C4-A036-E6E368965BB4";
        public const string GROUP_CTX_DBG_EXCEPTIONS_OPTIONS = "5000,64A4FCD8-64BD-4435-84E3-5FD0F78BFFCF";
        public const string GROUP_CTX_DBG_VARIABLES_WINDOW_COPY = "0,5DE1C544-8079-4C4E-ABB1-7CE34BDF6A94";
        public const string GROUP_CTX_DBG_VARIABLES_WINDOW_VALUES = "1000,1A0FDB51-7DCC-4B18-A4BA-0A6A45A8B14A";
        public const string GROUP_CTX_DBG_VARIABLES_WINDOW_HEXOPTS = "2000,72E9B097-DD72-411E-B9FC-B01AE30EF24F";
        public const string GROUP_CTX_DBG_VARIABLES_WINDOW_TREE = "3000,877A4CC7-3074-4EFF-9C6B-96D1203F55F5";
        public const string GROUP_CTX_DBG_VARIABLES_WINDOW_OPTS = "4000,93573019-549D-40EC-8B3C-D515DACB3C47";
        public const string GROUP_CTX_DBG_MODULES_COPY = "0,A43EAAA4-2729-418A-B5B8-39237D2E998D";
        public const string GROUP_CTX_DBG_MODULES_GOTO = "1000,D981D937-B196-42F9-8AB8-FED62E3C4C43";
        public const string GROUP_CTX_DBG_MODULES_HEXOPTS = "2000,4ABA3476-C88E-47F4-B299-46FE12C38AA3";
        public const string GROUP_CTX_DBG_MODULES_DIRS = "3000,84F6531F-567B-43F8-9251-5566244F00A7";
        public const string GROUP_CTX_DBG_MODULES_SAVE = "4000,1B07EE10-60B5-442A-9EC5-63C3D20F5A9E";
        public const string GROUP_CTX_DBG_THREADS_COPY = "0,F11E427D-6B88-44B9-ACFF-4D8AD8131DC0";
        public const string GROUP_CTX_DBG_THREADS_HEXOPTS = "1000,960A6F14-846D-42EE-BD1E-4C1C91ECB21F";
        public const string GROUP_CTX_DBG_THREADS_CMDS = "2000,B7B20F2D-6FE1-4415-BC4A-D92B31EE9342";
        public const string GROUP_CTX_DBG_PROCESSES_COPY = "0,CC3C28D9-E9F7-448B-9299-31038143439F";
        public const string GROUP_CTX_DBG_PROCESSES_CONTINUE = "1000,3F9F65B7-A18C-4657-AED7-CBB521196C34";
        public const string GROUP_CTX_DBG_PROCESSES_TERMINATE = "2000,276A37FE-50C8-4B56-BF56-4A0F414207DF";
        public const string GROUP_CTX_DBG_PROCESSES_OPTIONS = "3000,09039E26-03A2-453C-B164-F43DF8154D3F";
        public const string GROUP_CTX_DBG_PROCESSES_ATTACH = "4000,1F9D28D0-282B-46BB-9E2D-59703E28A5FF";
        public const string GROUP_CTX_REPL_RESET = "0,407111D9-B090-4151-83FF-2C01C3816DF3";
        public const string GROUP_CTX_REPL_COPY = "1000,E246D458-5DBD-41A6-866B-948793A1D125";
        public const string GROUP_CTX_REPL_CLEAR = "2000,1B3A6F12-AB30-4750-AB62-BB34DE4D9D0C";
        public const string GROUP_CTX_REPL_SAVE = "3000,F2D18E19-FBA7-4DFF-A72D-B88C44DBFC43";
        public const string GROUP_CTX_REPL_SETTINGS = "4000,0585159F-E555-433D-B854-42A36487B7C4";
        public const string GROUP_CTX_OUTPUT_COPY = "0,7E2D36F5-9F04-411C-81B6-DD92B53A9D57";
        public const string GROUP_CTX_OUTPUT_SETTINGS = "1000,DF1E714B-B1E3-4B6F-948E-36C4B69AA649";
        public const string GROUP_CTX_OUTPUT_USER_COMMANDS = "2000,A48F98FE-5BA6-4023-A7E5-0C3D6AFCC10B";
        public const string GROUP_CTX_CODEEDITOR_COMPILE = "0,3920F03E-3345-4557-AEBC-11EF272C6D62";
        public const string GROUP_CTX_CODEEDITOR_COPY = "5000,3B7890A7-AF3C-4FA2-9554-B0FA65B9F767";
        public const string GROUP_CTX_CODEEDITOR_FIND= "6000,CDE742E8-31DA-4D96-A641-73A36CCF0DC0";
        public const string GROUP_GLYPHMARGIN_DEBUG_CODEBPS_SETTINGS = "0,FB70F59F-7507-43C1-AD7B-BCBDD60375F6";
        public const string GROUP_GLYPHMARGIN_DEBUG_CODEBPS_EDIT = "5000,B31BDBFD-3C44-4D14-92E8-85141167696F";
        public const string GROUP_GLYPHMARGIN_DEBUG_CODEBPS_EXPORT = "10000,EEC8041B-DC23-4E50-BEBC-BB71AB36631D";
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
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_LOCALS = 20000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_AUTOS = 20001;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_WATCH = 20002;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_CODEBREAKPOINTS = 20003;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_MODULEBREAKPOINTS = 20004;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_CALLSTACK = 20005;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_THREADS = 20006;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_EXCEPTIONS = 20007;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_MODULES = 20008;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_PROCESSES = 20009;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_MEMORY = 20010;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_DEBUGGER_STATIC_FIELDS = 20011;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_SCRIPTING_CSHARP = 21000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_SCRIPTING_VISUALBASIC = 22000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_BOOKMARKS = 23000;
        public static readonly double DEFAULT_CONTENT_ORDER_BOTTOM_OUTPUT = 30000;
        public static readonly double DEFAULT_CONTENT_ORDER_TOP_SEARCH = 10000;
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
        IDocumentTreeView DocumentTreeView => throw new NotSupportedException();
        dnSpy.Contracts.Documents.TreeView.Resources.IResourceNodeFactory ResourceNodeFactory => throw new NotSupportedException();
        IDocumentTreeNodeFilter Filter => throw new NotSupportedException();
        dnSpy.Contracts.TreeView.Text.ITreeViewNodeTextElementProvider TreeViewNodeTextElementProvider => throw new NotSupportedException();
        int FilterVersion => 0;
        bool ShowAssemblyVersion => false;
        bool ShowAssemblyPublicKeyToken => false;
    }

    public abstract class DocumentTreeNodeData : TreeNodeData
    {
        public IDocumentTreeNodeDataContext Context { get; set; } = null!;
        public abstract NodePathName NodePathName { get; }
        protected virtual ImageReference GetIcon(IDotNetImageService dnImgMgr) => ImageReference.None;
        protected virtual ImageReference? GetExpandedIcon(IDotNetImageService dnImgMgr) => null;
        public virtual FilterType GetFilterType(IDocumentTreeNodeFilter filter) => filter.GetResultOther(this).FilterType;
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
        public string ToString(DocumentNodeWriteOptions options = DocumentNodeWriteOptions.None) => ToString(Context?.Decompiler!, options);
        protected void WriteFilename(ITextColorWriter output) => output.WriteFilename(this.GetModule()?.Location ?? "???");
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

    public class AssemblyDocumentNode : DsDocumentNode, dnSpy.Contracts.TreeView.IMDTokenNode
    {
        public AssemblyDocumentNode(IDsDocument? document = null) : base(document) { }
        public AssemblyDocumentNode(IDsDotNetDocument document) : base(document) { }
        public new IDsDotNetDocument Document => (IDsDotNetDocument)base.Document;
        public bool IsExe => (Document.ModuleDef!.Characteristics & dnlib.PE.Characteristics.Dll) == 0;
        dnlib.DotNet.IMDTokenProvider? dnSpy.Contracts.TreeView.IMDTokenNode.Reference => Document.AssemblyDef;
        public override Guid Guid => new(DocumentTreeViewConstants.ASSEMBLY_NODE_GUID);
    }

    public class ModuleDocumentNode : DsDocumentNode, dnSpy.Contracts.TreeView.IMDTokenNode
    {
        public ModuleDocumentNode(IDsDocument? document = null) : base(document) { }
        public ModuleDocumentNode(IDsDotNetDocument document) : base(document) { }
        public new IDsDotNetDocument Document => (IDsDotNetDocument)base.Document;
        dnlib.DotNet.IMDTokenProvider? dnSpy.Contracts.TreeView.IMDTokenNode.Reference => Document.ModuleDef;
        public NamespaceNode Create(string name) => Context.DocumentTreeView.Create(name);
        public NamespaceNode? FindNode(string? ns) => Context.DocumentTreeView.FindNamespaceNode(Document, ns);
        public override Guid Guid => new(DocumentTreeViewConstants.MODULE_NODE_GUID);
    }

    public class NamespaceNode : DocumentTreeNodeData
    {
        public string Name { get; set; }
        public NamespaceNode(string name) => Name = name;
        public TypeNode Create(dnlib.DotNet.TypeDef type) => Context.DocumentTreeView.Create(type);
        public override Guid Guid => new(DocumentTreeViewConstants.NAMESPACE_NODE_GUID);
        public override NodePathName NodePathName => new(Guid, Name);
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.Namespace, string.IsNullOrEmpty(Name) ? "{ }" : Name);
    }

    public class TypeNode : DocumentTreeNodeData, IMDTokenNode
    {
        public dnlib.DotNet.TypeDef TypeDef { get; }
        public MethodNode Create(dnlib.DotNet.MethodDef method) => Context.DocumentTreeView.Create(method);
        public PropertyNode Create(dnlib.DotNet.PropertyDef property) => Context.DocumentTreeView.Create(property);
        public EventNode Create(dnlib.DotNet.EventDef @event) => Context.DocumentTreeView.Create(@event);
        public FieldNode Create(dnlib.DotNet.FieldDef field) => Context.DocumentTreeView.Create(field);
        public TypeNode Create(dnlib.DotNet.TypeDef type) => Context.DocumentTreeView.CreateNested(type);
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
        public bool HasMovedCaret { get; set; }
        public IDocumentTab? Tab { get; set; }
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
    public interface IOutputWriter : ITextColorWriter
    {
        void WriteLine(object color, string? text) { Write(color, text); Write(BoxedTextColor.Text, Environment.NewLine); }
        void WriteLine(TextColor color, string? text) => WriteLine(color.Box(), text);
        void Write(IEnumerable<ColorAndText> text)
        {
            if (text is null)
                return;
            foreach (var t in text)
                Write(t.Color, t.Text);
        }
    }

    public interface IOutputTextPane : IOutputWriter
    {
        Guid Guid { get; }
        string Name { get; }
        new void Write(TextColor color, string? text) => Write(color.Box(), text);
        new void WriteLine(TextColor color, string? text) => WriteLine(color.Box(), text);
        void WriteLine() => WriteLine(BoxedTextColor.Text, Environment.NewLine);
        dnSpy.Contracts.Scripting.Roslyn.ICachedWriter CreateWriter() => throw new NotSupportedException();
        void Clear() { }
        string GetText() => string.Empty;
    }

    public interface IOutputService
    {
        IOutputTextPane Create(Guid guid, string name);
        IOutputTextPane Create(Guid guid, string name, Microsoft.VisualStudio.Utilities.IContentType? contentType) => Create(guid, name);
        IOutputTextPane Create(Guid guid, string name, string contentType) => Create(guid, name);
        IOutputTextPane? TryGet(Guid guid);
        IOutputTextPane? GetTextPane(Guid guid) => TryGet(guid);
        void Select(Guid guid) { }
    }

    public interface IOutputServiceListener { }

    public interface IOutputServiceListener2 : IOutputServiceListener
    {
        void Initialize(IOutputService outputService);
    }

    public interface IOutputServiceListenerMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportOutputServiceListenerAttribute : ExportAttribute, IOutputServiceListenerMetadata
    {
        public ExportOutputServiceListenerAttribute() : this(double.MaxValue) { }
        public ExportOutputServiceListenerAttribute(double order) : base(typeof(IOutputServiceListener)) => Order = order;
        public double Order { get; set; }
    }
}

namespace dnSpy.Contracts.Themes
{
    public interface IThemeColor
    {
        string Name { get; }
        System.Windows.FontWeight? FontWeight => null;
        System.Windows.FontStyle? FontStyle => null;
        System.Windows.Media.Brush? Foreground { get; }
        System.Windows.Media.Brush? Background { get; }
        System.Windows.Media.Brush? Color3 => null;
        System.Windows.Media.Brush? Color4 => null;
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
        IThemeColor GetColor(ColorType colorType) => throw new NotSupportedException();
        IThemeColor GetTextColor(ColorType colorType) => throw new NotSupportedException();
        IThemeColor GetExplicitColor(ColorType colorType) => throw new NotSupportedException();
    }

    public interface IThemeService
    {
        ITheme Theme { get; }
        event EventHandler<ThemeChangedEventArgs>? ThemeChangedHighPriority { add { } remove { } }
        event EventHandler<ThemeChangedEventArgs>? ThemeChanged { add { } remove { } }
        event EventHandler<ThemeChangedEventArgs>? ThemeChangedLowPriority { add { } remove { } }
    }
}

namespace dnSpy.Contracts.Scripting
{
    public interface IServiceLocator
    {
        T Resolve<T>() where T : class;
        T? TryResolve<T>() where T : class;
    }
}
