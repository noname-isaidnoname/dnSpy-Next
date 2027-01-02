// GPLv3-compatible classic dnSpy logic contract additions (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com). Only the surface needed by classic extensions
// and the reflection host is provided.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using dnlib.DotNet;

namespace dnSpy.Contracts.Text
{
    public static class NameUtilities
    {
        [return: NotNullIfNotNull(nameof(n))]
        public static string? CleanName(string? n)
        {
            if (n is null)
                return n;
            const int MAX_LEN = 0x100;
            if (n.Length > MAX_LEN)
                n = n.Substring(0, MAX_LEN);
            var sb = new StringBuilder(n.Length);
            for (int i = 0; i < n.Length; i++)
            {
                var c = n[i];
                if (c < 0x20)
                    c = '_';
                sb.Append(c);
            }
            return sb.ToString();
        }

        [return: NotNullIfNotNull(nameof(id))]
        public static string? CleanIdentifier(string? id)
        {
            if (id is null)
                return id;
            id = LegacyTextEscapingCompat.EscapeIdentifier(id, false);
            return CleanName(id);
        }
    }

    internal static class LegacyTextEscapingCompat
    {
        public static string EscapeIdentifier(string? id, bool allowSpaces) => dnSpy.Contracts.Decompiler.IdentifierEscaper.Escape(id, allowSpaces);
    }

    public sealed class Indenter
    {
        private readonly int _indentSize;
        private readonly int _tabSize;
        private readonly bool _useTabs;
        private readonly List<string?> _cachedStrings;
        private StringBuilder? _sb;
        private int _indentLevel;

        public string String => GetIndentString(_indentLevel);

        public Indenter(int indentSize, int tabSize, bool useTabs)
        {
            if (indentSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(indentSize));
            if (tabSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(tabSize));
            _indentSize = indentSize;
            _tabSize = tabSize;
            _useTabs = useTabs;
            _cachedStrings = new List<string?>();
        }

        public void IncreaseIndent() => _indentLevel++;
        public void DecreaseIndent()
        {
            if (_indentLevel == 0)
                throw new InvalidOperationException();
            _indentLevel--;
        }

        private string GetIndentString(int level)
        {
            while (_cachedStrings.Count <= level)
                _cachedStrings.Add(null);
            var s = _cachedStrings[level];
            if (s is not null)
                return s;
            s = CreateIndentString(level);
            _cachedStrings[level] = s;
            return s;
        }

        private string CreateIndentString(int level)
        {
            int totalChars = level * _indentSize;
            if (!_useTabs)
                return new string(' ', totalChars);
            int tabs = totalChars / _tabSize;
            int spaces = totalChars % _tabSize;
            if (spaces == 0)
                return new string('\t', tabs);
            _sb ??= new StringBuilder();
            _sb.Append('\t', tabs);
            _sb.Append(' ', spaces);
            var s = _sb.ToString();
            _sb.Clear();
            return s;
        }

        public void Reset()
        {
            _indentLevel = 0;
            _cachedStrings.Clear();
        }
    }

    public static class ITextColorWriterExtensions
    {
        public static T WriteLine<T>(this T output) where T : ITextColorWriter
        {
            output.Write(BoxedTextColor.Text, Environment.NewLine);
            return output;
        }

        public static T WriteSpace<T>(this T output) where T : ITextColorWriter
        {
            output.Write(BoxedTextColor.Text, " ");
            return output;
        }

        public static T WriteCommaSpace<T>(this T output) where T : ITextColorWriter
        {
            output.Write(BoxedTextColor.Punctuation, ",");
            output.WriteSpace();
            return output;
        }

        public static T Write<T>(this T output, Version? version) where T : ITextColorWriter
        {
            if (version is null)
                output.Write(BoxedTextColor.Error, "?.?.?.?");
            else
            {
                output.Write(BoxedTextColor.Number, version.Major.ToString());
                output.Write(BoxedTextColor.Number, ".");
                output.Write(BoxedTextColor.Number, version.Minor.ToString());
                output.Write(BoxedTextColor.Number, ".");
                output.Write(BoxedTextColor.Number, version.Build.ToString());
                output.Write(BoxedTextColor.Number, ".");
                output.Write(BoxedTextColor.Number, version.Revision.ToString());
            }
            return output;
        }

        public static T Write<T>(this T output, IAssembly? asm) where T : ITextColorWriter
        {
            if (asm is null)
                return output;
            var asmDef = asm as AssemblyDef;
            bool isExe = asmDef is not null &&
                asmDef.ManifestModule is not null &&
                (asmDef.ManifestModule.Characteristics & dnlib.PE.Characteristics.Dll) == 0;
            output.Write(isExe ? BoxedTextColor.AssemblyExe : BoxedTextColor.Assembly, asm.Name);

            output.WriteCommaSpace();
            output.Write(BoxedTextColor.InstanceProperty, "Version");
            output.Write(BoxedTextColor.Operator, "=");
            output.Write(asm.Version);

            output.WriteCommaSpace();
            output.Write(BoxedTextColor.InstanceProperty, "Culture");
            output.Write(BoxedTextColor.Operator, "=");
            output.Write(BoxedTextColor.EnumField, UTF8String.IsNullOrEmpty(asm.Culture) ? "neutral" : asm.Culture.String);

            output.WriteCommaSpace();
            var publicKey = PublicKeyBase.ToPublicKeyToken(asm.PublicKeyOrToken);
            output.Write(BoxedTextColor.InstanceProperty, publicKey is null || publicKey is PublicKeyToken ? "PublicKeyToken" : "PublicKey");
            output.Write(BoxedTextColor.Operator, "=");
            if (publicKey is null || PublicKeyBase.IsNullOrEmpty2(publicKey))
                output.Write(BoxedTextColor.Keyword, "null");
            else
                output.Write(BoxedTextColor.Number, publicKey.ToString());

            if ((asm.Attributes & AssemblyAttributes.Retargetable) != 0)
            {
                output.WriteCommaSpace();
                output.Write(BoxedTextColor.InstanceProperty, "Retargetable");
                output.Write(BoxedTextColor.Operator, "=");
                output.Write(BoxedTextColor.EnumField, "Yes");
            }

            if ((asm.Attributes & AssemblyAttributes.ContentType_Mask) == AssemblyAttributes.ContentType_WindowsRuntime)
            {
                output.WriteCommaSpace();
                output.Write(BoxedTextColor.InstanceProperty, "ContentType");
                output.Write(BoxedTextColor.Operator, "=");
                output.Write(BoxedTextColor.EnumField, "WindowsRuntime");
            }
            return output;
        }

        public static T WriteNamespace<T>(this T output, string? @namespace) where T : ITextColorWriter
        {
            if (@namespace is null)
                return output;
            if (@namespace.Length == 0)
                output.Write(BoxedTextColor.Punctuation, "-");
            else
            {
                var parts = @namespace.Split('.');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0)
                        output.Write(BoxedTextColor.Operator, ".");
                    output.Write(BoxedTextColor.Namespace, LegacyTextEscapingCompat.EscapeIdentifier(parts[i], false));
                }
            }
            return output;
        }

        public static T WriteModule<T>(this T output, string name) where T : ITextColorWriter
        {
            output.Write(BoxedTextColor.AssemblyModule, NameUtilities.CleanName(name));
            return output;
        }

        public static T WriteFilename<T>(this T output, string? filename) where T : ITextColorWriter
        {
            if (filename is null)
                return output;
            filename = NameUtilities.CleanName(filename)!;
            var s = filename.Replace('\\', '/');
            var parts = s.Split('/');
            int slashIndex = 0;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                output.Write(BoxedTextColor.DirectoryPart, parts[i]);
                slashIndex += parts[i].Length;
                output.Write(BoxedTextColor.Text, filename[slashIndex].ToString());
                slashIndex++;
            }
            var fn = parts[parts.Length - 1];
            int index = fn.LastIndexOf('.');
            if (index < 0)
                output.Write(BoxedTextColor.FileNameNoExtension, fn);
            else
            {
                string ext = fn.Substring(index + 1);
                fn = fn.Substring(0, index);
                output.Write(BoxedTextColor.FileNameNoExtension, fn);
                output.Write(BoxedTextColor.Text, ".");
                output.Write(BoxedTextColor.FileExtension, ext);
            }
            return output;
        }

        public static T WriteFilenameIdentifier<T>(this T output, string? filename) where T : ITextColorWriter
        {
            if (filename is null)
                return output;
            var s = filename.Replace('\\', '/');
            var parts = s.Split('/');
            int slashIndex = 0;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                output.Write(BoxedTextColor.DirectoryPart, LegacyTextEscapingCompat.EscapeIdentifier(parts[i], true));
                slashIndex += parts[i].Length;
                output.Write(BoxedTextColor.Text, filename[slashIndex].ToString());
                slashIndex++;
            }
            var fn = parts[parts.Length - 1];
            int index = fn.LastIndexOf('.');
            if (index < 0)
                output.Write(BoxedTextColor.FileNameNoExtension, LegacyTextEscapingCompat.EscapeIdentifier(fn, true));
            else
            {
                string ext = fn.Substring(index + 1);
                fn = fn.Substring(0, index);
                output.Write(BoxedTextColor.FileNameNoExtension, LegacyTextEscapingCompat.EscapeIdentifier(fn, true));
                output.Write(BoxedTextColor.Text, ".");
                output.Write(BoxedTextColor.FileExtension, ext);
            }
            return output;
        }
    }
}

namespace dnSpy.Contracts.Decompiler
{
    public enum DecompilationType { PartialType, AssemblyInfo, TypeMethods }

    public static class IdentifierEscaper
    {
        public const string EMPTY_NAME = "<<EMPTY_NAME>>";
        public const int MAX_IDENTIFIER_LENGTH = 512;

        public static string Escape(string? id) => Escape(id, false);
        public static string Escape(string? id, bool allowSpaces) => Escape(id, MAX_IDENTIFIER_LENGTH, allowSpaces);
        public static string Escape(string? id, int maxLength, bool allowSpaces)
        {
            if (string.IsNullOrEmpty(id))
                return EMPTY_NAME;
            var sb = new StringBuilder(id!.Length);
            foreach (var c in id)
            {
                if (IsValidChar(c, allowSpaces))
                    sb.Append(c);
                else
                    sb.Append('_');
            }
            if (sb.Length == 0)
                return EMPTY_NAME;
            return sb.Length > maxLength ? sb.ToString(0, Math.Max(1, maxLength)) : sb.ToString();
        }
        public static bool IsValidChar(char c, bool allowSpaces) =>
            char.IsLetterOrDigit(c) || c == '_' || (allowSpaces && c == ' ');
        public static string Truncate(string? id) => Truncate(id, MAX_IDENTIFIER_LENGTH);
        public static string Truncate(string? id, int maxLength)
        {
            id ??= "";
            return id.Length > maxLength ? id.Substring(0, Math.Max(0, maxLength)) : id;
        }
    }
}
