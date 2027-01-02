// GPLv3-compatible classic dnSpy metadata contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.ComponentModel;
using System.ComponentModel.Composition;
using dnlib.DotNet;

namespace dnSpy.Contracts.Metadata
{
    public readonly struct ModuleId : IEquatable<ModuleId>
    {
        public static readonly StringComparer AssemblyNameComparer = StringComparer.OrdinalIgnoreCase;
        public static readonly StringComparer ModuleNameComparer = StringComparer.OrdinalIgnoreCase;

        [Flags]
        private enum Flags : byte
        {
            None = 0,
            IsDynamic = 1,
            IsInMemory = 2,
            ModuleNameOnly = 4,
        }

        private readonly string? _asmFullName;
        private readonly string? _moduleName;
        private readonly Flags _flags;

        public string? AssemblyFullName => _asmFullName;
        public string? ModuleName => _moduleName;
        public bool IsDynamic => (_flags & Flags.IsDynamic) != 0;
        public bool IsInMemory => (_flags & Flags.IsInMemory) != 0;
        public bool ModuleNameOnly => (_flags & Flags.ModuleNameOnly) != 0;

        private ModuleId(string? asmFullName, string? moduleName, bool isDynamic, bool isInMemory, bool moduleNameOnly)
        {
            _asmFullName = asmFullName;
            _moduleName = moduleName;
            _flags = (isDynamic ? Flags.IsDynamic : 0) | (isInMemory ? Flags.IsInMemory : 0) | (moduleNameOnly ? Flags.ModuleNameOnly : 0);
        }

        public static ModuleId Create(string? asmFullName) =>
            new(asmFullName ?? string.Empty, string.Empty, false, false, false);

        public static ModuleId Create(string? asmFullName, string? moduleName, bool isDynamic, bool isInMemory, bool moduleNameOnly) =>
            new(asmFullName ?? string.Empty, moduleName ?? string.Empty, isDynamic, isInMemory, moduleNameOnly);

        public static ModuleId Create(ModuleDef module, bool isDynamic, bool isInMemory) =>
            Create(module.Assembly?.FullName, module.Name?.String, isDynamic, isInMemory, false);

        public static ModuleId CreateFromFile(ModuleDef module) =>
            Create(module.Assembly?.FullName, module.Location ?? module.Name?.String, false, false, false);

        public static ModuleId CreateInMemory(ModuleDef module) =>
            Create(module.Assembly?.FullName, module.Name?.String, false, true, false);

        public static implicit operator ModuleId(string asmFullName) => Create(asmFullName);

        public string GetFullName() => ModuleNameOnly ? (_moduleName ?? string.Empty) : (string.IsNullOrEmpty(_moduleName) ? (_asmFullName ?? string.Empty) : (_asmFullName ?? string.Empty) + "|" + _moduleName);

        public bool Equals(ModuleId other) =>
            _flags == other._flags &&
            AssemblyNameComparer.Equals(_asmFullName, other._asmFullName) &&
            ModuleNameComparer.Equals(_moduleName, other._moduleName);

        public override bool Equals(object? obj) => obj is ModuleId other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(
            _asmFullName is null ? 0 : AssemblyNameComparer.GetHashCode(_asmFullName),
            _moduleName is null ? 0 : ModuleNameComparer.GetHashCode(_moduleName), _flags);
        public static bool operator ==(ModuleId left, ModuleId right) => left.Equals(right);
        public static bool operator !=(ModuleId left, ModuleId right) => !left.Equals(right);
        public override string ToString() => GetFullName();
    }

    public readonly struct ModuleTokenId : IEquatable<ModuleTokenId>
    {
        private readonly ModuleId _module;
        private readonly uint _token;
        public ModuleId Module => _module;
        public uint Token => _token;

        public ModuleTokenId(ModuleId module, int token)
        {
            _module = module;
            _token = unchecked((uint)token);
        }

        public ModuleTokenId(ModuleId module, uint token)
        {
            _module = module;
            _token = token;
        }

        public ModuleTokenId(ModuleId module, MDToken token)
        {
            _module = module;
            _token = token.Raw;
        }

        public bool Equals(ModuleTokenId other) => _module.Equals(other._module) && _token == other._token;
        public override bool Equals(object? obj) => obj is ModuleTokenId other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(_module, _token);
        public static bool operator ==(ModuleTokenId left, ModuleTokenId right) => left.Equals(right);
        public static bool operator !=(ModuleTokenId left, ModuleTokenId right) => !left.Equals(right);
        public override string ToString() => $"{_module} 0x{_token:X8}";
    }

    public interface IModuleIdProvider
    {
        ModuleId Create(ModuleDef module);
    }

    public interface IModuleIdFactory
    {
        ModuleId? Create(ModuleDef module);
    }

    public interface IModuleIdFactoryProvider
    {
        IModuleIdFactory Create();
    }

    public interface IModuleIdFactoryProviderMetadata
    {
        double Order { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportModuleIdFactoryProviderAttribute : ExportAttribute, IModuleIdFactoryProviderMetadata
    {
        public ExportModuleIdFactoryProviderAttribute() : base(typeof(IModuleIdFactoryProvider)) => Order = double.MaxValue;
        public ExportModuleIdFactoryProviderAttribute(double order) : base(typeof(IModuleIdFactoryProvider)) => Order = order;
        public double Order { get; set; }
    }
}

namespace dnSpy.Contracts.DnSpy.Metadata
{
    public readonly struct RuntimeAssemblyResolverResult
    {
        public dnlib.DotNet.IAssembly? Assembly { get; }
        public dnlib.DotNet.ModuleDef? Module { get; }
        public System.Func<(byte[]? filedata, bool isFileLayout)>? GetFileData { get; }
        public string? Filename { get; }
        private RuntimeAssemblyResolverResult(dnlib.DotNet.IAssembly? assembly, dnlib.DotNet.ModuleDef? module, System.Func<(byte[]? filedata, bool isFileLayout)>? getFileData, string? filename)
        {
            Assembly = assembly;
            Module = module;
            GetFileData = getFileData;
            Filename = filename;
        }
        public static RuntimeAssemblyResolverResult Create(string filename) => new(null, null, null, filename);
        public static RuntimeAssemblyResolverResult Create(System.Func<(byte[]? filedata, bool isFileLayout)> getFileData, string? filename) =>
            new(null, null, getFileData ?? throw new ArgumentNullException(nameof(getFileData)), filename);
        public static RuntimeAssemblyResolverResult Create(dnlib.DotNet.IAssembly assembly, dnlib.DotNet.ModuleDef? module) => new(assembly, module, null, module?.Location);
    }

    public interface IRuntimeAssemblyResolver
    {
        RuntimeAssemblyResolverResult? Resolve(IAssembly assembly, ModuleDef? sourceModule);
    }

    public interface IRuntimeAssemblyResolverMetadata
    {
        double Order { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportRuntimeAssemblyResolverAttribute : ExportAttribute, IRuntimeAssemblyResolverMetadata
    {
        public ExportRuntimeAssemblyResolverAttribute() : base(typeof(IRuntimeAssemblyResolver)) => Order = double.MaxValue;
        public ExportRuntimeAssemblyResolverAttribute(double order) : base(typeof(IRuntimeAssemblyResolver)) => Order = order;
        public double Order { get; set; }
    }
}
