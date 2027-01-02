using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using dnSpy.Contracts.App;
using dnSpy.Contracts.Extension;
using DnSpy.Extension.BamlDecompiler;
using DnSpy.Extensions;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfMessageBox = System.Windows.MessageBox;
using WpfMessageBoxButton = System.Windows.MessageBoxButton;
using WpfMessageBoxImage = System.Windows.MessageBoxImage;
using WpfMessageBoxResult = System.Windows.MessageBoxResult;
using WpfWindow = System.Windows.Window;
using WinForms = System.Windows.Forms;

namespace DnSpy.App.Services;

/// <summary>
/// Real classic WPF XAML/BAML + window/dialog + MessageBox compatibility path for classic .x.dll
/// extensions. XAML/BAML resources are loaded from the extension assembly, decompiled with the
/// native BAML decompiler when needed, and built into the programmatic WPF shim control tree which
/// LegacyUiObjectAdapter renders as interactive Avalonia controls.
/// </summary>
internal static class WpfXamlCompatLoader
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly object DataTemplateLock = new();
    private static readonly Dictionary<Type, DataTemplateEntry> DataTemplates = new();

    private sealed record DataTemplateEntry(Assembly ComponentAssembly, XElement Template);

    /// <summary>
    /// Loads classic <c>IExtension.MergedResourceDictionaries</c> (embedded XAML or BAML) and
    /// registers every <c>DataTemplate</c> so classic view-model objects render with their template
    /// when adapted to Avalonia. Unsupported dictionary entries are skipped; malformed/missing
    /// dictionaries are reported as extension warnings instead of silently disappearing.
    /// </summary>
    public static void RegisterMergedResourceDictionaries(ExtensionHost host, object? extension)
    {
        if (extension is not IExtension ext)
            return;
        IEnumerable<string>? paths;
        try { paths = ext.MergedResourceDictionaries; }
        catch (Exception ex)
        {
            host.WriteOutput(string.Format(Localization.T("Classic extension merged resource dictionaries failed: {0}"), ex.Message), ExtensionLogLevel.Warning, "Extensions");
            return;
        }
        if (paths is null)
            return;
        var assembly = extension.GetType().Assembly;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;
            try { LoadMergedResourceDictionary(host, extension, assembly, path); }
            catch (Exception ex)
            {
                host.WriteOutput(string.Format(Localization.T("Classic resource dictionary '{0}' failed: {1}"), path, ex.Message), ExtensionLogLevel.Warning, "Extensions");
            }
        }
    }

    private static void LoadMergedResourceDictionary(ExtensionHost host, object extension, Assembly assembly, string path)
    {
        var bytes = FindResourceBytes(assembly, path);
        if (bytes is null)
        {
            host.WriteOutput(string.Format(Localization.T("Classic resource dictionary '{0}' was not found in '{1}'."), path, assembly.GetName().Name), ExtensionLogLevel.Warning, "Extensions");
            return;
        }
        string xaml;
        if (IsBaml(bytes))
        {
            var result = new BamlDecompilerExtension().DecompileBytes(bytes, null);
            if (!result.Success || string.IsNullOrWhiteSpace(result.Xaml))
            {
                host.WriteOutput(string.Format(Localization.T("Classic resource dictionary BAML '{0}' failed to decompile: {1}"), path, result.Error ?? "empty output"), ExtensionLogLevel.Warning, "Extensions");
                return;
            }
            xaml = result.Xaml;
        }
        else
        {
            xaml = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }
        XDocument document;
        try { document = XDocument.Parse(xaml, LoadOptions.None); }
        catch (Exception ex)
        {
            host.WriteOutput(string.Format(Localization.T("Classic resource dictionary '{0}' is malformed: {1}"), path, ex.Message), ExtensionLogLevel.Warning, "Extensions");
            return;
        }
        var root = document.Root;
        if (root is null || !root.Name.LocalName.Equals("ResourceDictionary", StringComparison.OrdinalIgnoreCase))
        {
            host.WriteOutput(string.Format(Localization.T("Classic resource dictionary '{0}' has an unsupported root element."), path), ExtensionLogLevel.Warning, "Extensions");
            return;
        }
        foreach (var element in root.Elements())
        {
            if (!element.Name.LocalName.Equals("DataTemplate", StringComparison.OrdinalIgnoreCase))
                continue;
            var dataTypeAttr = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataType")?.Value;
            var keyAttr = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
            if (string.IsNullOrWhiteSpace(dataTypeAttr))
                continue;
            var type = ResolveXamlType(dataTypeAttr!, element, extension, assembly);
            if (type is null)
            {
                host.WriteOutput(string.Format(Localization.T("Classic resource dictionary '{0}' DataTemplate type '{1}' could not be resolved."), path, dataTypeAttr), ExtensionLogLevel.Warning, "Extensions");
                continue;
            }
            var template = new XElement(element);
            lock (DataTemplateLock)
                DataTemplates[type] = new DataTemplateEntry(assembly, template);
        }
    }

    private static Type? ResolveXamlType(string text, XElement context, object component, Assembly assembly)
    {
        text = text.Trim();
        if (text.StartsWith("{x:Type", StringComparison.OrdinalIgnoreCase))
        {
            var end = text.IndexOf('}');
            if (end > 2)
                text = text[7..end].Trim();
        }
        if (text.StartsWith("{", StringComparison.Ordinal))
            return null;
        var colon = text.IndexOf(':');
        var prefix = colon > 0 ? text[..colon] : "";
        var localName = colon > 0 ? text[(colon + 1)..] : text;
        var ns = context.GetNamespaceOfPrefix(prefix)?.NamespaceName ?? "";
        if (ns.StartsWith("clr-namespace:", StringComparison.OrdinalIgnoreCase))
        {
            var spec = ns["clr-namespace:".Length..];
            var semi = spec.IndexOf(';');
            var clrNs = semi >= 0 ? spec[..semi] : spec;
            var asmName = "";
            if (semi >= 0)
            {
                foreach (var part in spec[(semi + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = part.IndexOf('=');
                    if (eq > 0 && part[..eq].Trim().Equals("assembly", StringComparison.OrdinalIgnoreCase))
                        asmName = part[(eq + 1)..].Trim();
                }
            }
            var candidates = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => string.IsNullOrEmpty(asmName) || string.Equals(a.GetName().Name, asmName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            candidates.Insert(0, assembly);
            foreach (var asm in candidates.Distinct())
            {
                var type = asm.GetType(string.IsNullOrEmpty(clrNs) ? localName : clrNs + "." + localName, throwOnError: false);
                if (type is not null)
                    return type;
            }
            return null;
        }
        return null;
    }

    public static bool TryInstantiateDataTemplate(object? dataContext, out object? result)
    {
        result = null;
        if (dataContext is null)
            return false;
        Type dataType = dataContext.GetType();
        DataTemplateEntry? entry = null;
        lock (DataTemplateLock)
        {
            if (!DataTemplates.TryGetValue(dataType, out entry))
            {
                foreach (var pair in DataTemplates)
                {
                    if (pair.Key.IsAssignableFrom(dataType))
                    {
                        entry = pair.Value;
                        break;
                    }
                }
            }
        }
        if (entry is null)
            return false;
        var contentElement = entry.Template.Elements().FirstOrDefault();
        if (contentElement is null)
            return false;
        var warnings = new List<string>();
        var loader = new XamlLoader(dataContext, entry.ComponentAssembly, warnings);
        var built = loader.BuildTemplateElement(contentElement);
        if (built is null)
            return false;
        if (built is Wpf.FrameworkElement fe)
            fe.DataContext = dataContext;
        result = built;
        return true;
    }

    public static void Install(ExtensionHost host)
    {
        Wpf.Application.LoadComponentHandler = (component, uri) => LoadComponent(host, component, uri);
        WpfWindow.ShowHandler = window => ShowWindow(host, window);
        WpfWindow.ShowDialogHandler = (window, owner) => ShowDialog(host, window, owner);
        WpfMessageBox.ShowHandler = (text, caption, button, icon, defaultResult) => ShowMessageBox(host, text, caption, button, defaultResult);
        WinForms.CommonDialog.ShowDialogHandler = dialog => ShowWinFormsDialog(host, dialog);
    }

    private static T WaitForDialogTask<T>(Task<T> task)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.RunJobs();
            while (!task.IsCompleted)
            {
                Thread.Sleep(1);
                Dispatcher.UIThread.RunJobs();
            }
        }
        return task.GetAwaiter().GetResult();
    }

    private static WinForms.DialogResult ShowWinFormsDialog(ExtensionHost host, WinForms.CommonDialog dialog)
    {
        try
        {
            if (dialog is WinForms.OpenFileDialog open)
            {
                var title = string.IsNullOrWhiteSpace(open.Title) ? Localization.T("Open") : open.Title;
                string[]? files = null;
                if (host.DialogService is not null)
                    files = WaitForDialogTask(host.DialogService.PickFilesAsync(title));
                else
                {
                    var picked = WaitForDialogTask(host.PickOpenFileAsync(title, open.Filter));
                    if (!string.IsNullOrEmpty(picked))
                        files = new[] { picked };
                }
                if (files is null || files.Length == 0)
                    return WinForms.DialogResult.Cancel;
                open.FileNames = files;
                open.FileName = files[0];
                return WinForms.DialogResult.OK;
            }
            if (dialog is WinForms.SaveFileDialog save)
            {
                var title = string.IsNullOrWhiteSpace(save.Title) ? Localization.T("Save") : save.Title;
                var extension = (save.DefaultExt ?? "").Trim().TrimStart('.');
                var defaultName = string.IsNullOrWhiteSpace(save.FileName)
                    ? "file" + (extension.Length > 0 ? "." + extension : "")
                    : Path.GetFileName(save.FileName);
                var picked = WaitForDialogTask(host.PickSaveFileAsync(title, defaultName, extension));
                if (string.IsNullOrEmpty(picked))
                    return WinForms.DialogResult.Cancel;
                save.FileName = picked;
                save.FileNames = new[] { picked };
                return WinForms.DialogResult.OK;
            }
            if (dialog is WinForms.FolderBrowserDialog folder)
            {
                var title = string.IsNullOrWhiteSpace(folder.Description) ? Localization.T("Open") : folder.Description;
                var picked = host.DialogService is not null
                    ? WaitForDialogTask(host.DialogService.PickFolderAsync(title, string.IsNullOrWhiteSpace(folder.SelectedPath) ? null : folder.SelectedPath))
                    : null;
                if (string.IsNullOrEmpty(picked))
                    return WinForms.DialogResult.Cancel;
                folder.SelectedPath = picked;
                return WinForms.DialogResult.OK;
            }
        }
        catch (Exception ex)
        {
            host.WriteOutput(string.Format(Localization.T("Classic dialog failed: {0}"), ex.Message), ExtensionLogLevel.Warning, "Extensions");
        }
        return WinForms.DialogResult.Cancel;
    }

    private static bool LoadComponent(ExtensionHost host, object component, Uri uri)
    {
        if (component is null || uri is null)
            return false;
        var assembly = component.GetType().Assembly;
        var path = ParseComponentPath(uri);
        if (string.IsNullOrWhiteSpace(path))
        {
            Fail(host, component, $"Classic XAML resource URI '{uri.OriginalString}' is invalid.");
            return false;
        }
        var bytes = FindResourceBytes(assembly, path);
        if (bytes is null)
        {
            Fail(host, component, $"Classic XAML/BAML resource '{path}' was not found in '{assembly.GetName().Name}'.");
            return false;
        }
        string xaml;
        if (IsBaml(bytes))
        {
            BamlDecompileResult result;
            try
            {
                result = new BamlDecompilerExtension().DecompileBytes(bytes, null);
            }
            catch (Exception ex)
            {
                Fail(host, component, $"Classic BAML '{path}' failed to decompile: {ex.Message}");
                return false;
            }
            if (!result.Success || string.IsNullOrWhiteSpace(result.Xaml))
            {
                Fail(host, component, $"Classic BAML '{path}' failed to decompile: {result.Error ?? "empty output"}");
                return false;
            }
            xaml = result.Xaml;
        }
        else
        {
            xaml = Encoding.UTF8.GetString(bytes);
            // Some manifests contain UTF-8 BOM; XDocument handles BOM chars poorly when read as a string.
            xaml = xaml.TrimStart('\uFEFF');
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(xaml, LoadOptions.None);
        }
        catch (Exception ex)
        {
            Fail(host, component, $"Classic XAML '{path}' is malformed: {ex.Message}");
            return false;
        }
        if (document.Root is null)
        {
            Fail(host, component, $"Classic XAML '{path}' has no root element.");
            return false;
        }
        var warnings = new List<string>();
        try
        {
            var loader = new XamlLoader(component, warnings);
            if (!loader.LoadRoot(document.Root))
            {
                foreach (var warning in warnings)
                    host.WriteOutput(warning, ExtensionLogLevel.Warning, "Extensions");
                Fail(host, component, ApplicationLoadError(component) ?? $"Classic XAML '{path}' could not be loaded.");
                return false;
            }
        }
        catch (Exception ex)
        {
            Fail(host, component, $"Classic XAML '{path}' failed: {ex.Message}");
            foreach (var warning in warnings)
                host.WriteOutput(warning, ExtensionLogLevel.Warning, "Extensions");
            return false;
        }
        foreach (var warning in warnings)
            host.WriteOutput(warning, ExtensionLogLevel.Warning, "Extensions");
        return true;
    }

    private static string? ApplicationLoadError(object component) => Wpf.Application.LastLoadComponentError;

    private static void Fail(ExtensionHost host, object component, string message)
    {
        Wpf.Application.LastLoadComponentError = message;
        if (component is Wpf.FrameworkElement element)
            element.Tag = "load-error:" + message;
        host.WriteOutput(message, ExtensionLogLevel.Warning, "Extensions");
    }

    private static string ParseComponentPath(Uri uri)
    {
        var raw = uri.OriginalString ?? "";
        if (raw.StartsWith("pack://application:,,,", StringComparison.OrdinalIgnoreCase))
            raw = raw["pack://application:,,,".Length..];
        var marker = raw.IndexOf(";component/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
            raw = raw[(marker + ";component/".Length)..];
        raw = raw.TrimStart('/').Replace('\\', '/');
        var q = raw.IndexOf('?');
        if (q >= 0)
            raw = raw[..q];
        return raw;
    }

    private static bool IsBaml(byte[] bytes)
    {
        if (bytes.Length >= 16 && bytes[0] == 0x0C && bytes[1] == 0 && bytes[2] == 0 && bytes[3] == 0)
        {
            var sig = Encoding.Unicode.GetString(bytes, 4, 12);
            if (sig == "MSBAML")
                return true;
        }
        return bytes.Length >= 6 && bytes[0] == (byte)'M' && bytes[1] == (byte)'S' && bytes[2] == (byte)'B' &&
               bytes[3] == (byte)'A' && bytes[4] == (byte)'M' && bytes[5] == (byte)'L';
    }

    private static byte[]? FindResourceBytes(Assembly assembly, string componentPath)
    {
        var key = componentPath.Replace('\\', '/').TrimStart('/');
        var bamlKey = key.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
            ? key[..^5] + ".baml"
            : key;
        var candidates = new List<string>();
        foreach (var k in new[] { key, bamlKey })
        {
            var normalized = k.Replace('\\', '/').TrimStart('/');
            candidates.Add(normalized);
            candidates.Add(normalized.ToLowerInvariant());
            candidates.Add(normalized.Replace('/', '.'));
            candidates.Add(normalized.Replace('/', '.').ToLowerInvariant());
        }

        var names = assembly.GetManifestResourceNames();
        // Direct embedded .baml/.xaml resource.
        foreach (var resourceName in names)
        {
            var normalizedName = resourceName.Replace('\\', '/');
            if (!candidates.Any(c => normalizedName.Equals(c, StringComparison.OrdinalIgnoreCase) ||
                                     normalizedName.EndsWith("/" + c, StringComparison.OrdinalIgnoreCase) ||
                                     normalizedName.EndsWith("." + c.Replace('/', '.'), StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream is null)
                    continue;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                if (ms.Length > 0)
                    return ms.ToArray();
            }
            catch { }
        }

        // WPF compiled resources bundle: <Assembly>.g.resources with keys like path/file.baml.
        var entryKey = bamlKey.ToLowerInvariant();
        var leafKey = Path.GetFileName(entryKey);
        foreach (var resourceName in names)
        {
            if (!resourceName.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase) &&
                !resourceName.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream is null)
                    continue;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var data = ms.ToArray();
                using var readerStream = new MemoryStream(data, writable: false);
                using var reader = new ResourceReader(readerStream);
                var keys = new List<string>();
                var enumerator = reader.GetEnumerator();
                while (enumerator.MoveNext())
                {
                    if (enumerator is IDictionaryEnumerator dict && dict.Key is string k)
                        keys.Add(k);
                }
                var match = keys.FirstOrDefault(k => string.Equals(k, entryKey, StringComparison.OrdinalIgnoreCase))
                    ?? keys.FirstOrDefault(k => k.EndsWith("/" + entryKey, StringComparison.OrdinalIgnoreCase))
                    ?? keys.FirstOrDefault(k => string.Equals(Path.GetFileName(k), leafKey, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                    continue;
                reader.GetResourceData(match, out var resourceType, out var raw);
                if (resourceType is "ResourceTypeCode.Stream" or "ResourceTypeCode.ByteArray")
                {
                    if (raw.Length >= 4)
                    {
                        var length = BitConverter.ToInt32(raw, 0);
                        if (length >= 0 && length == raw.Length - 4)
                        {
                            var result = new byte[length];
                            Buffer.BlockCopy(raw, 4, result, 0, length);
                            return result;
                        }
                    }
                }
                if (raw.Length > 0)
                    return raw;
            }
            catch { }
        }
        return null;
    }

    private static void ShowWindow(ExtensionHost host, WpfWindow window)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowWindow(host, window));
            return;
        }
        try
        {
            var avWindow = CreateAvaloniaWindow(host, window);
            WireWindowSync(window, avWindow);
            avWindow.Show();
        }
        catch (Exception ex)
        {
            host.WriteOutput(string.Format(Localization.T("Classic window '{0}' failed to show: {1}"), window.Title ?? "", ex.Message), ExtensionLogLevel.Warning, "Extensions");
        }
    }

    private static bool? ShowDialog(ExtensionHost host, WpfWindow window, WpfWindow? owner)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.Invoke(() => ShowDialog(host, window, owner));
        try
        {
            var avWindow = CreateAvaloniaWindow(host, window);
            WireWindowSync(window, avWindow);
            var headless = AppDomain.CurrentDomain.GetAssemblies()
                .Any(a => string.Equals(a.GetName().Name, "Avalonia.Headless", StringComparison.OrdinalIgnoreCase));
            avWindow.Show();
            if (!headless)
            {
                // Pump the dispatcher until the classic dialog closes, mirroring WPF's modal loop.
                while (avWindow.IsVisible)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (avWindow.IsVisible)
                        Thread.Sleep(5);
                }
            }
            return window.DialogResult as bool?;
        }
        catch (Exception ex)
        {
            host.WriteOutput(string.Format(Localization.T("Classic dialog '{0}' failed to show: {1}"), window.Title ?? "", ex.Message), ExtensionLogLevel.Warning, "Extensions");
            return null;
        }
    }

    private static Avalonia.Controls.Window CreateAvaloniaWindow(ExtensionHost host, WpfWindow window)
    {
        var adapter = new LegacyUiObjectAdapter(host);
        var content = window.Content is not null ? adapter.CreateControl(window.Content, window.Title) : adapter.CreateControl(window, window.Title);
        var avWindow = new Avalonia.Controls.Window
        {
            Title = string.IsNullOrWhiteSpace(window.Title) ? Localization.T("dnSpy Next") : window.Title!,
            Width = window.Width > 0 && double.IsFinite(window.Width) ? window.Width : 560,
            Height = window.Height > 0 && double.IsFinite(window.Height) ? window.Height : 420,
            MinWidth = window.MinWidth > 0 && double.IsFinite(window.MinWidth) ? window.MinWidth : 0,
            MinHeight = window.MinHeight > 0 && double.IsFinite(window.MinHeight) ? window.MinHeight : 0,
            Content = content,
        };
        var avOwner = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (avOwner is not null && avOwner.IsVisible)
            avWindow.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        return avWindow;
    }

    private static void WireWindowSync(WpfWindow window, Avalonia.Controls.Window avWindow)
    {
        var syncing = false;
        window.ClosingHandler = _ =>
        {
            if (syncing) return;
            syncing = true;
            try { if (avWindow.IsVisible) avWindow.Close(); }
            finally { syncing = false; }
        };
        avWindow.Closing += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try { if (window.IsVisible) window.Close(); }
            finally { syncing = false; }
        };
        avWindow.Closed += (_, _) =>
        {
            if (window.IsVisible)
                window.Close();
        };
    }

    private static WpfMessageBoxResult ShowMessageBox(ExtensionHost host, string text, string? caption, WpfMessageBoxButton button, WpfMessageBoxResult defaultResult)
    {
        var buttons = MsgBoxButton.OK;
        if (button == WpfMessageBoxButton.OKCancel) buttons = MsgBoxButton.OK | MsgBoxButton.Cancel;
        else if (button == WpfMessageBoxButton.YesNo) buttons = MsgBoxButton.Yes | MsgBoxButton.No;
        else if (button == WpfMessageBoxButton.YesNoCancel) buttons = MsgBoxButton.Yes | MsgBoxButton.No | MsgBoxButton.Cancel;
        try
        {
            var task = host.ShowMessageBoxAsync(string.IsNullOrWhiteSpace(caption) ? Localization.T("dnSpy Next") : caption!, text ?? "", buttons);
            MsgBoxButton chosen;
            if (task.IsCompleted)
                chosen = task.GetAwaiter().GetResult();
            else if (Dispatcher.UIThread.CheckAccess())
            {
                while (!task.IsCompleted)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (!task.IsCompleted)
                        Thread.Sleep(1);
                }
                chosen = task.GetAwaiter().GetResult();
            }
            else
                chosen = task.GetAwaiter().GetResult();
            if (chosen.HasFlag(MsgBoxButton.Yes)) return WpfMessageBoxResult.Yes;
            if (chosen.HasFlag(MsgBoxButton.No)) return WpfMessageBoxResult.No;
            if (chosen.HasFlag(MsgBoxButton.Cancel)) return WpfMessageBoxResult.Cancel;
            return WpfMessageBoxResult.OK;
        }
        catch (Exception ex)
        {
            host.WriteOutput(string.Format(Localization.T("Classic MessageBox failed: {0}"), ex.Message), ExtensionLogLevel.Warning, "Extensions");
            if (defaultResult != WpfMessageBoxResult.None)
                return defaultResult;
            return (button == WpfMessageBoxButton.YesNo) ? WpfMessageBoxResult.Yes : WpfMessageBoxResult.OK;
        }
    }

    private sealed class XamlLoader
    {
        private readonly object _component;
        private readonly Assembly _assembly;
        private readonly List<string> _warnings;

        public XamlLoader(object component, List<string> warnings) : this(component, component.GetType().Assembly, warnings)
        {
        }

        public XamlLoader(object component, Assembly assembly, List<string> warnings)
        {
            _component = component;
            _assembly = assembly;
            _warnings = warnings;
        }

        public object? BuildTemplateElement(XElement element) => BuildElement(element);

        public bool LoadRoot(XElement root)
        {
            if (IsCompatibleRoot(root))
            {
                if (_component is Wpf.FrameworkElement fe)
                    ApplyAttributes(root, _component, fe);
                ApplyChildren(root, _component);
                return true;
            }
            var built = BuildElement(root);
            if (built is null)
                return false;
            if (_component is WpfControls.ContentControl cc)
            {
                cc.Content = built;
                return true;
            }
            return false;
        }

        private bool IsCompatibleRoot(XElement root)
        {
            if (_component is not Wpf.FrameworkElement component)
                return false;
            var local = root.Name.LocalName;
            for (var type = component.GetType(); type is not null && type != typeof(object); type = type.BaseType)
            {
                if (string.Equals(type.Name, local, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            var resolved = ResolveElementType(root, out _);
            return resolved is not null && resolved.IsInstanceOfType(component);
        }

        private object? BuildElement(XElement element)
        {
            var type = ResolveElementType(element, out var customTypeName);
            if (type is null)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML element '{0}' is not supported by the WPF shim; rendering a visible placeholder."), element.Name.LocalName));
                return new WpfControls.TextBlock { Text = string.Format(Localization.T("(unsupported classic XAML element: {0})"), element.Name.LocalName), Foreground = new WpfMedia.SolidColorBrush(WpfMedia.Color.FromRgb(180, 60, 60)) };
            }
            object instance;
            try
            {
                instance = Activator.CreateInstance(type, nonPublic: true)!;
            }
            catch (Exception ex)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML element '{0}' failed to construct: {1}"), element.Name.LocalName, ex.Message));
                return new WpfControls.TextBlock { Text = string.Format(Localization.T("(classic XAML element failed: {0})"), element.Name.LocalName), Foreground = new WpfMedia.SolidColorBrush(WpfMedia.Color.FromRgb(180, 60, 60)) };
            }
            if (instance is Wpf.FrameworkElement fe)
                ApplyAttributes(element, instance, fe);
            else
                ApplyAttributes(element, instance, null);
            ApplyChildren(element, instance);
            return instance;
        }

        private Type? ResolveElementType(XElement element, out string? customTypeName)
        {
            customTypeName = null;
            var local = element.Name.LocalName;
            var ns = element.Name.NamespaceName;
            if (ns.StartsWith("clr-namespace:", StringComparison.OrdinalIgnoreCase))
            {
                var spec = ns["clr-namespace:".Length..];
                var semi = spec.IndexOf(';');
                var clrNs = semi >= 0 ? spec[..semi] : spec;
                var asmName = "";
                if (semi >= 0)
                {
                    foreach (var part in spec[(semi + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var eq = part.IndexOf('=');
                        if (eq > 0 && part[..eq].Trim().Equals("assembly", StringComparison.OrdinalIgnoreCase))
                            asmName = part[(eq + 1)..].Trim();
                    }
                }
                var candidates = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => string.IsNullOrEmpty(asmName) || string.Equals(a.GetName().Name, asmName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                // Prefer the component assembly (classic extension types).
                candidates.Insert(0, ComponentAssembly);
                foreach (var asm in candidates.Where(a => a is not null).Distinct())
                {
                    var typeName = string.IsNullOrEmpty(clrNs) ? local : clrNs + "." + local;
                    var t = asm.GetType(typeName, throwOnError: false, ignoreCase: false);
                    if (t is not null)
                    {
                        customTypeName = typeName;
                        return t;
                    }
                }
                return null;
            }
            if (local == "ComboBoxItem") return typeof(WpfControls.ComboBoxItem);
            if (local == "ListBoxItem") return typeof(WpfControls.ListBoxItem);
            foreach (var nsName in new[] { "System.Windows.Controls", "System.Windows" })
            {
                var t = typeof(Wpf.UIElement).Assembly.GetType(nsName + "." + local);
                if (t is not null)
                    return t;
            }
            return null;
        }

        private Assembly ComponentAssembly => _assembly;

        private void ApplyAttributes(XElement element, object target, Wpf.FrameworkElement? framework)
        {
            {
                foreach (var attr in element.Attributes())
                {
                    if (attr.IsNamespaceDeclaration)
                        continue;
                    var ns = attr.Name.NamespaceName;
                    var local = attr.Name.LocalName;
                    var value = attr.Value ?? "";
                    if (ns == XamlNamespace && local is "Class" or "Key" or "Uid")
                        continue;
                    if (local == "Name" && (ns == XamlNamespace || target is Wpf.FrameworkElement))
                    {
                        SetName(target, value);
                        continue;
                    }
                    if (local.Contains('.', StringComparison.Ordinal))
                    {
                        ApplyAttachedProperty(target, local, value);
                        continue;
                    }
                    if (value.StartsWith("{Binding", StringComparison.OrdinalIgnoreCase) ||
                        value.StartsWith("{CompiledBinding", StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyBinding(target, local, value);
                        continue;
                    }
                    if (value.StartsWith("{StaticResource", StringComparison.OrdinalIgnoreCase) ||
                        value.StartsWith("{DynamicResource", StringComparison.OrdinalIgnoreCase) ||
                        value.StartsWith("{x:Static", StringComparison.OrdinalIgnoreCase) ||
                        value.StartsWith("{RelativeSource", StringComparison.OrdinalIgnoreCase))
                    {
                        _warnings.Add(string.Format(Localization.T("Classic XAML attribute '{0}' uses unsupported markup extension '{1}'."), local, value));
                        continue;
                    }
                    if (IsEventAttribute(target, local))
                    {
                        WireEvent(target, local, value);
                        continue;
                    }
                    TrySetProperty(target, local, value);
                }
            }
        }

        private void ApplyAttachedProperty(object target, string qualifiedName, string value)
        {
            var dot = qualifiedName.LastIndexOf('.');
            if (dot <= 0 || dot >= qualifiedName.Length - 1)
                return;
            var owner = qualifiedName[..dot];
            var prop = qualifiedName[(dot + 1)..];
            if (!(target is Wpf.UIElement ui))
                return;
            if (owner.Equals("Grid", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    return;
                switch (prop.ToLowerInvariant())
                {
                    case "row": WpfControls.Grid.SetRow(ui, n); break;
                    case "column": WpfControls.Grid.SetColumn(ui, n); break;
                    case "rowspan": WpfControls.Grid.SetRowSpan(ui, Math.Max(1, n)); break;
                    case "columnspan": WpfControls.Grid.SetColumnSpan(ui, Math.Max(1, n)); break;
                }
            }
            else if (owner.Equals("Canvas", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    return;
                if (prop.Equals("Left", StringComparison.OrdinalIgnoreCase))
                    WpfControls.Canvas.SetLeft(ui, d);
                else if (prop.Equals("Top", StringComparison.OrdinalIgnoreCase))
                    WpfControls.Canvas.SetTop(ui, d);
            }
            // mvvm:InitDataTemplateAP and ToolTip.ServiceEnabled etc. are intentionally optional.
        }

        private void SetName(object target, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            if (target is Wpf.FrameworkElement fe)
                fe.Name = name;
            if (_component is Wpf.FrameworkElement root)
            {
                root.NamedElements[name] = target;
                var field = FindField(_component.GetType(), name);
                if (field is not null && field.FieldType.IsInstanceOfType(target))
                {
                    try { field.SetValue(_component, target); } catch { }
                }
            }
        }

        private static FieldInfo? FindField(Type type, string name)
        {
            for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
            {
                var field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field is not null)
                    return field;
            }
            return null;
        }

        private static void ApplyBinding(object target, string propertyName, string markup)
        {
            if (target is not Wpf.UIElement ui)
                return;
            var inner = markup.Trim();
            if (inner.StartsWith("{") && inner.EndsWith("}"))
                inner = inner[1..^1].Trim();
            if (inner.StartsWith("Binding", StringComparison.OrdinalIgnoreCase))
                inner = inner["Binding".Length..].Trim();
            var path = "";
            var mode = System.Windows.Data.BindingMode.Default;
            string? elementName = null;
            foreach (var part in SplitTopLevel(inner, ','))
            {
                var token = part.Trim();
                if (token.Length == 0)
                    continue;
                var eq = token.IndexOf('=');
                if (eq < 0)
                {
                    if (path.Length == 0)
                        path = token;
                    continue;
                }
                var key = token[..eq].Trim();
                var val = token[(eq + 1)..].Trim().Trim('\'', '"');
                if (key.Equals("Path", StringComparison.OrdinalIgnoreCase))
                    path = val;
                else if (key.Equals("Mode", StringComparison.OrdinalIgnoreCase))
                    Enum.TryParse<System.Windows.Data.BindingMode>(val, ignoreCase: true, out mode);
                else if (key.Equals("ElementName", StringComparison.OrdinalIgnoreCase))
                    elementName = val;
            }
            ui.DataBindingTargetProperty = propertyName;
            if (!string.IsNullOrEmpty(path))
                ui.DataBindingPath = path;
            if (!string.IsNullOrWhiteSpace(elementName))
                ui.DataBindingElementName = elementName;
            if (mode != System.Windows.Data.BindingMode.Default)
                ui.DataBindingMode = mode;
        }

        private static IEnumerable<string> SplitTopLevel(string text, char separator)
        {
            var sb = new StringBuilder();
            var depth = 0;
            var quote = '\0';
            foreach (var c in text)
            {
                if (quote != '\0')
                {
                    sb.Append(c);
                    if (c == quote)
                        quote = '\0';
                    continue;
                }
                if (c is '\'' or '"')
                {
                    quote = c;
                    sb.Append(c);
                    continue;
                }
                if (c == '{') depth++;
                else if (c == '}') depth--;
                if (c == separator && depth == 0)
                {
                    yield return sb.ToString();
                    sb.Clear();
                }
                else
                    sb.Append(c);
            }
            yield return sb.ToString();
        }

        private static bool IsEventAttribute(object target, string name)
        {
            if (target is null)
                return false;
            return target.GetType().GetEvent(name, BindingFlags.Public | BindingFlags.Instance) is not null;
        }

        private void WireEvent(object target, string eventName, string handlerName)
        {
            if (string.IsNullOrWhiteSpace(handlerName) || handlerName.StartsWith("{", StringComparison.Ordinal))
                return;
            var method = FindMethod(_component.GetType(), handlerName);
            if (method is null)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML event handler '{0}' for '{1}' was not found on '{2}'."), handlerName, eventName, _component.GetType().FullName));
                return;
            }
            var evt = target.GetType().GetEvent(eventName, BindingFlags.Public | BindingFlags.Instance);
            if (evt is null)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML event '{0}' is not supported by the WPF shim."), eventName));
                return;
            }
            try
            {
                var eventType = evt.EventHandlerType ?? typeof(EventHandler);
                Delegate? handler = null;
                if (eventType == typeof(Wpf.RoutedEventHandler))
                    handler = new Wpf.RoutedEventHandler((s, e) => InvokeHandler(method, s, e));
                else if (eventType == typeof(EventHandler))
                    handler = new EventHandler((s, e) => InvokeHandler(method, s, e));
                else if (eventType == typeof(WpfControls.TextChangedEventHandler))
                    handler = new WpfControls.TextChangedEventHandler((s, e) => InvokeHandler(method, s, e));
                else if (eventType == typeof(WpfControls.SelectionChangedEventHandler))
                    handler = new WpfControls.SelectionChangedEventHandler((s, e) => InvokeHandler(method, s, e));
                else
                    handler = Delegate.CreateDelegate(eventType, _component, method, throwOnBindFailure: false);
                if (handler is not null)
                    evt.AddEventHandler(target, handler);
                else
                    _warnings.Add(string.Format(Localization.T("Classic XAML event '{0}' signature is unsupported (handler '{1}')."), eventName, handlerName));
            }
            catch (Exception ex)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML event '{0}' failed to bind to '{1}': {2}"), eventName, handlerName, ex.Message));
            }
        }

        private static MethodInfo? FindMethod(Type type, string name)
        {
            for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
            {
                var method = t.GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (method is not null)
                    return method;
            }
            return null;
        }

        private void InvokeHandler(MethodInfo method, object? sender, EventArgs? args)
        {
            try
            {
                var parameters = method.GetParameters();
                if (parameters.Length == 0)
                    method.Invoke(method.IsStatic ? null : _component, Array.Empty<object?>());
                else if (parameters.Length == 1)
                    method.Invoke(method.IsStatic ? null : _component, new object?[] { sender });
                else
                {
                    object? arg = args;
                    if (arg is not null && !parameters[1].ParameterType.IsInstanceOfType(arg))
                        arg = parameters[1].ParameterType.IsValueType ? Activator.CreateInstance(parameters[1].ParameterType) : null;
                    method.Invoke(method.IsStatic ? null : _component, new object?[] { sender, arg });
                }
            }
            catch (Exception ex)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML handler '{0}' failed: {1}"), method.Name, ex.InnerException?.Message ?? ex.Message));
            }
        }

        private void ApplyChildren(XElement element, object target)
        {
            foreach (var node in element.Nodes())
            {
                if (node is XText textNode)
                {
                    var text = textNode.Value;
                    if (string.IsNullOrWhiteSpace(text))
                        continue;
                    text = text.Trim();
                    if (target is WpfControls.TextBlock tb)
                        tb.Text = string.IsNullOrEmpty(tb.Text) ? text : tb.Text + text;
                    else if (target is WpfControls.ItemsControl items)
                        items.Items.Add(text);
                    else if (target is WpfControls.ContentControl cc && cc.Content is null && string.IsNullOrEmpty(cc.GetType().GetProperty("Header")?.GetValue(cc)?.ToString()))
                        cc.Content = text;
                    continue;
                }
                if (node is not XElement child)
                    continue;
                var childName = child.Name.LocalName;
                if (childName.Contains('.', StringComparison.Ordinal))
                {
                    ApplyPropertyElement(target, child);
                    continue;
                }
                var built = BuildElement(child);
                if (built is null)
                    continue;
                AttachChild(target, built, childName);
            }
        }

        private void AttachChild(object target, object child, string childElementName)
        {
            if (target is WpfControls.Panel panel)
            {
                if (child is Wpf.UIElement ui)
                    panel.Children.Add(ui);
                return;
            }
            if (target is WpfControls.ItemsControl items)
            {
                if ((target is WpfControls.ComboBox || target is WpfControls.ListBox) && child is WpfControls.ContentControl itemContent &&
                    childElementName is "ComboBoxItem" or "ListBoxItem")
                    items.Items.Add(itemContent.Content ?? child);
                else
                    items.Items.Add(child);
                return;
            }
            if (target is WpfControls.ContentControl contentControl)
            {
                if (contentControl.Content is null)
                    contentControl.Content = child;
                else
                {
                    var host = new WpfControls.StackPanel();
                    if (contentControl.Content is Wpf.UIElement existing)
                        host.Children.Add(existing);
                    if (child is Wpf.UIElement added)
                        host.Children.Add(added);
                    contentControl.Content = host;
                }
                return;
            }
            if (target is WpfControls.TextBlock textBlock && child is WpfControls.TextBlock inlineBlock)
            {
                textBlock.Text = (textBlock.Text ?? "") + (inlineBlock.Text ?? "");
            }
        }

        private void ApplyPropertyElement(object target, XElement propertyElement)
        {
            var name = propertyElement.Name.LocalName;
            var dot = name.LastIndexOf('.');
            if (dot <= 0 || dot >= name.Length - 1)
                return;
            var owner = name[..dot];
            var prop = name[(dot + 1)..];
            if (prop.Equals("Resources", StringComparison.OrdinalIgnoreCase))
            {
                // Resource dictionaries/styles are not interpreted by the shim, but values that use
                // them are reported when encountered by attribute markup handling.
                return;
            }
            if (prop.Equals("RowDefinitions", StringComparison.OrdinalIgnoreCase) && target is WpfControls.Grid grid)
            {
                foreach (var def in propertyElement.Elements())
                {
                    var height = def.Attribute("Height")?.Value ?? "1";
                    grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = ParseGridLength(height) });
                }
                return;
            }
            if (prop.Equals("ColumnDefinitions", StringComparison.OrdinalIgnoreCase) && target is WpfControls.Grid grid2)
            {
                foreach (var def in propertyElement.Elements())
                {
                    var width = def.Attribute("Width")?.Value ?? "1";
                    grid2.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = ParseGridLength(width) });
                }
                return;
            }
            if (prop.Equals("Children", StringComparison.OrdinalIgnoreCase) && target is WpfControls.Panel panel)
            {
                foreach (var child in propertyElement.Elements())
                {
                    var built = BuildElement(child);
                    if (built is Wpf.UIElement ui)
                        panel.Children.Add(ui);
                }
                return;
            }
            if (prop.Equals("Items", StringComparison.OrdinalIgnoreCase) && target is WpfControls.ItemsControl items)
            {
                foreach (var child in propertyElement.Elements())
                {
                    var built = BuildElement(child);
                    if (built is not null)
                        AttachChild(target, built, child.Name.LocalName);
                }
                foreach (var text in propertyElement.Nodes().OfType<XText>().Select(t => t.Value.Trim()).Where(t => t.Length > 0))
                    items.Items.Add(text);
                return;
            }
            var firstElement = propertyElement.Elements().FirstOrDefault();
            if (firstElement is not null)
            {
                var built = BuildElement(firstElement);
                if (built is not null)
                    SetPropertyValue(target, prop, built);
                return;
            }
            var textValue = propertyElement.Value;
            if (!string.IsNullOrWhiteSpace(textValue))
                TrySetProperty(target, prop, textValue.Trim());
        }

        private static Wpf.GridLength ParseGridLength(string text)
        {
            text = text.Trim();
            if (text.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                return Wpf.GridLength.Auto;
            if (text.EndsWith("*", StringComparison.Ordinal))
            {
                var starText = text[..^1];
                var starValue = double.TryParse(starText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedStar) ? parsedStar : 1;
                return new Wpf.GridLength(starValue, Wpf.GridUnitType.Star);
            }
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? new Wpf.GridLength(value, Wpf.GridUnitType.Pixel)
                : new Wpf.GridLength(1, Wpf.GridUnitType.Star);
        }

        private void TrySetProperty(object target, string name, string rawValue, bool reportMissing = true)
        {
            if (target is Wpf.FrameworkElement fe && name.Equals("DataContext", StringComparison.OrdinalIgnoreCase))
            {
                if (!rawValue.StartsWith("{", StringComparison.Ordinal))
                    fe.DataContext = rawValue;
                return;
            }
            var prop = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is null || !prop.CanWrite)
            {
                if (reportMissing)
                    _warnings.Add(string.Format(Localization.T("Classic XAML property '{0}' on '{1}' is not supported by the WPF shim."), name, target.GetType().Name));
                return;
            }
            if (!TryConvertValue(prop.PropertyType, rawValue, out var value))
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML property '{0}' value '{1}' could not be converted to {2}."), name, rawValue, prop.PropertyType.Name));
                return;
            }
            try { prop.SetValue(target, value); }
            catch (Exception ex)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML property '{0}' failed: {1}"), name, ex.Message));
            }
        }

        private void SetPropertyValue(object target, string name, object? value)
        {
            var prop = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is null || !prop.CanWrite)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML property element '{0}' on '{1}' is not supported."), name, target.GetType().Name));
                return;
            }
            try
            {
                if (value is not null && !prop.PropertyType.IsInstanceOfType(value))
                {
                    if (!TryConvertValue(prop.PropertyType, value.ToString() ?? "", out var converted))
                        return;
                    value = converted;
                }
                prop.SetValue(target, value);
            }
            catch (Exception ex)
            {
                _warnings.Add(string.Format(Localization.T("Classic XAML property element '{0}' failed: {1}"), name, ex.Message));
            }
        }

        private static bool TryConvertValue(Type type, string raw, out object? value)
        {
            value = null;
            raw = raw.Trim();
            var target = Nullable.GetUnderlyingType(type) ?? type;
            if (target == typeof(string)) { value = raw; return true; }
            if (target == typeof(object)) { value = raw; return true; }
            if (target == typeof(bool))
            {
                if (raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1") { value = true; return true; }
                if (raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw == "0") { value = false; return true; }
                return false;
            }
            if (target.IsEnum)
            {
                try { value = Enum.Parse(target, raw, ignoreCase: true); return true; } catch { return false; }
            }
            if (target == typeof(double))
            {
                if (raw.Equals("Auto", StringComparison.OrdinalIgnoreCase)) { value = double.NaN; return true; }
                if (raw.Equals("Infinity", StringComparison.OrdinalIgnoreCase)) { value = double.PositiveInfinity; return true; }
                if (raw.Equals("NaN", StringComparison.OrdinalIgnoreCase)) { value = double.NaN; return true; }
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) { value = d; return true; }
                return false;
            }
            if (target == typeof(int) || target == typeof(long) || target == typeof(float) || target == typeof(decimal))
            {
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return false;
                value = target == typeof(int) ? (int)d : target == typeof(long) ? (long)d : target == typeof(float) ? (float)d : (decimal)d;
                return true;
            }
            if (target == typeof(Wpf.Thickness))
            {
                var parts = raw.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 1 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var uniform))
                { value = new Wpf.Thickness(uniform); return true; }
                if (parts.Length == 4 && parts.All(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                {
                    var nums = parts.Select(p => double.Parse(p, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                    value = new Wpf.Thickness(nums[0], nums[1], nums[2], nums[3]);
                    return true;
                }
                return false;
            }
            if (target == typeof(Wpf.FontWeight))
            {
                if (raw.Equals("Normal", StringComparison.OrdinalIgnoreCase)) { value = Wpf.FontWeight.Normal; return true; }
                if (raw.Equals("Bold", StringComparison.OrdinalIgnoreCase)) { value = Wpf.FontWeight.Bold; return true; }
                if (raw.Equals("SemiBold", StringComparison.OrdinalIgnoreCase)) { value = Wpf.FontWeight.SemiBold; return true; }
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var weight)) { value = new Wpf.FontWeight(weight); return true; }
                return false;
            }
            if (target == typeof(WpfMedia.FontFamily))
            {
                value = new WpfMedia.FontFamily(raw);
                return true;
            }
            if (target == typeof(Wpf.GridLength))
            {
                value = ParseGridLength(raw);
                return true;
            }
            if (target == typeof(WpfMedia.Brush) || target == typeof(WpfMedia.SolidColorBrush))
            {
                if (TryParseColor(raw, out var color))
                {
                    value = new WpfMedia.SolidColorBrush(color);
                    return true;
                }
                return false;
            }
            if (target == typeof(WpfMedia.Color))
            {
                if (TryParseColor(raw, out var color)) { value = color; return true; }
                return false;
            }
            // Fallback via TypeConverter for remaining primitives/enums.
            try
            {
                var converter = TypeDescriptor.GetConverter(target);
                if (converter.CanConvertFrom(typeof(string)))
                {
                    value = converter.ConvertFromInvariantString(raw);
                    return value is not null;
                }
            }
            catch { }
            return false;
        }

        private static bool TryParseColor(string raw, out WpfMedia.Color color)
        {
            color = WpfMedia.Colors.Black;
            raw = raw.Trim();
            if (raw.Length == 0)
                return false;
            if (raw.StartsWith("#", StringComparison.Ordinal))
            {
                var hex = raw[1..];
                try
                {
                    if (hex.Length == 3)
                    {
                        byte r = Convert.ToByte(new string(hex[0], 2), 16);
                        byte g = Convert.ToByte(new string(hex[1], 2), 16);
                        byte b = Convert.ToByte(new string(hex[2], 2), 16);
                        color = WpfMedia.Color.FromRgb(r, g, b);
                        return true;
                    }
                    if (hex.Length == 6)
                    {
                        var v = Convert.ToUInt32(hex, 16);
                        color = WpfMedia.Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
                        return true;
                    }
                    if (hex.Length == 8)
                    {
                        var v = Convert.ToUInt32(hex, 16);
                        color = WpfMedia.Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                        return true;
                    }
                }
                catch { return false; }
            }
            var property = typeof(WpfMedia.Colors).GetProperty(raw, BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase);
            if (property?.GetValue(null) is WpfMedia.Color named)
            {
                color = named;
                return true;
            }
            return false;
        }
    }
}
