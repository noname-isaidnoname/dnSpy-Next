using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.W32Resources;

namespace DnSpy.App.ViewModels;

/// <summary>Editable nullable numeric field with live parsing/validation (T is a nullable value type).</summary>
public sealed class NumericFieldViewModel<T> : ObservableObject
{
    private readonly Func<string, (T Value, string? Error)> _parser;
    private readonly Action _onChanged;
    private string _text = string.Empty;
    private T _value;
    private string? _error;

    public NumericFieldViewModel(
        Func<string, (T Value, string? Error)> parser,
        Action onChanged,
        T initialValue = default!)
    {
        _parser = parser;
        _onChanged = onChanged;
        _value = initialValue;
        _text = initialValue is null ? string.Empty : Convert.ToString(initialValue, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public string StringValue
    {
        get => _text;
        set
        {
            var next = value ?? string.Empty;
            if (_text == next)
                return;
            _text = next;
            var result = _parser(next);
            _value = result.Value;
            _error = result.Error;
            OnPropertyChanged(nameof(StringValue));
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(ErrorMessage));
            _onChanged();
        }
    }

    public T Value => _value;
    public bool HasError => !string.IsNullOrEmpty(_error);
    public string? ErrorMessage => _error;

    public void SetValue(T value)
    {
        _value = value;
        _text = value is null ? string.Empty : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        _error = null;
        OnPropertyChanged(nameof(StringValue));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorMessage));
    }
}

public static class NumericFieldParsers
{
    private static (ulong? Value, string? Error) ParseUnsigned(string? text, ulong max)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (null, null);
        var trimmed = text.Trim();
        ulong value;
        bool ok;
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            ok = ulong.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        else
            ok = ulong.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        if (!ok)
            return (null, Localization.T("Invalid value"));
        if (value > max)
            return (null, Localization.T("Value out of range"));
        return (value, null);
    }

    public static Func<string, (byte? Value, string? Error)> Byte() => text =>
    {
        var (value, error) = ParseUnsigned(text, byte.MaxValue);
        return (value.HasValue ? (byte?)(byte)value.Value : null, error);
    };

    public static Func<string, (ushort? Value, string? Error)> UInt16() => text =>
    {
        var (value, error) = ParseUnsigned(text, ushort.MaxValue);
        return (value.HasValue ? (ushort?)(ushort)value.Value : null, error);
    };

    public static Func<string, (uint? Value, string? Error)> UInt32() => text =>
    {
        var (value, error) = ParseUnsigned(text, uint.MaxValue);
        return (value.HasValue ? (uint?)(uint)value.Value : null, error);
    };

    public static Func<string, (ulong? Value, string? Error)> UInt64() => text =>
        ParseUnsigned(text, ulong.MaxValue);
}

/// <summary>View model for the baseline Save Module / writer options dialog.</summary>
public sealed class SaveModuleViewModel : ObservableObject
{
    private readonly LoadedAssembly _assembly;
    private readonly ModuleDef _module;
    private readonly IFileDialogService? _dialogs;
    private readonly ModuleSaveOptions _model;
    private string _fileName;
    private string _originalFileName;
    private bool _createBackup;
    private string? _operationError;
    private ModuleDefMD? _pickedWin32Module;

    public SaveModuleViewModel(LoadedAssembly assembly, IFileDialogService? dialogs = null)
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        _module = assembly.Module;
        _dialogs = dialogs;
        _model = ModuleSaveOptions.CreateDefault(_module);
        _fileName = string.IsNullOrWhiteSpace(assembly.Path) ? _model.FileName : assembly.Path;
        _originalFileName = _fileName;
        _model.FileName = _fileName;
        _model.OriginalFileName = _originalFileName;

        MetadataOptions = new SaveMetadataOptionsViewModel(this, _module, _model);
        Cor20HeaderOptions = new SaveCor20HeaderOptionsViewModel(this, _model);
        PEHeadersOptions = new SavePEHeadersOptionsViewModel(this, _module, _model);

        ResetCommand = new RelayCommand(Reset);
        PickFileNameCommand = new AsyncRelayCommand(PickFileNameAsync, () => CanEdit);
        PickWin32ResourcesCommand = new AsyncRelayCommand(PickWin32ResourcesAsync, () => CanEdit && _dialogs is not null);
        UseModuleWin32ResourcesCommand = new RelayCommand(UseModuleWin32Resources, () => _module is ModuleDefMD);
        ClearWin32ResourcesCommand = new RelayCommand(ClearWin32Resources, () => HasReplacementWin32Resources);
    }

    public SaveModuleViewModel(LoadedAssembly assembly, IFileDialogService? dialogs, ModuleSaveOptions options)
        : this(assembly, dialogs)
    {
        ArgumentNullException.ThrowIfNull(options);
        _model.CopyFrom(options);
        _model.FileName = string.IsNullOrWhiteSpace(options.FileName) ? (assembly.Path ?? string.Empty) : options.FileName;
        _model.OriginalFileName = string.IsNullOrWhiteSpace(options.OriginalFileName) ? (assembly.Path ?? string.Empty) : options.OriginalFileName;
        _fileName = _model.FileName;
        _originalFileName = _model.OriginalFileName;
        MetadataOptions.ReloadFromModel();
        Cor20HeaderOptions.ReloadFromModel();
        PEHeadersOptions.ReloadFromModel();
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(OriginalFileName));
        OnPropertyChanged(nameof(WritePdb));
        OnPropertyChanged(nameof(UseMixedMode));
        OnPropertyChanged(nameof(ShareMethodBodies));
        OnPropertyChanged(nameof(AddCheckSum));
        OnPropertyChanged(nameof(AddMvidSection));
        OnPropertyChanged(nameof(ModuleKindIndex));
        OnPropertyChanged(nameof(ModuleKind));
        OnPropertyChanged(nameof(Extension));
        NotifyValidationChanged();
    }

    public LoadedAssembly Assembly => _assembly;
    public ModuleDef Module => _module;
    public ModuleSaveOptions Model => _model;
    public bool CanEdit => true;

    public ICommand ResetCommand { get; }
    public ICommand PickFileNameCommand { get; }
    public ICommand PickWin32ResourcesCommand { get; }
    public ICommand UseModuleWin32ResourcesCommand { get; }
    public ICommand ClearWin32ResourcesCommand { get; }

    public Win32Resources? Win32Resources
    {
        get => _model.Win32Resources;
        set
        {
            if (ReferenceEquals(_model.Win32Resources, value))
                return;
            _model.Win32Resources = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasReplacementWin32Resources));
            OnPropertyChanged(nameof(Win32ResourcesSummary));
            NotifyValidationChanged();
        }
    }

    public bool HasReplacementWin32Resources => _model.Win32Resources is not null;
    public string Win32ResourcesSummary => _model.Win32Resources is null
        ? Localization.T("Default (module's current Win32 resources)")
        : Localization.T("Replacement Win32 resources tree");

    public SaveMetadataOptionsViewModel MetadataOptions { get; }
    public SaveCor20HeaderOptionsViewModel Cor20HeaderOptions { get; }
    public SavePEHeadersOptionsViewModel PEHeadersOptions { get; }

    // ----- Main tab -----
    public bool CanWritePdb => ModuleSaveOptions.CanWritePdb(_module);
    public bool IsPdbUnavailable => !CanWritePdb;
    public string PdbUnavailableNote => CanWritePdb ? string.Empty : Localization.T("No debug symbols (PDB) are loaded for this module.");
    public bool CanSaveMixedModeModule => _module is ModuleDefMD;
    public bool CanPreserveOtherMetadataStreams => ModuleSaveOptions.CanPreserveOtherMetadataStreams(_module);

    public bool WritePdb
    {
        get => _model.WritePdb;
        set
        {
            if (!CanWritePdb && value)
                return;
            if (_model.WritePdb != value)
            {
                _model.WritePdb = value;
                OnPropertyChanged();
                NotifyValidationChanged();
            }
        }
    }

    public bool UseMixedMode
    {
        get => _model.UseMixedMode;
        set
        {
            if (!CanSaveMixedModeModule && value)
                return;
            if (_model.UseMixedMode != value)
            {
                // Baseline reinitializes writer options when mixed-mode is toggled.
                _model.Reset(_module);
                _model.UseMixedMode = value;
                _model.FileName = _fileName;
                _model.OriginalFileName = _originalFileName;
                MetadataOptions.ReloadFromModel();
                Cor20HeaderOptions.ReloadFromModel();
                PEHeadersOptions.ReloadFromModel();
                OnPropertyChanged();
                OnPropertyChanged(nameof(UseMixedMode));
                OnPropertyChanged(nameof(WritePdb));
                OnPropertyChanged(nameof(ShareMethodBodies));
                OnPropertyChanged(nameof(ModuleKindIndex));
                NotifyValidationChanged();
            }
        }
    }

    public bool ShareMethodBodies
    {
        get => _model.ShareMethodBodies;
        set
        {
            if (_model.ShareMethodBodies != value)
            {
                _model.ShareMethodBodies = value;
                OnPropertyChanged();
            }
        }
    }

    public bool AddCheckSum
    {
        get => _model.AddCheckSum;
        set
        {
            if (_model.AddCheckSum != value)
            {
                _model.AddCheckSum = value;
                OnPropertyChanged();
            }
        }
    }

    public bool AddMvidSection
    {
        get => _model.AddMvidSection;
        set
        {
            if (_model.AddMvidSection != value)
            {
                _model.AddMvidSection = value;
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<string> ModuleKindItems { get; } = new[] { "Console", "Windows", "Dll", "NetModule" }.Select(Localization.T).ToArray();

    public ModuleKind ModuleKind => _model.ModuleKind;

    public int ModuleKindIndex
    {
        get => (int)_model.ModuleKind;
        set
        {
            if (value < 0 || value > 3)
                return;
            var kind = (ModuleKind)value;
            if (_model.ModuleKind == kind)
                return;
            _model.ModuleKind = kind;
            PEHeadersOptions.ApplyModuleKind(kind);
            OnPropertyChanged(nameof(ModuleKindIndex));
            OnPropertyChanged(nameof(ModuleKind));
            OnPropertyChanged(nameof(Extension));
        }
    }

    public string Extension => ModuleKind switch
    {
        ModuleKind.Console or ModuleKind.Windows => "exe",
        ModuleKind.Dll => "dll",
        ModuleKind.NetModule => "netmodule",
        _ => "exe",
    };

    public string FileName
    {
        get => _fileName;
        set
        {
            var next = value ?? string.Empty;
            if (_fileName == next)
                return;
            _fileName = next;
            _model.FileName = next;
            OnPropertyChanged();
            NotifyValidationChanged();
        }
    }

    public string OriginalFileName => _originalFileName;

    public bool CreateBackup
    {
        get => _createBackup;
        set => SetProperty(ref _createBackup, value);
    }

    public string? FileNameError
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_fileName))
                return Localization.T("Missing filename");
            try
            {
                var full = Path.GetFullPath(_fileName.Trim());
                if (Directory.Exists(full))
                    return Localization.T("Filename points to a directory.");
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return Localization.T("Invalid filename.");
            }
            return null;
        }
    }

    public bool HasFileNameError => FileNameError is not null;
    public string? ModelError => _model.GetValidationError(_module);

    public string? OperationError
    {
        get => _operationError;
        private set
        {
            if (SetProperty(ref _operationError, value))
            {
                OnPropertyChanged(nameof(ErrorMessage));
                OnPropertyChanged(nameof(DisplayError));
                OnPropertyChanged(nameof(HasDisplayError));
            }
        }
    }

    public string? ErrorMessage => FileNameError ?? MetadataOptions.FirstError ?? Cor20HeaderOptions.FirstError ??
                                   PEHeadersOptions.FirstError ?? ModelError ?? OperationError;
    public bool HasError => ErrorMessage is not null;
    public bool CanSave => !HasError;
    public string? DisplayError => ErrorMessage;
    public bool HasDisplayError => !string.IsNullOrEmpty(DisplayError);

    public void SetError(string? message) => OperationError = message;
    public void ClearError() => OperationError = null;

    public void Reset()
    {
        _fileName = _originalFileName;
        DisposePickedWin32Module();
        _model.Reset(_module);
        _model.FileName = _fileName;
        _model.OriginalFileName = _originalFileName;
        MetadataOptions.ReloadFromModel();
        Cor20HeaderOptions.ReloadFromModel();
        PEHeadersOptions.ReloadFromModel();
        OperationError = null;
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(WritePdb));
        OnPropertyChanged(nameof(UseMixedMode));
        OnPropertyChanged(nameof(ShareMethodBodies));
        OnPropertyChanged(nameof(AddCheckSum));
        OnPropertyChanged(nameof(AddMvidSection));
        OnPropertyChanged(nameof(ModuleKindIndex));
        OnPropertyChanged(nameof(ModuleKind));
        OnPropertyChanged(nameof(Extension));
        NotifyValidationChanged();
    }

    public async Task PickFileNameAsync()
    {
        if (_dialogs is null)
            return;
        var extension = "." + Extension;
        var suggested = string.IsNullOrWhiteSpace(FileName) ? "module" + extension : Path.GetFileName(FileName);
        var picked = await _dialogs.PickSaveFileAsync(Localization.T("Save Module"), suggested, extension);
        if (!string.IsNullOrWhiteSpace(picked))
            FileName = picked;
    }

    public async Task PickWin32ResourcesAsync()
    {
        if (_dialogs is null)
            return;
        string[]? files;
        try
        {
            files = await _dialogs.PickFilesAsync(Localization.T("Pick Win32 Resources Module"));
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
            return;
        }
        if (files is null || files.Length == 0)
            return;
        try
        {
            var picked = ModuleDefMD.Load(files[0], new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
            if (picked.Win32Resources is null)
            {
                picked.Dispose();
                SetError(Localization.T("The selected module has no Win32 resources."));
                return;
            }
            DisposePickedWin32Module();
            _pickedWin32Module = picked;
            Win32Resources = picked.Win32Resources;
        }
        catch (Exception ex)
        {
            SetError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Could not load Win32 resources: {0}"), ex.Message));
        }
    }

    public void UseModuleWin32Resources()
    {
        if (_module is ModuleDefMD md)
            Win32Resources = md.Win32Resources;
    }

    public void ClearWin32Resources()
    {
        DisposePickedWin32Module();
        Win32Resources = null;
    }

    private void DisposePickedWin32Module()
    {
        try { _pickedWin32Module?.Dispose(); } catch { }
        _pickedWin32Module = null;
    }

    public ModuleSaveOptions CreateOptions()
    {
        // Nested editors update _model live; return a clone so callers can safely persist it.
        return _model.Clone();
    }

    internal void NotifyValidationChanged()
    {
        OnPropertyChanged(nameof(FileNameError));
        OnPropertyChanged(nameof(HasFileNameError));
        OnPropertyChanged(nameof(ModelError));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(DisplayError));
        OnPropertyChanged(nameof(HasDisplayError));
    }
}

public sealed class SaveMetadataHeaderOptionsViewModel : ObservableObject
{
    private readonly SaveModuleViewModel _owner;
    private readonly ModuleSaveOptions _model;
    private string? _versionStringError;

    public SaveMetadataHeaderOptionsViewModel(SaveModuleViewModel owner, ModuleSaveOptions model)
    {
        _owner = owner;
        _model = model;
        Signature = CreateUInt32(nameof(ModuleSaveMetadataHeaderOptions.Signature));
        MajorVersion = CreateUInt16(nameof(ModuleSaveMetadataHeaderOptions.MajorVersion));
        MinorVersion = CreateUInt16(nameof(ModuleSaveMetadataHeaderOptions.MinorVersion));
        Reserved1 = CreateUInt32(nameof(ModuleSaveMetadataHeaderOptions.Reserved1));
        StorageFlags = CreateByte(nameof(ModuleSaveMetadataHeaderOptions.StorageFlags));
        Reserved2 = CreateByte(nameof(ModuleSaveMetadataHeaderOptions.Reserved2));
        ReloadFromModel();
    }

    private NumericFieldViewModel<uint?> CreateUInt32(string property)
    {
        return new NumericFieldViewModel<uint?>(
            text => { var r = NumericFieldParsers.UInt32()(text); return (r.Value, r.Error); },
            () =>
            {
                SetModel(property, Signature);
                _owner.NotifyValidationChanged();
            });
    }

    private NumericFieldViewModel<ushort?> CreateUInt16(string property)
    {
        return new NumericFieldViewModel<ushort?>(
            text => { var r = NumericFieldParsers.UInt16()(text); return (r.Value, r.Error); },
            () =>
            {
                SetModel(property, MajorVersion, MinorVersion);
                _owner.NotifyValidationChanged();
            });
    }

    private NumericFieldViewModel<byte?> CreateByte(string property)
    {
        return new NumericFieldViewModel<byte?>(
            text => { var r = NumericFieldParsers.Byte()(text); return (r.Value, r.Error); },
            () =>
            {
                SetModel(property, StorageFlags, Reserved2);
                _owner.NotifyValidationChanged();
            });
    }

    private void SetModel(string property, params object[] _)
    {
        var m = _model.MetadataOptions.MetadataHeaderOptions;
        switch (property)
        {
            case nameof(ModuleSaveMetadataHeaderOptions.Signature): m.Signature = Signature.Value; break;
            case nameof(ModuleSaveMetadataHeaderOptions.MajorVersion): m.MajorVersion = MajorVersion.Value; break;
            case nameof(ModuleSaveMetadataHeaderOptions.MinorVersion): m.MinorVersion = MinorVersion.Value; break;
            case nameof(ModuleSaveMetadataHeaderOptions.Reserved1): m.Reserved1 = Reserved1.Value; break;
            case nameof(ModuleSaveMetadataHeaderOptions.StorageFlags): m.StorageFlags = StorageFlags.Value; break;
            case nameof(ModuleSaveMetadataHeaderOptions.Reserved2): m.Reserved2 = Reserved2.Value; break;
        }
    }

    public NumericFieldViewModel<uint?> Signature { get; }
    public NumericFieldViewModel<ushort?> MajorVersion { get; }
    public NumericFieldViewModel<ushort?> MinorVersion { get; }
    public NumericFieldViewModel<uint?> Reserved1 { get; }
    public NumericFieldViewModel<byte?> StorageFlags { get; }
    public NumericFieldViewModel<byte?> Reserved2 { get; }

    public string? VersionString
    {
        get => _model.MetadataOptions.MetadataHeaderOptions.VersionString ?? string.Empty;
        set
        {
            var next = value ?? string.Empty;
            var stored = next.Length == 0 ? null : next;
            if (_model.MetadataOptions.MetadataHeaderOptions.VersionString == stored)
                return;
            _model.MetadataOptions.MetadataHeaderOptions.VersionString = stored;
            _versionStringError = Encoding.UTF8.GetByteCount(next + "\0") > 256
                ? Localization.T("VersionString is too long")
                : null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VersionStringError));
            OnPropertyChanged(nameof(HasVersionStringError));
            OnPropertyChanged(nameof(HasError));
            _owner.NotifyValidationChanged();
        }
    }

    public string? VersionStringError => _versionStringError;
    public bool HasVersionStringError => _versionStringError is not null;

    public bool HasError => Signature.HasError || MajorVersion.HasError || MinorVersion.HasError ||
                            Reserved1.HasError || StorageFlags.HasError || Reserved2.HasError ||
                            VersionStringError is not null;

    public string? FirstError =>
        VersionStringError ?? Signature.ErrorMessage ?? MajorVersion.ErrorMessage ?? MinorVersion.ErrorMessage ??
        Reserved1.ErrorMessage ?? StorageFlags.ErrorMessage ?? Reserved2.ErrorMessage;

    public void ReloadFromModel()
    {
        var m = _model.MetadataOptions.MetadataHeaderOptions;
        Signature.SetValue(m.Signature);
        MajorVersion.SetValue(m.MajorVersion);
        MinorVersion.SetValue(m.MinorVersion);
        Reserved1.SetValue(m.Reserved1);
        StorageFlags.SetValue(m.StorageFlags);
        Reserved2.SetValue(m.Reserved2);
        _versionStringError = Encoding.UTF8.GetByteCount((m.VersionString ?? string.Empty) + "\0") > 256
            ? Localization.T("VersionString is too long")
            : null;
        OnPropertyChanged(nameof(VersionString));
        OnPropertyChanged(nameof(VersionStringError));
        OnPropertyChanged(nameof(HasVersionStringError));
        OnPropertyChanged(nameof(HasError));
    }
}

public sealed class SaveTablesHeapOptionsViewModel : ObservableObject
{
    private readonly SaveModuleViewModel _owner;
    private readonly ModuleSaveOptions _model;

    public SaveTablesHeapOptionsViewModel(SaveModuleViewModel owner, ModuleSaveOptions model)
    {
        _owner = owner;
        _model = model;
        NumericFieldViewModel<uint?>? reserved1 = null;
        reserved1 = new NumericFieldViewModel<uint?>(
            text => { var r = NumericFieldParsers.UInt32()(text); return (r.Value, r.Error); },
            () => { if (reserved1 is not null) _model.MetadataOptions.TablesHeapOptions.Reserved1 = reserved1.Value; _owner.NotifyValidationChanged(); });
        Reserved1 = reserved1;
        NumericFieldViewModel<byte?>? major = null;
        major = new NumericFieldViewModel<byte?>(
            text => { var r = NumericFieldParsers.Byte()(text); return (r.Value, r.Error); },
            () => { if (major is not null) _model.MetadataOptions.TablesHeapOptions.MajorVersion = major.Value; _owner.NotifyValidationChanged(); });
        MajorVersion = major;
        NumericFieldViewModel<byte?>? minor = null;
        minor = new NumericFieldViewModel<byte?>(
            text => { var r = NumericFieldParsers.Byte()(text); return (r.Value, r.Error); },
            () => { if (minor is not null) _model.MetadataOptions.TablesHeapOptions.MinorVersion = minor.Value; _owner.NotifyValidationChanged(); });
        MinorVersion = minor;
        NumericFieldViewModel<uint?>? extraData = null;
        extraData = new NumericFieldViewModel<uint?>(
            text => { var r = NumericFieldParsers.UInt32()(text); return (r.Value, r.Error); },
            () => { if (extraData is not null) _model.MetadataOptions.TablesHeapOptions.ExtraData = extraData.Value; _owner.NotifyValidationChanged(); });
        ExtraData = extraData;
        NumericFieldViewModel<byte?>? log2Rid = null;
        log2Rid = new NumericFieldViewModel<byte?>(
            text => { var r = NumericFieldParsers.Byte()(text); return (r.Value, r.Error); },
            () => { if (log2Rid is not null) _model.MetadataOptions.TablesHeapOptions.Log2Rid = log2Rid.Value; _owner.NotifyValidationChanged(); });
        Log2Rid = log2Rid;
        ReloadFromModel();
    }

    public NumericFieldViewModel<uint?> Reserved1 { get; }
    public NumericFieldViewModel<byte?> MajorVersion { get; }
    public NumericFieldViewModel<byte?> MinorVersion { get; }
    public NumericFieldViewModel<uint?> ExtraData { get; }
    public NumericFieldViewModel<byte?> Log2Rid { get; }

    public bool? UseENC
    {
        get => _model.MetadataOptions.TablesHeapOptions.UseENC;
        set
        {
            if (_model.MetadataOptions.TablesHeapOptions.UseENC != value)
            {
                _model.MetadataOptions.TablesHeapOptions.UseENC = value;
                OnPropertyChanged();
            }
        }
    }

    public bool? ForceBigColumns
    {
        get => _model.MetadataOptions.TablesHeapOptions.ForceBigColumns;
        set
        {
            if (_model.MetadataOptions.TablesHeapOptions.ForceBigColumns != value)
            {
                _model.MetadataOptions.TablesHeapOptions.ForceBigColumns = value;
                OnPropertyChanged();
            }
        }
    }

    public bool? HasDeletedRows
    {
        get => _model.MetadataOptions.TablesHeapOptions.HasDeletedRows;
        set
        {
            if (_model.MetadataOptions.TablesHeapOptions.HasDeletedRows != value)
            {
                _model.MetadataOptions.TablesHeapOptions.HasDeletedRows = value;
                OnPropertyChanged();
            }
        }
    }

    public bool HasError => Reserved1.HasError || MajorVersion.HasError || MinorVersion.HasError ||
                            ExtraData.HasError || Log2Rid.HasError;

    public string? FirstError =>
        Reserved1.ErrorMessage ?? MajorVersion.ErrorMessage ?? MinorVersion.ErrorMessage ??
        ExtraData.ErrorMessage ?? Log2Rid.ErrorMessage;

    public void ReloadFromModel()
    {
        var t = _model.MetadataOptions.TablesHeapOptions;
        Reserved1.SetValue(t.Reserved1);
        MajorVersion.SetValue(t.MajorVersion);
        MinorVersion.SetValue(t.MinorVersion);
        ExtraData.SetValue(t.ExtraData);
        Log2Rid.SetValue(t.Log2Rid);
        OnPropertyChanged(nameof(UseENC));
        OnPropertyChanged(nameof(ForceBigColumns));
        OnPropertyChanged(nameof(HasDeletedRows));
        OnPropertyChanged(nameof(HasError));
    }
}

public sealed class SaveMetadataOptionsViewModel : ObservableObject
{
    private readonly SaveModuleViewModel _owner;
    private readonly ModuleDef _module;
    private readonly ModuleSaveOptions _model;

    public SaveMetadataOptionsViewModel(SaveModuleViewModel owner, ModuleDef module, ModuleSaveOptions model)
    {
        _owner = owner;
        _module = module;
        _model = model;
        MetadataHeaderOptions = new SaveMetadataHeaderOptionsViewModel(owner, model);
        TablesHeapOptions = new SaveTablesHeapOptionsViewModel(owner, model);
    }

    public SaveMetadataHeaderOptionsViewModel MetadataHeaderOptions { get; }
    public SaveTablesHeapOptionsViewModel TablesHeapOptions { get; }

    public MetadataFlags Flags
    {
        get => _model.MetadataOptions.Flags;
        set
        {
            if (_model.MetadataOptions.Flags != value)
            {
                _model.MetadataOptions.Flags = value;
                RaiseAllFlags();
                _owner.NotifyValidationChanged();
            }
        }
    }

    public bool PreserveTypeRefRids { get => GetFlag(MetadataFlags.PreserveTypeRefRids); set => SetFlag(MetadataFlags.PreserveTypeRefRids, value); }
    public bool PreserveTypeDefRids { get => GetFlag(MetadataFlags.PreserveTypeDefRids); set => SetFlag(MetadataFlags.PreserveTypeDefRids, value); }
    public bool PreserveFieldRids { get => GetFlag(MetadataFlags.PreserveFieldRids); set => SetFlag(MetadataFlags.PreserveFieldRids, value); }
    public bool PreserveMethodRids { get => GetFlag(MetadataFlags.PreserveMethodRids); set => SetFlag(MetadataFlags.PreserveMethodRids, value); }
    public bool PreserveParamRids { get => GetFlag(MetadataFlags.PreserveParamRids); set => SetFlag(MetadataFlags.PreserveParamRids, value); }
    public bool PreserveMemberRefRids { get => GetFlag(MetadataFlags.PreserveMemberRefRids); set => SetFlag(MetadataFlags.PreserveMemberRefRids, value); }
    public bool PreserveStandAloneSigRids { get => GetFlag(MetadataFlags.PreserveStandAloneSigRids); set => SetFlag(MetadataFlags.PreserveStandAloneSigRids, value); }
    public bool PreserveEventRids { get => GetFlag(MetadataFlags.PreserveEventRids); set => SetFlag(MetadataFlags.PreserveEventRids, value); }
    public bool PreservePropertyRids { get => GetFlag(MetadataFlags.PreservePropertyRids); set => SetFlag(MetadataFlags.PreservePropertyRids, value); }
    public bool PreserveTypeSpecRids { get => GetFlag(MetadataFlags.PreserveTypeSpecRids); set => SetFlag(MetadataFlags.PreserveTypeSpecRids, value); }
    public bool PreserveMethodSpecRids { get => GetFlag(MetadataFlags.PreserveMethodSpecRids); set => SetFlag(MetadataFlags.PreserveMethodSpecRids, value); }

    public bool? PreserveRids
    {
        get => GetTriState(MetadataFlags.PreserveRids);
        set
        {
            if (value is null || value == PreserveRids)
                return;
            SetFlag(MetadataFlags.PreserveRids, value.Value);
        }
    }

    /// <summary>Alias for <see cref="PreserveRids"/> (the Preserve All MD Tokens header checkbox).</summary>
    public bool? PreserveAllTokens
    {
        get => PreserveRids;
        set => PreserveRids = value;
    }

    public bool PreserveStringsOffsets { get => GetFlag(MetadataFlags.PreserveStringsOffsets); set => SetFlag(MetadataFlags.PreserveStringsOffsets, value); }
    public bool PreserveUSOffsets { get => GetFlag(MetadataFlags.PreserveUSOffsets); set => SetFlag(MetadataFlags.PreserveUSOffsets, value); }
    public bool PreserveBlobOffsets { get => GetFlag(MetadataFlags.PreserveBlobOffsets); set => SetFlag(MetadataFlags.PreserveBlobOffsets, value); }

    private const MetadataFlags AllHeapOffsets =
        MetadataFlags.PreserveStringsOffsets | MetadataFlags.PreserveUSOffsets | MetadataFlags.PreserveBlobOffsets;

    public bool? PreserveAllHeapOffsets
    {
        get => GetTriState(AllHeapOffsets);
        set
        {
            if (value is null || value == PreserveAllHeapOffsets)
                return;
            if (value.Value)
                Flags |= AllHeapOffsets;
            else
                Flags &= ~AllHeapOffsets;
            RaiseAllFlags();
        }
    }

    public bool PreserveExtraSignatureData { get => GetFlag(MetadataFlags.PreserveExtraSignatureData); set => SetFlag(MetadataFlags.PreserveExtraSignatureData, value); }
    public bool KeepOldMaxStack { get => GetFlag(MetadataFlags.KeepOldMaxStack); set => SetFlag(MetadataFlags.KeepOldMaxStack, value); }

    public bool AlwaysCreateGuidHeap { get => GetFlag(MetadataFlags.AlwaysCreateGuidHeap); set => SetFlag(MetadataFlags.AlwaysCreateGuidHeap, value); }
    public bool AlwaysCreateStringsHeap { get => GetFlag(MetadataFlags.AlwaysCreateStringsHeap); set => SetFlag(MetadataFlags.AlwaysCreateStringsHeap, value); }
    public bool AlwaysCreateUSHeap { get => GetFlag(MetadataFlags.AlwaysCreateUSHeap); set => SetFlag(MetadataFlags.AlwaysCreateUSHeap, value); }
    public bool AlwaysCreateBlobHeap { get => GetFlag(MetadataFlags.AlwaysCreateBlobHeap); set => SetFlag(MetadataFlags.AlwaysCreateBlobHeap, value); }

    private const MetadataFlags AllHeaps =
        MetadataFlags.AlwaysCreateGuidHeap | MetadataFlags.AlwaysCreateStringsHeap |
        MetadataFlags.AlwaysCreateUSHeap | MetadataFlags.AlwaysCreateBlobHeap;

    public bool? AlwaysCreateAllHeaps
    {
        get => GetTriState(AllHeaps);
        set
        {
            if (value is null || value == AlwaysCreateAllHeaps)
                return;
            if (value.Value)
                Flags |= AllHeaps;
            else
                Flags &= ~AllHeaps;
            RaiseAllFlags();
        }
    }

    public bool PreserveOtherMetadataStreams
    {
        get => _model.MetadataOptions.PreserveOtherMetadataStreams;
        set
        {
            if (_model.MetadataOptions.PreserveOtherMetadataStreams == value)
                return;
            _model.MetadataOptions.PreserveOtherMetadataStreams = value;
            if (value && _module is ModuleDefMD mod)
            {
                var flags = _model.MetadataOptions.Flags;
                if (mod.Metadata.GuidStream.StartOffset != 0)
                    flags |= MetadataFlags.AlwaysCreateGuidHeap;
                if (mod.Metadata.StringsStream.StartOffset != 0)
                    flags |= MetadataFlags.AlwaysCreateStringsHeap;
                if (mod.Metadata.USStream.StartOffset != 0)
                    flags |= MetadataFlags.AlwaysCreateUSHeap;
                if (mod.Metadata.BlobStream.StartOffset != 0)
                    flags |= MetadataFlags.AlwaysCreateBlobHeap;
                _model.MetadataOptions.Flags = flags;
            }
            OnPropertyChanged();
            RaiseAllFlags();
            _owner.NotifyValidationChanged();
        }
    }

    public bool CanPreserveOtherMetadataStreams => _module is ModuleDefMD;

    public bool HasError => MetadataHeaderOptions.HasError || TablesHeapOptions.HasError;

    public string? FirstError => MetadataHeaderOptions.FirstError ?? TablesHeapOptions.FirstError;

    private bool GetFlag(MetadataFlags flag) => (_model.MetadataOptions.Flags & flag) != 0;

    private bool? GetTriState(MetadataFlags flags)
    {
        var value = _model.MetadataOptions.Flags & flags;
        if (value == flags)
            return true;
        if (value == 0)
            return false;
        return null;
    }

    private void SetFlag(MetadataFlags flag, bool value)
    {
        var flags = _model.MetadataOptions.Flags;
        var has = (flags & flag) == flag;
        if (has == value)
            return;
        if (value)
            flags |= flag;
        else
            flags &= ~flag;
        _model.MetadataOptions.Flags = flags;
        RaiseAllFlags();
        _owner.NotifyValidationChanged();
    }

    private void RaiseAllFlags()
    {
        OnPropertyChanged(nameof(Flags));
        OnPropertyChanged(nameof(PreserveTypeRefRids));
        OnPropertyChanged(nameof(PreserveTypeDefRids));
        OnPropertyChanged(nameof(PreserveFieldRids));
        OnPropertyChanged(nameof(PreserveMethodRids));
        OnPropertyChanged(nameof(PreserveParamRids));
        OnPropertyChanged(nameof(PreserveMemberRefRids));
        OnPropertyChanged(nameof(PreserveStandAloneSigRids));
        OnPropertyChanged(nameof(PreserveEventRids));
        OnPropertyChanged(nameof(PreservePropertyRids));
        OnPropertyChanged(nameof(PreserveTypeSpecRids));
        OnPropertyChanged(nameof(PreserveMethodSpecRids));
        OnPropertyChanged(nameof(PreserveRids));
        OnPropertyChanged(nameof(PreserveAllTokens));
        OnPropertyChanged(nameof(PreserveStringsOffsets));
        OnPropertyChanged(nameof(PreserveUSOffsets));
        OnPropertyChanged(nameof(PreserveBlobOffsets));
        OnPropertyChanged(nameof(PreserveAllHeapOffsets));
        OnPropertyChanged(nameof(PreserveExtraSignatureData));
        OnPropertyChanged(nameof(KeepOldMaxStack));
        OnPropertyChanged(nameof(AlwaysCreateGuidHeap));
        OnPropertyChanged(nameof(AlwaysCreateStringsHeap));
        OnPropertyChanged(nameof(AlwaysCreateUSHeap));
        OnPropertyChanged(nameof(AlwaysCreateBlobHeap));
        OnPropertyChanged(nameof(AlwaysCreateAllHeaps));
    }

    public void ReloadFromModel()
    {
        MetadataHeaderOptions.ReloadFromModel();
        TablesHeapOptions.ReloadFromModel();
        RaiseAllFlags();
        OnPropertyChanged(nameof(PreserveOtherMetadataStreams));
        OnPropertyChanged(nameof(HasError));
    }
}

public sealed class SaveCor20HeaderOptionsViewModel : ObservableObject
{
    private readonly SaveModuleViewModel _owner;
    private readonly ModuleSaveOptions _model;

    public SaveCor20HeaderOptionsViewModel(SaveModuleViewModel owner, ModuleSaveOptions model)
    {
        _owner = owner;
        _model = model;
        NumericFieldViewModel<ushort?>? major = null;
        major = new NumericFieldViewModel<ushort?>(
            text => { var r = NumericFieldParsers.UInt16()(text); return (r.Value, r.Error); },
            () => { if (major is not null) _model.Cor20HeaderOptions.MajorRuntimeVersion = major.Value; _owner.NotifyValidationChanged(); });
        MajorRuntimeVersion = major;
        NumericFieldViewModel<ushort?>? minor = null;
        minor = new NumericFieldViewModel<ushort?>(
            text => { var r = NumericFieldParsers.UInt16()(text); return (r.Value, r.Error); },
            () => { if (minor is not null) _model.Cor20HeaderOptions.MinorRuntimeVersion = minor.Value; _owner.NotifyValidationChanged(); });
        MinorRuntimeVersion = minor;
        NumericFieldViewModel<uint?>? entryPoint = null;
        entryPoint = new NumericFieldViewModel<uint?>(
            text => { var r = NumericFieldParsers.UInt32()(text); return (r.Value, r.Error); },
            () => { if (entryPoint is not null) _model.Cor20HeaderOptions.EntryPoint = entryPoint.Value; _owner.NotifyValidationChanged(); });
        EntryPoint = entryPoint;
        ReloadFromModel();
    }

    public NumericFieldViewModel<ushort?> MajorRuntimeVersion { get; }
    public NumericFieldViewModel<ushort?> MinorRuntimeVersion { get; }
    public NumericFieldViewModel<uint?> EntryPoint { get; }

    public ComImageFlags? Flags
    {
        get => _model.Cor20HeaderOptions.Flags;
        set
        {
            if (_model.Cor20HeaderOptions.Flags != value)
            {
                _model.Cor20HeaderOptions.Flags = value;
                RaiseAllFlags();
                _owner.NotifyValidationChanged();
            }
        }
    }

    public bool? ILOnly { get => GetFlag(ComImageFlags.ILOnly); set => SetFlag(ComImageFlags.ILOnly, value); }
    public bool? Bit32Required { get => GetFlag(ComImageFlags.Bit32Required); set => SetFlag(ComImageFlags.Bit32Required, value); }
    public bool? ILLibrary { get => GetFlag(ComImageFlags.ILLibrary); set => SetFlag(ComImageFlags.ILLibrary, value); }
    public bool? StrongNameSigned { get => GetFlag(ComImageFlags.StrongNameSigned); set => SetFlag(ComImageFlags.StrongNameSigned, value); }
    public bool? TrackDebugData { get => GetFlag(ComImageFlags.TrackDebugData); set => SetFlag(ComImageFlags.TrackDebugData, value); }
    public bool? Bit32Preferred { get => GetFlag(ComImageFlags.Bit32Preferred); set => SetFlag(ComImageFlags.Bit32Preferred, value); }

    private bool? GetFlag(ComImageFlags flag)
    {
        var flags = _model.Cor20HeaderOptions.Flags;
        return flags is null ? null : (flags.Value & flag) != 0;
    }

    private void SetFlag(ComImageFlags flag, bool? value)
    {
        var flags = _model.Cor20HeaderOptions.Flags ?? 0;
        if (value ?? false)
            flags |= flag;
        else
            flags &= ~flag;
        _model.Cor20HeaderOptions.Flags = flags;
        RaiseAllFlags();
        _owner.NotifyValidationChanged();
    }

    private void RaiseAllFlags()
    {
        OnPropertyChanged(nameof(Flags));
        OnPropertyChanged(nameof(ILOnly));
        OnPropertyChanged(nameof(Bit32Required));
        OnPropertyChanged(nameof(ILLibrary));
        OnPropertyChanged(nameof(StrongNameSigned));
        OnPropertyChanged(nameof(TrackDebugData));
        OnPropertyChanged(nameof(Bit32Preferred));
    }

    public bool HasError => MajorRuntimeVersion.HasError || MinorRuntimeVersion.HasError || EntryPoint.HasError;

    public string? FirstError =>
        MajorRuntimeVersion.ErrorMessage ?? MinorRuntimeVersion.ErrorMessage ?? EntryPoint.ErrorMessage;

    public void ReloadFromModel()
    {
        var c = _model.Cor20HeaderOptions;
        MajorRuntimeVersion.SetValue(c.MajorRuntimeVersion);
        MinorRuntimeVersion.SetValue(c.MinorRuntimeVersion);
        EntryPoint.SetValue(c.EntryPoint);
        RaiseAllFlags();
        OnPropertyChanged(nameof(HasError));
    }
}

public sealed class SavePEHeadersOptionsViewModel : ObservableObject
{
    private static readonly Machine[] Machines = [Machine.I386, Machine.AMD64, Machine.IA64, Machine.ARMNT, Machine.ARM64];
    private static readonly Subsystem[] Subsystems = [Subsystem.WindowsGui, Subsystem.WindowsCui];

    private readonly SaveModuleViewModel _owner;
    private readonly ModuleDef _module;
    private readonly ModuleSaveOptions _model;
    private readonly Machine _defaultMachine;
    private readonly Subsystem _defaultSubsystem;

    public SavePEHeadersOptionsViewModel(SaveModuleViewModel owner, ModuleDef module, ModuleSaveOptions model)
    {
        _owner = owner;
        _module = module;
        _model = model;
        _defaultMachine = module.Machine;
        _defaultSubsystem = module.Kind == ModuleKind.Windows ? Subsystem.WindowsGui : Subsystem.WindowsCui;
        MachineItems = Machines.Select(m => m.ToString()).ToList();
        SubsystemItems = Subsystems.Select(s => s.ToString()).ToList();

        TimeDateStamp = FieldUInt32(v => _model.PEHeadersOptions.TimeDateStamp = v);
        PointerToSymbolTable = FieldUInt32(v => _model.PEHeadersOptions.PointerToSymbolTable = v);
        NumberOfSymbols = FieldUInt32(v => _model.PEHeadersOptions.NumberOfSymbols = v);
        MajorLinkerVersion = FieldByte(v => _model.PEHeadersOptions.MajorLinkerVersion = v);
        MinorLinkerVersion = FieldByte(v => _model.PEHeadersOptions.MinorLinkerVersion = v);
        ImageBase = FieldUInt64(v => _model.PEHeadersOptions.ImageBase = v);
        SectionAlignment = FieldUInt32(v => _model.PEHeadersOptions.SectionAlignment = v);
        FileAlignment = FieldUInt32(v => _model.PEHeadersOptions.FileAlignment = v);
        MajorOperatingSystemVersion = FieldUInt16(v => _model.PEHeadersOptions.MajorOperatingSystemVersion = v);
        MinorOperatingSystemVersion = FieldUInt16(v => _model.PEHeadersOptions.MinorOperatingSystemVersion = v);
        MajorImageVersion = FieldUInt16(v => _model.PEHeadersOptions.MajorImageVersion = v);
        MinorImageVersion = FieldUInt16(v => _model.PEHeadersOptions.MinorImageVersion = v);
        MajorSubsystemVersion = FieldUInt16(v => _model.PEHeadersOptions.MajorSubsystemVersion = v);
        MinorSubsystemVersion = FieldUInt16(v => _model.PEHeadersOptions.MinorSubsystemVersion = v);
        Win32VersionValue = FieldUInt32(v => _model.PEHeadersOptions.Win32VersionValue = v);
        SizeOfStackReserve = FieldUInt64(v => _model.PEHeadersOptions.SizeOfStackReserve = v);
        SizeOfStackCommit = FieldUInt64(v => _model.PEHeadersOptions.SizeOfStackCommit = v);
        SizeOfHeapReserve = FieldUInt64(v => _model.PEHeadersOptions.SizeOfHeapReserve = v);
        SizeOfHeapCommit = FieldUInt64(v => _model.PEHeadersOptions.SizeOfHeapCommit = v);
        LoaderFlags = FieldUInt32(v => _model.PEHeadersOptions.LoaderFlags = v);
        NumberOfRvaAndSizes = FieldUInt32(v => _model.PEHeadersOptions.NumberOfRvaAndSizes = v);
        ReloadFromModel();
    }

    private NumericFieldViewModel<uint?> FieldUInt32(Action<uint?> set)
    {
        NumericFieldViewModel<uint?>? field = null;
        field = new NumericFieldViewModel<uint?>(
            text => { var r = NumericFieldParsers.UInt32()(text); return (r.Value, r.Error); },
            () => { if (field is not null) set(field.Value); _owner.NotifyValidationChanged(); });
        return field;
    }

    private NumericFieldViewModel<ushort?> FieldUInt16(Action<ushort?> set)
    {
        NumericFieldViewModel<ushort?>? field = null;
        field = new NumericFieldViewModel<ushort?>(
            text => { var r = NumericFieldParsers.UInt16()(text); return (r.Value, r.Error); },
            () => { if (field is not null) set(field.Value); _owner.NotifyValidationChanged(); });
        return field;
    }

    private NumericFieldViewModel<byte?> FieldByte(Action<byte?> set)
    {
        NumericFieldViewModel<byte?>? field = null;
        field = new NumericFieldViewModel<byte?>(
            text => { var r = NumericFieldParsers.Byte()(text); return (r.Value, r.Error); },
            () => { if (field is not null) set(field.Value); _owner.NotifyValidationChanged(); });
        return field;
    }

    private NumericFieldViewModel<ulong?> FieldUInt64(Action<ulong?> set)
    {
        NumericFieldViewModel<ulong?>? field = null;
        field = new NumericFieldViewModel<ulong?>(
            text => { var r = NumericFieldParsers.UInt64()(text); return (r.Value, r.Error); },
            () => { if (field is not null) set(field.Value); _owner.NotifyValidationChanged(); });
        return field;
    }

    public IReadOnlyList<string> MachineItems { get; }
    public IReadOnlyList<string> SubsystemItems { get; }

    public int MachineIndex
    {
        get
        {
            var machine = _model.PEHeadersOptions.Machine ?? _defaultMachine;
            var index = Array.IndexOf(Machines, machine);
            return index < 0 ? 0 : index;
        }
        set
        {
            if (value < 0 || value >= Machines.Length)
                return;
            var machine = Machines[value];
            if (_model.PEHeadersOptions.Machine == machine)
                return;
            _model.PEHeadersOptions.Machine = machine;
            if (_model.PEHeadersOptions.Characteristics is { } chars)
                _model.PEHeadersOptions.Characteristics = CharacteristicsHelper.GetCharacteristics(chars, machine);
            OnPropertyChanged();
            RaiseAllCharacteristics();
            _owner.NotifyValidationChanged();
        }
    }

    public int SubsystemIndex
    {
        get
        {
            var subsystem = _model.PEHeadersOptions.Subsystem ?? _defaultSubsystem;
            var index = Array.IndexOf(Subsystems, subsystem);
            return index < 0 ? 0 : index;
        }
        set
        {
            if (value < 0 || value >= Subsystems.Length)
                return;
            var subsystem = Subsystems[value];
            if (_model.PEHeadersOptions.Subsystem == subsystem)
                return;
            _model.PEHeadersOptions.Subsystem = subsystem;
            OnPropertyChanged();
            _owner.NotifyValidationChanged();
        }
    }

    internal void ApplyModuleKind(ModuleKind kind)
    {
        var subsystem = kind == ModuleKind.Windows ? Subsystem.WindowsGui : Subsystem.WindowsCui;
        _model.PEHeadersOptions.Subsystem = subsystem;
        if (_model.PEHeadersOptions.Characteristics is { } chars)
            _model.PEHeadersOptions.Characteristics = CharacteristicsHelper.GetCharacteristics(chars, kind);
        OnPropertyChanged(nameof(SubsystemIndex));
        OnPropertyChanged(nameof(Characteristics));
        RaiseAllCharacteristics();
        _owner.NotifyValidationChanged();
    }

    public Characteristics? Characteristics
    {
        get => _model.PEHeadersOptions.Characteristics;
        set
        {
            if (_model.PEHeadersOptions.Characteristics == value)
                return;
            _model.PEHeadersOptions.Characteristics = value;
            OnPropertyChanged();
            RaiseAllCharacteristics();
            _owner.NotifyValidationChanged();
        }
    }

    public DllCharacteristics? DllCharacteristics
    {
        get => _model.PEHeadersOptions.DllCharacteristics;
        set
        {
            if (_model.PEHeadersOptions.DllCharacteristics == value)
                return;
            _model.PEHeadersOptions.DllCharacteristics = value;
            OnPropertyChanged();
            RaiseAllDllCharacteristics();
            _owner.NotifyValidationChanged();
        }
    }

    private bool? GetCharacteristic(Characteristics flag)
    {
        var chars = _model.PEHeadersOptions.Characteristics;
        return chars is null ? null : (chars.Value & flag) != 0;
    }

    private void SetCharacteristic(Characteristics flag, bool? value)
    {
        var chars = _model.PEHeadersOptions.Characteristics ?? 0;
        if (value ?? false)
            chars |= flag;
        else
            chars &= ~flag;
        Characteristics = chars;
    }

    private bool? GetDllCharacteristic(DllCharacteristics flag)
    {
        var chars = _model.PEHeadersOptions.DllCharacteristics;
        return chars is null ? null : (chars.Value & flag) != 0;
    }

    private void SetDllCharacteristic(DllCharacteristics flag, bool? value)
    {
        var chars = _model.PEHeadersOptions.DllCharacteristics ?? 0;
        if (value ?? false)
            chars |= flag;
        else
            chars &= ~flag;
        DllCharacteristics = chars;
    }

    private void RaiseAllCharacteristics()
    {
        OnPropertyChanged(nameof(RelocsStripped));
        OnPropertyChanged(nameof(ExecutableImage));
        OnPropertyChanged(nameof(LineNumsStripped));
        OnPropertyChanged(nameof(LocalSymsStripped));
        OnPropertyChanged(nameof(AggressiveWsTrim));
        OnPropertyChanged(nameof(LargeAddressAware));
        OnPropertyChanged(nameof(CharacteristicsReserved1));
        OnPropertyChanged(nameof(BytesReversedLo));
        OnPropertyChanged(nameof(Bit32Machine));
        OnPropertyChanged(nameof(DebugStripped));
        OnPropertyChanged(nameof(RemovableRunFromSwap));
        OnPropertyChanged(nameof(NetRunFromSwap));
        OnPropertyChanged(nameof(System));
        OnPropertyChanged(nameof(Dll));
        OnPropertyChanged(nameof(UpSystemOnly));
        OnPropertyChanged(nameof(BytesReversedHi));
    }

    private void RaiseAllDllCharacteristics()
    {
        OnPropertyChanged(nameof(DllCharacteristicsReserved1));
        OnPropertyChanged(nameof(DllCharacteristicsReserved2));
        OnPropertyChanged(nameof(DllCharacteristicsReserved3));
        OnPropertyChanged(nameof(DllCharacteristicsReserved4));
        OnPropertyChanged(nameof(DllCharacteristicsReserved5));
        OnPropertyChanged(nameof(HighEntropyVA));
        OnPropertyChanged(nameof(DynamicBase));
        OnPropertyChanged(nameof(ForceIntegrity));
        OnPropertyChanged(nameof(NxCompat));
        OnPropertyChanged(nameof(NoIsolation));
        OnPropertyChanged(nameof(NoSeh));
        OnPropertyChanged(nameof(NoBind));
        OnPropertyChanged(nameof(AppContainer));
        OnPropertyChanged(nameof(WdmDriver));
        OnPropertyChanged(nameof(GuardCf));
        OnPropertyChanged(nameof(TerminalServerAware));
    }

    public bool? RelocsStripped { get => GetCharacteristic(dnlib.PE.Characteristics.RelocsStripped); set => SetCharacteristic(dnlib.PE.Characteristics.RelocsStripped, value); }
    public bool? ExecutableImage { get => GetCharacteristic(dnlib.PE.Characteristics.ExecutableImage); set => SetCharacteristic(dnlib.PE.Characteristics.ExecutableImage, value); }
    public bool? LineNumsStripped { get => GetCharacteristic(dnlib.PE.Characteristics.LineNumsStripped); set => SetCharacteristic(dnlib.PE.Characteristics.LineNumsStripped, value); }
    public bool? LocalSymsStripped { get => GetCharacteristic(dnlib.PE.Characteristics.LocalSymsStripped); set => SetCharacteristic(dnlib.PE.Characteristics.LocalSymsStripped, value); }
    public bool? AggressiveWsTrim { get => GetCharacteristic(dnlib.PE.Characteristics.AggressiveWsTrim); set => SetCharacteristic(dnlib.PE.Characteristics.AggressiveWsTrim, value); }
    public bool? LargeAddressAware { get => GetCharacteristic(dnlib.PE.Characteristics.LargeAddressAware); set => SetCharacteristic(dnlib.PE.Characteristics.LargeAddressAware, value); }
    public bool? CharacteristicsReserved1 { get => GetCharacteristic(dnlib.PE.Characteristics.Reserved1); set => SetCharacteristic(dnlib.PE.Characteristics.Reserved1, value); }
    public bool? BytesReversedLo { get => GetCharacteristic(dnlib.PE.Characteristics.BytesReversedLo); set => SetCharacteristic(dnlib.PE.Characteristics.BytesReversedLo, value); }
    public bool? Bit32Machine { get => GetCharacteristic(dnlib.PE.Characteristics.Bit32Machine); set => SetCharacteristic(dnlib.PE.Characteristics.Bit32Machine, value); }
    public bool? DebugStripped { get => GetCharacteristic(dnlib.PE.Characteristics.DebugStripped); set => SetCharacteristic(dnlib.PE.Characteristics.DebugStripped, value); }
    public bool? RemovableRunFromSwap { get => GetCharacteristic(dnlib.PE.Characteristics.RemovableRunFromSwap); set => SetCharacteristic(dnlib.PE.Characteristics.RemovableRunFromSwap, value); }
    public bool? NetRunFromSwap { get => GetCharacteristic(dnlib.PE.Characteristics.NetRunFromSwap); set => SetCharacteristic(dnlib.PE.Characteristics.NetRunFromSwap, value); }
    public bool? System { get => GetCharacteristic(dnlib.PE.Characteristics.System); set => SetCharacteristic(dnlib.PE.Characteristics.System, value); }
    public bool? Dll { get => GetCharacteristic(dnlib.PE.Characteristics.Dll); set => SetCharacteristic(dnlib.PE.Characteristics.Dll, value); }
    public bool? UpSystemOnly { get => GetCharacteristic(dnlib.PE.Characteristics.UpSystemOnly); set => SetCharacteristic(dnlib.PE.Characteristics.UpSystemOnly, value); }
    public bool? BytesReversedHi { get => GetCharacteristic(dnlib.PE.Characteristics.BytesReversedHi); set => SetCharacteristic(dnlib.PE.Characteristics.BytesReversedHi, value); }

    public bool? DllCharacteristicsReserved1 { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved1); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved1, value); }
    public bool? DllCharacteristicsReserved2 { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved2); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved2, value); }
    public bool? DllCharacteristicsReserved3 { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved3); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved3, value); }
    public bool? DllCharacteristicsReserved4 { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved4); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved4, value); }
    public bool? DllCharacteristicsReserved5 { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved5); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.Reserved5, value); }
    public bool? HighEntropyVA { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.HighEntropyVA); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.HighEntropyVA, value); }
    public bool? DynamicBase { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.DynamicBase); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.DynamicBase, value); }
    public bool? ForceIntegrity { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.ForceIntegrity); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.ForceIntegrity, value); }
    public bool? NxCompat { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.NxCompat); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.NxCompat, value); }
    public bool? NoIsolation { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.NoIsolation); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.NoIsolation, value); }
    public bool? NoSeh { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.NoSeh); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.NoSeh, value); }
    public bool? NoBind { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.NoBind); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.NoBind, value); }
    public bool? AppContainer { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.AppContainer); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.AppContainer, value); }
    public bool? WdmDriver { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.WdmDriver); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.WdmDriver, value); }
    public bool? GuardCf { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.GuardCf); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.GuardCf, value); }
    public bool? TerminalServerAware { get => GetDllCharacteristic(dnlib.PE.DllCharacteristics.TerminalServerAware); set => SetDllCharacteristic(dnlib.PE.DllCharacteristics.TerminalServerAware, value); }

    public NumericFieldViewModel<uint?> TimeDateStamp { get; }
    public NumericFieldViewModel<uint?> PointerToSymbolTable { get; }
    public NumericFieldViewModel<uint?> NumberOfSymbols { get; }
    public NumericFieldViewModel<byte?> MajorLinkerVersion { get; }
    public NumericFieldViewModel<byte?> MinorLinkerVersion { get; }
    public NumericFieldViewModel<ulong?> ImageBase { get; }
    public NumericFieldViewModel<uint?> SectionAlignment { get; }
    public NumericFieldViewModel<uint?> FileAlignment { get; }
    public NumericFieldViewModel<ushort?> MajorOperatingSystemVersion { get; }
    public NumericFieldViewModel<ushort?> MinorOperatingSystemVersion { get; }
    public NumericFieldViewModel<ushort?> MajorImageVersion { get; }
    public NumericFieldViewModel<ushort?> MinorImageVersion { get; }
    public NumericFieldViewModel<ushort?> MajorSubsystemVersion { get; }
    public NumericFieldViewModel<ushort?> MinorSubsystemVersion { get; }
    public NumericFieldViewModel<uint?> Win32VersionValue { get; }
    public NumericFieldViewModel<ulong?> SizeOfStackReserve { get; }
    public NumericFieldViewModel<ulong?> SizeOfStackCommit { get; }
    public NumericFieldViewModel<ulong?> SizeOfHeapReserve { get; }
    public NumericFieldViewModel<ulong?> SizeOfHeapCommit { get; }
    public NumericFieldViewModel<uint?> LoaderFlags { get; }
    public NumericFieldViewModel<uint?> NumberOfRvaAndSizes { get; }

    private IEnumerable<NumericFieldViewModelBase> AllFields()
    {
        yield return new FieldAdapter<uint?>(TimeDateStamp);
        yield return new FieldAdapter<uint?>(PointerToSymbolTable);
        yield return new FieldAdapter<uint?>(NumberOfSymbols);
        yield return new FieldAdapter<byte?>(MajorLinkerVersion);
        yield return new FieldAdapter<byte?>(MinorLinkerVersion);
        yield return new FieldAdapter<ulong?>(ImageBase);
        yield return new FieldAdapter<uint?>(SectionAlignment);
        yield return new FieldAdapter<uint?>(FileAlignment);
        yield return new FieldAdapter<ushort?>(MajorOperatingSystemVersion);
        yield return new FieldAdapter<ushort?>(MinorOperatingSystemVersion);
        yield return new FieldAdapter<ushort?>(MajorImageVersion);
        yield return new FieldAdapter<ushort?>(MinorImageVersion);
        yield return new FieldAdapter<ushort?>(MajorSubsystemVersion);
        yield return new FieldAdapter<ushort?>(MinorSubsystemVersion);
        yield return new FieldAdapter<uint?>(Win32VersionValue);
        yield return new FieldAdapter<ulong?>(SizeOfStackReserve);
        yield return new FieldAdapter<ulong?>(SizeOfStackCommit);
        yield return new FieldAdapter<ulong?>(SizeOfHeapReserve);
        yield return new FieldAdapter<ulong?>(SizeOfHeapCommit);
        yield return new FieldAdapter<uint?>(LoaderFlags);
        yield return new FieldAdapter<uint?>(NumberOfRvaAndSizes);
    }

    private abstract class NumericFieldViewModelBase
    {
        public abstract bool HasError { get; }
        public abstract string? ErrorMessage { get; }
    }

    private sealed class FieldAdapter<T> : NumericFieldViewModelBase
    {
        private readonly NumericFieldViewModel<T> _field;
        public FieldAdapter(NumericFieldViewModel<T> field) => _field = field;
        public override bool HasError => _field.HasError;
        public override string? ErrorMessage => _field.ErrorMessage;
    }

    public bool HasError => AllFields().Any(f => f.HasError);
    public string? FirstError => AllFields().Select(f => f.ErrorMessage).FirstOrDefault(e => !string.IsNullOrEmpty(e));

    public void ReloadFromModel()
    {
        var pe = _model.PEHeadersOptions;
        TimeDateStamp.SetValue(pe.TimeDateStamp);
        PointerToSymbolTable.SetValue(pe.PointerToSymbolTable);
        NumberOfSymbols.SetValue(pe.NumberOfSymbols);
        MajorLinkerVersion.SetValue(pe.MajorLinkerVersion);
        MinorLinkerVersion.SetValue(pe.MinorLinkerVersion);
        ImageBase.SetValue(pe.ImageBase);
        SectionAlignment.SetValue(pe.SectionAlignment);
        FileAlignment.SetValue(pe.FileAlignment);
        MajorOperatingSystemVersion.SetValue(pe.MajorOperatingSystemVersion);
        MinorOperatingSystemVersion.SetValue(pe.MinorOperatingSystemVersion);
        MajorImageVersion.SetValue(pe.MajorImageVersion);
        MinorImageVersion.SetValue(pe.MinorImageVersion);
        MajorSubsystemVersion.SetValue(pe.MajorSubsystemVersion);
        MinorSubsystemVersion.SetValue(pe.MinorSubsystemVersion);
        Win32VersionValue.SetValue(pe.Win32VersionValue);
        SizeOfStackReserve.SetValue(pe.SizeOfStackReserve);
        SizeOfStackCommit.SetValue(pe.SizeOfStackCommit);
        SizeOfHeapReserve.SetValue(pe.SizeOfHeapReserve);
        SizeOfHeapCommit.SetValue(pe.SizeOfHeapCommit);
        LoaderFlags.SetValue(pe.LoaderFlags);
        NumberOfRvaAndSizes.SetValue(pe.NumberOfRvaAndSizes);
        OnPropertyChanged(nameof(MachineIndex));
        OnPropertyChanged(nameof(SubsystemIndex));
        OnPropertyChanged(nameof(Characteristics));
        OnPropertyChanged(nameof(DllCharacteristics));
        RaiseAllCharacteristics();
        RaiseAllDllCharacteristics();
        OnPropertyChanged(nameof(HasError));
    }
}

internal static class CharacteristicsHelper
{
    public static Characteristics GetCharacteristics(Characteristics characteristics, ModuleKind moduleKind)
    {
        if (moduleKind == ModuleKind.Dll || moduleKind == ModuleKind.NetModule)
            characteristics |= dnlib.PE.Characteristics.Dll;
        else
            characteristics &= ~dnlib.PE.Characteristics.Dll;
        return characteristics;
    }

    public static Characteristics GetCharacteristics(Characteristics characteristics, Machine machine)
    {
        if (machine.Is64Bit())
        {
            characteristics &= ~dnlib.PE.Characteristics.Bit32Machine;
            characteristics |= dnlib.PE.Characteristics.LargeAddressAware;
        }
        else
        {
            characteristics |= dnlib.PE.Characteristics.Bit32Machine;
        }
        return characteristics;
    }
}
