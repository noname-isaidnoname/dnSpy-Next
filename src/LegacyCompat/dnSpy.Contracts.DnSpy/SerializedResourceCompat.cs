// GPLv3-compatible classic dnSpy contract shims adapted from dnSpy
// (Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using dnlib.DotNet;
using dnlib.DotNet.Resources;

namespace dnSpy.Contracts.Documents.TreeView.Resources
{
    /// <summary>Resource image utils.</summary>
    public static class ImageResourceUtilities
    {
        /// <summary>Creates an <see cref="ImageSource"/> from raw image bytes.</summary>
        public static ImageSource CreateImageSource(byte[] data)
        {
            if (data is null)
                throw new ArgumentNullException(nameof(data));
            // Check if CUR
            if (data.Length >= 4 && BitConverter.ToUInt32(data, 0) == 0x00020000) {
                try {
                    data[2] = 1;
                    return CreateImageSource2(data);
                }
                finally {
                    data[2] = 2;
                }
            }
            return CreateImageSource2(data);
        }

        static ImageSource CreateImageSource2(byte[] data)
        {
            var bimg = new BitmapImage();
            bimg.BeginInit();
            bimg.StreamSource = new MemoryStream(data);
            bimg.EndInit();
            return bimg;
        }
    }

    /// <summary>Serialization utilities for BinaryFormatter.</summary>
    public static class SerializationUtilities
    {
        /// <summary>Extracts a byte array field from a serialized object.</summary>
        public static byte[]? DeserializeToByteArray(byte[] data, string typeName, string fieldName, bool ignoreCase = false)
        {
            if (data is null || typeName is null || fieldName is null)
                return null;
            try {
                return NrbfPayloadReader.ReadRootByteArray(data, typeName, fieldName, ignoreCase);
            }
            catch {
                return null;
            }
        }

        /// <summary>Serializes an icon.</summary>
        public static byte[] SerializeIcon(byte[] data, System.Drawing.Size size, string assemblyName)
        {
            ArgumentNullException.ThrowIfNull(data);
            using var memoryStream = new MemoryStream();
            using var writer = new BinaryWriter(memoryStream);

            const int libraryId = 2;
            const int arrayId = 3;

            WriteSerializationHeader(writer);
            WriteBinaryLibrary(writer, libraryId, assemblyName);

            // ClassWithMembersAndTypes
            writer.Write((byte)0x5);
            {
                // ClassInfo
                writer.Write(1);
                writer.Write("System.Drawing.Icon");
                writer.Write(2);
                writer.Write("IconData");
                writer.Write("IconSize");
            }
            {
                // MemberInfo
                writer.Write((byte)BinaryType.PrimitiveArray);
                writer.Write((byte)BinaryType.Class);

                writer.Write((byte)PrimitiveType.Byte);
                writer.Write("System.Drawing.Size");
                writer.Write(libraryId);
            }
            writer.Write(libraryId);
            {
                // MemberReference
                writer.Write((byte)0x9);
                writer.Write(arrayId);

                // ClassWithMembersAndTypes
                writer.Write((byte)0x5);
                {
                    // ClassInfo
                    writer.Write(-4);
                    writer.Write("System.Drawing.Size");
                    writer.Write(2);
                    writer.Write("width");
                    writer.Write("height");
                }
                {
                    // MemberInfo
                    writer.Write((byte)BinaryType.Primitive);
                    writer.Write((byte)BinaryType.Primitive);

                    writer.Write((byte)PrimitiveType.Int32);
                    writer.Write((byte)PrimitiveType.Int32);
                }
                writer.Write(libraryId);
                {
                    writer.Write(size.Width);
                    writer.Write(size.Height);
                }
            }

            WriteByteArray(writer, arrayId, data);
            WriteMessageEnd(writer);

            return memoryStream.ToArray();
        }

        /// <summary>Serializes a bitmap.</summary>
        public static byte[] SerializeBitmap(byte[] data, string assemblyName)
        {
            ArgumentNullException.ThrowIfNull(data);
            using var memoryStream = new MemoryStream();
            using var writer = new BinaryWriter(memoryStream);

            const int libraryId = 2;
            const int arrayId = 3;

            WriteSerializationHeader(writer);
            WriteBinaryLibrary(writer, libraryId, assemblyName);

            // ClassWithMembersAndTypes
            writer.Write((byte)0x5);
            {
                // ClassInfo
                writer.Write(1);
                writer.Write("System.Drawing.Bitmap");
                writer.Write(1);
                writer.Write("Data");
            }
            {
                // MemberInfo
                writer.Write((byte)BinaryType.PrimitiveArray);
                writer.Write((byte)PrimitiveType.Byte);
            }
            writer.Write(libraryId);
            {
                // MemberReference
                writer.Write((byte)0x9);
                writer.Write(arrayId);
            }

            WriteByteArray(writer, arrayId, data);
            WriteMessageEnd(writer);

            return memoryStream.ToArray();
        }

        /// <summary>Serializes an image list streamer.</summary>
        public static byte[] SerializeImageListStreamer(byte[] data, string assemblyName)
        {
            ArgumentNullException.ThrowIfNull(data);
            using var memoryStream = new MemoryStream();
            using var writer = new BinaryWriter(memoryStream);

            const int libraryId = 2;
            const int arrayId = 3;

            WriteSerializationHeader(writer);
            WriteBinaryLibrary(writer, libraryId, assemblyName);

            // ClassWithMembersAndTypes
            writer.Write((byte)0x5);
            {
                // ClassInfo
                writer.Write(1);
                writer.Write("System.Windows.Forms.ImageListStreamer");
                writer.Write(1);
                writer.Write("Data");
            }
            {
                // MemberInfo
                writer.Write((byte)BinaryType.PrimitiveArray);
                writer.Write((byte)PrimitiveType.Byte);
            }
            writer.Write(libraryId);
            {
                // MemberReference
                writer.Write((byte)0x9);
                writer.Write(arrayId);
            }

            WriteByteArray(writer, arrayId, data);
            WriteMessageEnd(writer);

            return memoryStream.ToArray();
        }

        private static void WriteByteArray(BinaryWriter writer, int id, byte[] data)
        {
            // ArraySinglePrimitive
            writer.Write((byte)0x0F);
            {
                // ArrayInfo
                writer.Write(id);
                writer.Write(data.Length);
            }
            writer.Write((byte)PrimitiveType.Byte);
            writer.Write(data);
        }

        private static void WriteMessageEnd(BinaryWriter writer)
        {
            writer.Write((byte)0x0B);
        }

        private static void WriteBinaryLibrary(BinaryWriter writer, int id, string assemblyName)
        {
            writer.Write((byte)0xC);
            writer.Write(id);
            writer.Write(assemblyName);
        }

        private static void WriteSerializationHeader(BinaryWriter writer)
        {
            writer.Write((byte)0);
            writer.Write(1);
            writer.Write(-1);
            writer.Write(1);
            writer.Write(0);
        }

        enum BinaryType : byte
        {
            Primitive,
            String,
            Object,
            SystemClass,
            Class,
            ObjectArray,
            StringArray,
            PrimitiveArray
        }

        enum PrimitiveType : byte
        {
            Boolean = 1,
            Byte,
            Char,
            Decimal = 5,
            Double,
            Int16,
            Int32,
            Int64,
            SByte,
            Single,
            TimeSpan,
            DateTime,
            UInt16,
            UInt32,
            UInt64,
            Null,
            String
        }
    }

    /// <summary>Serialized image utilities.</summary>
    public static class SerializedImageUtilities
    {
        /// <summary>Gets the image data.</summary>
        public static bool GetImageData(ModuleDef? module, string typeName, byte[] serializedData, [NotNullWhen(true)] out byte[]? imageData) =>
            GetImageData(module, typeName, serializedData, SerializationFormat.BinaryFormatter, out imageData);

        /// <summary>Gets the image data.</summary>
        public static bool GetImageData(ModuleDef? module, string typeName, byte[] serializedData, SerializationFormat format, [NotNullWhen(true)] out byte[]? imageData)
        {
            imageData = null;
            if (serializedData is null || typeName is null)
                return false;

            if (CouldBeBitmap(module, typeName)) {
                if (format == SerializationFormat.BinaryFormatter) {
                    imageData = SerializationUtilities.DeserializeToByteArray(serializedData, "System.Drawing.Bitmap", "Data", true);
                    return imageData is not null;
                }
                if (format == SerializationFormat.ActivatorStream) {
                    imageData = serializedData;
                    return true;
                }
                if (format == SerializationFormat.TypeConverterByteArray) {
                    imageData = GetBitmapData(serializedData) ?? serializedData;
                    return true;
                }
            }

            if (CouldBeIcon(module, typeName)) {
                if (format == SerializationFormat.BinaryFormatter) {
                    imageData = SerializationUtilities.DeserializeToByteArray(serializedData, "System.Drawing.Icon", "IconData");
                    return imageData is not null;
                }
                if (format == SerializationFormat.ActivatorStream || format == SerializationFormat.TypeConverterByteArray) {
                    imageData = serializedData;
                    return true;
                }
            }

            return false;
        }

        static byte[]? GetBitmapData(byte[] rawData)
        {
            // Based on ImageConverter.GetBitmapStream
            if (rawData.Length <= 18)
                return null;

            short sig = (short)(rawData[0] | rawData[1] << 8);
            if (sig != 0x1C15)
                return null;

            short headerSize = (short)(rawData[2] | rawData[3] << 8);
            if (headerSize < 0 || rawData.Length <= headerSize + 18)
                return null;
            if (Encoding.ASCII.GetString(rawData, headerSize + 12, 6) != "PBrush")
                return null;
            if (rawData.Length < 78)
                return null;

            var newData = new byte[rawData.Length - 78];
            Buffer.BlockCopy(rawData, 78, newData, 0, newData.Length);
            return newData;
        }

        static bool CouldBeBitmap(ModuleDef? module, string name) => CheckType(module, name, SystemDrawingBitmap);
        static bool CouldBeIcon(ModuleDef? module, string name) => CheckType(module, name, SystemDrawingIcon);

        /// <summary>Checks whether the type matches an expected type.</summary>
        public static bool CheckType(ModuleDef? module, string name, TypeRef expectedType)
        {
            if (name is null)
                return false;
            if (module is null)
                module = new ModuleDefUser();
            var tr = TypeNameParser.ParseReflection(module, name, null);
            if (tr is null)
                return false;

            var flags = AssemblyNameComparerFlags.All & ~AssemblyNameComparerFlags.Version;
            if (!new AssemblyNameComparer(flags).Equals(tr.DefinitionAssembly, expectedType.DefinitionAssembly))
                return false;

            if (!new SigComparer().Equals(tr, expectedType))
                return false;

            return true;
        }
        static readonly AssemblyRef SystemDrawingAsm = new AssemblyRefUser(new AssemblyNameInfo("System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"));
        internal static readonly TypeRef SystemDrawingBitmap = new TypeRefUser(null, "System.Drawing", "Bitmap", SystemDrawingAsm);
        internal static readonly TypeRef SystemDrawingIcon = new TypeRefUser(null, "System.Drawing", "Icon", SystemDrawingAsm);

        /// <summary>Serializes the image.</summary>
        public static ResourceElement Serialize(ResourceElement resElem) => Serialize(resElem, SerializationFormat.BinaryFormatter);

        /// <summary>Serializes the image.</summary>
        public static ResourceElement Serialize(ResourceElement resElem, SerializationFormat format)
        {
            ArgumentNullException.ThrowIfNull(resElem);
            if (resElem.ResourceData is not BuiltInResourceData builtIn || builtIn.Data is not byte[] data)
                throw new InvalidCastException("Resource data is not a built-in byte array.");
            if (data.Length < 4)
                throw new InvalidOperationException("Failed to serialize image");
            bool isIcon = BitConverter.ToUInt32(data, 0) == 0x00010000;

            byte[] serializedData;
            if (format == SerializationFormat.BinaryFormatter) {
                serializedData = isIcon
                    ? SerializationUtilities.SerializeIcon(data, default, SystemDrawingAsm.FullName)
                    : SerializationUtilities.SerializeBitmap(data, SystemDrawingAsm.FullName);
            }
            else if (format == SerializationFormat.TypeConverterByteArray || format == SerializationFormat.ActivatorStream) {
                // Portable equivalent of BitmapConverter/IconConverter and Bitmap.Save/Icon.Save:
                // the formats store the image stream itself. Validate that the input is a real image.
                PortableImageCodec.ValidateImage(data, isIcon);
                serializedData = (byte[])data.Clone();
            }
            else
                throw new ArgumentOutOfRangeException(nameof(format));

            string typeName = isIcon ? SystemDrawingIcon.AssemblyQualifiedName : SystemDrawingBitmap.AssemblyQualifiedName;
            return new ResourceElement {
                Name = resElem.Name,
                ResourceData = new BinaryResourceData(new UserResourceType(typeName, ResourceTypeCode.UserTypes), serializedData, format),
            };
        }

        /// <summary>Creates a serialized image.</summary>
        public static ResourceElement CreateSerializedImage(string filename) =>
            CreateSerializedImage(File.ReadAllBytes(filename), filename);

        static ResourceElement CreateSerializedImage(byte[] data, string filename)
        {
            string typeName;
            byte[] serializedData;
            if (filename.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) {
                serializedData = SerializationUtilities.SerializeIcon(data, default, SystemDrawingAsm.FullName);
                typeName = SystemDrawingIcon.AssemblyQualifiedName;
            }
            else {
                serializedData = SerializationUtilities.SerializeBitmap(data, SystemDrawingAsm.FullName);
                typeName = SystemDrawingBitmap.AssemblyQualifiedName;
            }

            var userType = new UserResourceType(typeName, ResourceTypeCode.UserTypes);
            var rsrcElem = new ResourceElement {
                Name = Path.GetFileName(filename),
                ResourceData = new BinaryResourceData(userType, serializedData, SerializationFormat.BinaryFormatter),
            };

            return rsrcElem;
        }
    }

    /// <summary>Small NRBF (BinaryFormatter) decoder for extracting byte[] fields from class records.</summary>
    internal sealed class NrbfPayloadReader
    {
        sealed class ClassRecord
        {
            public int ObjectId;
            public string TypeName = string.Empty;
            public List<string> MemberNames = new();
            public List<byte> BinaryTypes = new();
            public List<byte> PrimitiveTypes = new();
            public List<object?> MemberValues = new();
        }
        sealed class ArrayRecord
        {
            public int ObjectId;
            public byte PrimitiveType;
            public byte[]? Bytes;
            public bool IsByteArray => PrimitiveType == 2 && Bytes is not null;
        }
        sealed class RefValue
        {
            public int ObjectId;
            public RefValue(int id) => ObjectId = id;
        }
        sealed class StringRecord
        {
            public int ObjectId;
            public string Value = string.Empty;
        }
        sealed class PrimitiveValue
        {
            public byte PrimitiveType;
            public object? Value;
        }

        readonly byte[] _data;
        int _pos;
        readonly Dictionary<int, object> _objectsById = new();
        readonly Dictionary<int, ClassRecord> _classDefsById = new();
        int _rootId;

        NrbfPayloadReader(byte[] data) => _data = data;

        public static byte[]? ReadRootByteArray(byte[] data, string typeName, string fieldName, bool ignoreCase)
        {
            var reader = new NrbfPayloadReader(data);
            return reader.Read(typeName, fieldName, ignoreCase);
        }

        byte[]? Read(string typeName, string fieldName, bool ignoreCase)
        {
            if (_data.Length < 17 || _data[0] != 0)
                return null;
            _rootId = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(1));
            _pos = 17;

            ClassRecord? root = null;
            ClassRecord? firstClass = null;
            while (_pos < _data.Length) {
                byte recordType = _data[_pos];
                if (recordType == 0x0B) {
                    _pos++;
                    break;
                }
                var obj = ReadRecord(out bool isTopLevelClass);
                if (isTopLevelClass && obj is ClassRecord cr) {
                    firstClass ??= cr;
                    if (root is null && cr.ObjectId == _rootId)
                        root = cr;
                }
            }
            root ??= firstClass;
            if (root is null || !string.Equals(root.TypeName, typeName, StringComparison.Ordinal))
                return null;

            int memberIndex = -1;
            for (int i = 0; i < root.MemberNames.Count; i++) {
                bool match = ignoreCase
                    ? string.Equals(root.MemberNames[i], fieldName, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(root.MemberNames[i], fieldName, StringComparison.Ordinal);
                if (match) {
                    memberIndex = i;
                    break;
                }
            }
            if (memberIndex < 0 || memberIndex >= root.MemberValues.Count)
                return null;

            var value = Resolve(root.MemberValues[memberIndex], new HashSet<int>());
            if (value is ArrayRecord arr && arr.IsByteArray)
                return (byte[])arr.Bytes!.Clone();
            return null;
        }

        object? Resolve(object? value, HashSet<int> visiting)
        {
            if (value is RefValue rv) {
                if (!visiting.Add(rv.ObjectId))
                    return null;
                try {
                    if (_objectsById.TryGetValue(rv.ObjectId, out var target))
                        return Resolve(target, visiting);
                    return null;
                }
                finally {
                    visiting.Remove(rv.ObjectId);
                }
            }
            if (value is ArrayRecord arr && arr.Bytes is null) {
                if (visiting.Add(arr.ObjectId) && _objectsById.TryGetValue(arr.ObjectId, out var target)) {
                    try { return Resolve(target, visiting); }
                    finally { visiting.Remove(arr.ObjectId); }
                }
            }
            return value;
        }

        object? ReadRecord(out bool isTopLevelClass)
        {
            isTopLevelClass = false;
            if (_pos >= _data.Length)
                throw new EndOfStreamException();
            byte recordType = _data[_pos++];
            switch (recordType) {
                case 0x00:
                    Need(16);
                    _pos += 16;
                    return null;
                case 0x01: { // ClassWithId
                    int objectId = ReadInt32();
                    int metadataId = ReadInt32();
                    ClassRecord? def = null;
                    if (_classDefsById.TryGetValue(metadataId, out var knownDef))
                        def = knownDef;
                    else if (_objectsById.TryGetValue(metadataId, out var obj) && obj is ClassRecord knownClass)
                        def = knownClass;
                    if (def is null)
                        throw new InvalidDataException("Unknown class metadata id.");
                    var rec = new ClassRecord {
                        ObjectId = objectId,
                        TypeName = def.TypeName,
                        MemberNames = new List<string>(def.MemberNames),
                        BinaryTypes = new List<byte>(def.BinaryTypes),
                        PrimitiveTypes = new List<byte>(def.PrimitiveTypes),
                    };
                    ReadMemberValues(rec);
                    _objectsById[objectId] = rec;
                    isTopLevelClass = true;
                    return rec;
                }
                case 0x02: // SystemClassWithMembers
                case 0x03: { // ClassWithMembers
                    var rec = ReadClassInfo();
                    for (int i = 0; i < rec.MemberNames.Count; i++) {
                        rec.BinaryTypes.Add(2); // Object
                        rec.PrimitiveTypes.Add(0);
                    }
                    var values = new List<object?>();
                    ReadMemberValues(rec);
                    _objectsById[rec.ObjectId] = rec;
                    _classDefsById[rec.ObjectId] = rec;
                    isTopLevelClass = true;
                    return rec;
                }
                case 0x04: // SystemClassWithMembersAndTypes
                case 0x05: { // ClassWithMembersAndTypes
                    var rec = ReadClassWithMembersAndTypes(recordType == 0x05);
                    _objectsById[rec.ObjectId] = rec;
                    _classDefsById[rec.ObjectId] = rec;
                    isTopLevelClass = true;
                    return rec;
                }
                case 0x06: { // BinaryObjectString
                    int objectId = ReadInt32();
                    string value = ReadString();
                    var s = new StringRecord { ObjectId = objectId, Value = value };
                    _objectsById[objectId] = s;
                    return s;
                }
                case 0x07: // BinaryArray
                    return ReadBinaryArray();
                case 0x08: { // MemberPrimitiveTyped
                    byte primitiveType = ReadByte();
                    return new PrimitiveValue { PrimitiveType = primitiveType, Value = ReadPrimitiveValue(primitiveType) };
                }
                case 0x09: // MemberReference
                    return new RefValue(ReadInt32());
                case 0x0A: // ObjectNull
                    return null;
                case 0x0D: { // ObjectNullMultiple256
                    int count = ReadByte();
                    return null;
                }
                case 0x0E: { // ObjectNullMultiple
                    Need(4);
                    _pos += 4;
                    return null;
                }
                case 0x0F: { // ArraySinglePrimitive
                    int objectId = ReadInt32();
                    int length = ReadInt32();
                    byte primitiveType = ReadByte();
                    var arr = ReadPrimitiveArrayRecord(objectId, length, primitiveType);
                    _objectsById[objectId] = arr;
                    return arr;
                }
                case 0x10: { // ArraySingleObject
                    int objectId = ReadInt32();
                    int length = ReadInt32();
                    if (length < 0 || length > 10_000_000)
                        throw new InvalidDataException();
                    var arr = new ArrayRecord { ObjectId = objectId, PrimitiveType = 0 };
                    _objectsById[objectId] = arr;
                    for (int i = 0; i < length; i++) {
                        byte peek = _data[_pos];
                        if (peek == 0x0A) { _pos++; continue; }
                        if (peek == 0x0D) {
                            _pos++;
                            int count = ReadByte();
                            i += Math.Max(0, count - 1);
                            continue;
                        }
                        ReadRecord(out _);
                    }
                    return arr;
                }
                case 0x11: { // ArraySingleString
                    int objectId = ReadInt32();
                    int length = ReadInt32();
                    if (length < 0 || length > 10_000_000)
                        throw new InvalidDataException();
                    var arr = new ArrayRecord { ObjectId = objectId, PrimitiveType = 0 };
                    _objectsById[objectId] = arr;
                    for (int i = 0; i < length; i++) {
                        byte peek = _data[_pos];
                        if (peek == 0x0A) { _pos++; continue; }
                        if (peek == 0x0D) {
                            _pos++;
                            int count = ReadByte();
                            i += Math.Max(0, count - 1);
                            continue;
                        }
                        ReadRecord(out _);
                    }
                    return arr;
                }
                case 0x0C: { // BinaryLibrary
                    Need(4);
                    _pos += 4;
                    ReadString();
                    return null;
                }
                default:
                    throw new InvalidDataException("Unsupported NRBF record: " + recordType);
            }
        }

        ClassRecord ReadClassInfo()
        {
            int objectId = ReadInt32();
            string typeName = ReadString();
            int memberCount = ReadInt32();
            if (memberCount < 0 || memberCount > 65536)
                throw new InvalidDataException();
            var names = new List<string>(memberCount);
            for (int i = 0; i < memberCount; i++)
                names.Add(ReadString());
            return new ClassRecord { ObjectId = objectId, TypeName = typeName, MemberNames = names };
        }

        ClassRecord ReadClassWithMembersAndTypes(bool hasLibraryId)
        {
            var rec = ReadClassInfo();
            int memberCount = rec.MemberNames.Count;
            var binaryTypes = new byte[memberCount];
            for (int i = 0; i < memberCount; i++)
                binaryTypes[i] = ReadByte();
            var primTypes = new byte[memberCount];
            for (int i = 0; i < memberCount; i++) {
                byte binaryType = binaryTypes[i];
                byte primType = 0;
                switch (binaryType) {
                    case 0: // Primitive
                        primType = ReadByte();
                        break;
                    case 1: // String
                    case 2: // Object
                    case 6: // StringArray
                        break;
                    case 3: // SystemClass
                        ReadString();
                        break;
                    case 4: // Class
                        ReadString();
                        Need(4);
                        _pos += 4;
                        break;
                    case 5: // ObjectArray
                        ReadByte();
                        break;
                    case 7: // PrimitiveArray
                        primType = ReadByte();
                        break;
                    default:
                        throw new InvalidDataException("Unsupported binary type.");
                }
                primTypes[i] = primType;
            }
            for (int i = 0; i < memberCount; i++) {
                rec.BinaryTypes.Add(binaryTypes[i]);
                rec.PrimitiveTypes.Add(primTypes[i]);
            }
            if (hasLibraryId) {
                Need(4);
                _pos += 4;
            }
            ReadMemberValues(rec);
            return rec;
        }

        void ReadMemberValues(ClassRecord rec)
        {
            int memberCount = rec.MemberNames.Count;
            rec.MemberValues.Clear();
            int i = 0;
            while (i < memberCount) {
                if (rec.BinaryTypes[i] == 0) { // Primitive
                    byte prim = rec.PrimitiveTypes[i];
                    rec.MemberValues.Add(new PrimitiveValue { PrimitiveType = prim, Value = ReadPrimitiveValue(prim) });
                    i++;
                    continue;
                }
                if (_pos < _data.Length) {
                    byte peek = _data[_pos];
                    if (peek == 0x0D) {
                        _pos++;
                        int count = ReadByte();
                        for (int j = 0; j < count && i < memberCount; j++, i++)
                            rec.MemberValues.Add(null);
                        continue;
                    }
                    if (peek == 0x0E) {
                        _pos++;
                        Need(4);
                        int count = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos));
                        _pos += 4;
                        for (int j = 0; j < count && i < memberCount; j++, i++)
                            rec.MemberValues.Add(null);
                        continue;
                    }
                }
                rec.MemberValues.Add(ReadRecord(out _));
                i++;
            }
            while (rec.MemberValues.Count < memberCount)
                rec.MemberValues.Add(null);
        }

        ArrayRecord ReadPrimitiveArrayRecord(int objectId, int length, byte primitiveType)
        {
            if (length < 0)
                throw new InvalidDataException();
            if (primitiveType == 2) { // Byte
                Need(length);
                var bytes = new byte[length];
                Buffer.BlockCopy(_data, _pos, bytes, 0, length);
                _pos += length;
                return new ArrayRecord { ObjectId = objectId, PrimitiveType = primitiveType, Bytes = bytes };
            }
            int size = GetPrimitiveSize(primitiveType);
            if (size <= 0)
                throw new InvalidDataException("Unsupported primitive array type.");
            long total = (long)length * size;
            if (total > int.MaxValue - _pos)
                throw new InvalidDataException();
            Need((int)total);
            _pos += (int)total;
            return new ArrayRecord { ObjectId = objectId, PrimitiveType = primitiveType };
        }

        ArrayRecord ReadBinaryArray()
        {
            int objectId = ReadInt32();
            byte arrayType = ReadByte();
            int rank = ReadInt32();
            if (rank < 0 || rank > 32)
                throw new InvalidDataException();
            var lengths = new int[rank];
            for (int i = 0; i < rank; i++)
                lengths[i] = ReadInt32();
            if (arrayType is 3 or 4 or 5) {
                for (int i = 0; i < rank; i++)
                    ReadInt32(); // lower bounds
            }
            byte binaryType = ReadByte();
            byte primType = 0;
            switch (binaryType) {
                case 0:
                    primType = ReadByte();
                    break;
                case 1:
                case 2:
                case 6:
                    break;
                case 3:
                    ReadString();
                    break;
                case 4:
                    ReadString();
                    Need(4); _pos += 4;
                    break;
                case 5:
                    ReadByte();
                    break;
                case 7:
                    primType = ReadByte();
                    break;
                default:
                    throw new InvalidDataException();
            }
            // Only single-dimensional primitive byte arrays are needed for resource payloads.
            if (rank == 1 && arrayType == 0 && binaryType == 0 && primType == 2) {
                int len = lengths[0];
                if (len < 0)
                    throw new InvalidDataException();
                Need(len);
                var bytes = new byte[len];
                Buffer.BlockCopy(_data, _pos, bytes, 0, len);
                _pos += len;
                var rec = new ArrayRecord { ObjectId = objectId, PrimitiveType = primType, Bytes = bytes };
                _objectsById[objectId] = rec;
                return rec;
            }
            // Skip primitive arrays of other sizes.
            if (binaryType == 0 && rank == 1 && arrayType == 0) {
                int size = GetPrimitiveSize(primType);
                if (size > 0) {
                    long total = (long)lengths[0] * size;
                    if (total < 0 || total > int.MaxValue - _pos)
                        throw new InvalidDataException();
                    Need((int)total);
                    _pos += (int)total;
                    var rec = new ArrayRecord { ObjectId = objectId, PrimitiveType = primType };
                    _objectsById[objectId] = rec;
                    return rec;
                }
            }
            throw new InvalidDataException("Unsupported binary array.");
        }

        static int GetPrimitiveSize(byte primitiveType) => primitiveType switch {
            1 => 1, // Boolean
            2 => 1, // Byte
            3 => 2, // Char
            5 => 16, // Decimal
            6 => 8, // Double
            7 => 2, // Int16
            8 => 4, // Int32
            9 => 8, // Int64
            10 => 1, // SByte
            11 => 4, // Single
            12 => 8, // TimeSpan
            13 => 8, // DateTime
            14 => 2, // UInt16
            15 => 4, // UInt32
            16 => 8, // UInt64
            17 => 0, // Null
            _ => -1,
        };

        object? ReadPrimitiveValue(byte primitiveType)
        {
            if (primitiveType == 18) // String
                return ReadString();
            if (primitiveType == 17) // Null
                return null;
            int size = GetPrimitiveSize(primitiveType);
            if (size < 0)
                throw new InvalidDataException();
            Need(size);
            object? value;
            switch (primitiveType) {
                case 1: value = _data[_pos] != 0; break;
                case 2: value = _data[_pos]; break;
                case 10: value = (sbyte)_data[_pos]; break;
                case 3: value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_pos)); break;
                case 7: value = BinaryPrimitives.ReadInt16LittleEndian(_data.AsSpan(_pos)); break;
                case 14: value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_pos)); break;
                case 8: value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos)); break;
                case 15: value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_pos)); break;
                case 9: value = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(_pos)); break;
                case 16: value = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_pos)); break;
                case 11: value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos))); break;
                case 6: value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(_pos))); break;
                default: value = null; break;
            }
            _pos += size;
            return value;
        }

        byte ReadByte()
        {
            Need(1);
            return _data[_pos++];
        }

        int ReadInt32()
        {
            Need(4);
            int v = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos));
            _pos += 4;
            return v;
        }

        string ReadString()
        {
            int length = 0;
            int shift = 0;
            for (int i = 0; i < 5; i++) {
                byte b = ReadByte();
                length |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    break;
                shift += 7;
                if (i == 4)
                    throw new InvalidDataException();
            }
            if (length < 0)
                throw new InvalidDataException();
            Need(length);
            string s = Encoding.UTF8.GetString(_data, _pos, length);
            _pos += length;
            return s;
        }

        void Need(int count)
        {
            if (count < 0 || _pos > _data.Length - count)
                throw new EndOfStreamException();
        }
    }
}
