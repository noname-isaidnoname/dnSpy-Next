/*
	Portions derived from dnSpy.BamlDecompiler (Copyright (c) 2015 Ki and contributors, MIT License).
	BAML -> XAML conversion adapted for DnSpy.Extension.BamlDecompiler.
*/

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using dnlib.DotNet;
using DnSpy.Extension.BamlDecompiler.Xaml;

namespace DnSpy.Extension.BamlDecompiler.Baml;

sealed class BamlToXaml
{
	static readonly XNamespace XamlNs = XNamespace.Get(BamlTypeSystem.KnownNamespace_Xaml);
	static readonly XName XKeyName = XamlNs + "Key";
	static readonly XName XNameName = XamlNs + "Name";
	static readonly XName XDataName = XamlNs + "XData";
	static readonly XName CtorName = XNamespace.Get(BamlTypeSystem.PseudoNamespace) + "Ctor";

	readonly BamlDocument document;
	readonly BamlTypeSystem types;
	readonly CancellationToken token;
	readonly Dictionary<XElement, XamlTypeInfo> elemTypes = new();
	readonly Dictionary<XElement, XamlPropertyInfo> elemProps = new();
	readonly HashSet<XElement> ctorElements = new();
	readonly HashSet<XText> memberNameTexts = new();
	readonly Dictionary<XElement, List<uint>> connectionIds = new();
	TypeDef? localClassTypeDef;
	int recursionDepth;

	public IReadOnlyList<string> Warnings => warnings;
	public string? RootTypeName { get; private set; }
	public IReadOnlyList<string> ReferencedAssemblies => types.GetReferencedAssemblyNames().ToList();
	readonly List<string> warnings = new();

	/// <summary>When false, diagnostics are kept in Warnings and no error comments are inserted into XAML.</summary>
	public bool EmitErrorComments { get; init; } = true;

	void AddErrorComment(XElement target, string text)
	{
		if (EmitErrorComments)
			target.Add(new XComment(text));
	}

	public BamlToXaml(BamlDocument document, ModuleDef? module, CancellationToken token)
	{
		this.document = document;
		this.token = token;
		types = new BamlTypeSystem(document, module);
	}

	public XElement Convert()
	{
		token.ThrowIfCancellationRequested();
		var parsed = BamlNode.Parse(document, token) as BamlBlockNode
			?? throw new InvalidDataException("BAML document root is not a block node.");

		var docElem = new XElement(XNamespace.Get(BamlTypeSystem.PseudoNamespace) + "Document");
		ProcessBlockDocument(parsed, docElem);

		var elementChildren = docElem.Elements().ToList();
		XElement root;
		if (elementChildren.Count == 1) {
			root = elementChildren[0];
			root.Remove();
			foreach (var attr in docElem.Attributes().ToList()) {
				if (attr.IsNamespaceDeclaration || attr.Name == "xmlns") {
					if (root.Attribute(attr.Name) is null)
						root.SetAttributeValue(attr.Name, attr.Value);
				}
				else if (root.Attribute(attr.Name) is null) {
					root.SetAttributeValue(attr.Name, attr.Value);
				}
			}
			// Preserve comments / processing instructions that appeared outside the root element.
			var extras = docElem.Nodes().Where(n => n is XComment or XProcessingInstruction).ToList();
			foreach (var extra in extras)
				extra.Remove();
			for (int i = extras.Count - 1; i >= 0; i--)
				root.AddFirst(extras[i]);
		}
		else if (elementChildren.Count > 1) {
			root = docElem;
		}
		else {
			throw new InvalidDataException("BAML document contains no root element.");
		}

		RunRewrites(root, elementChildren.Count == 1 ? elementChildren[0] : null);

		foreach (var w in types.Warnings)
			AddWarning(w);
		if (localClassTypeDef is not null && connectionIds.Count > 0)
			ApplyConnectionIds(localClassTypeDef, root);

		EnsureNamespaceDeclarations(root);
		return root;
	}

	void AddWarning(string message)
	{
		if (!string.IsNullOrEmpty(message) && !warnings.Contains(message))
			warnings.Add(message);
	}

	void ProcessBlockDocument(BamlBlockNode node, XElement target)
	{
		if (node.Type != BamlRecordType.DocumentStart) {
			ProcessBlock(node, target);
			return;
		}
		ProcessChildren(node, target);
	}

	void ProcessChildren(BamlBlockNode block, XElement target)
	{
		foreach (var child in block.Children) {
			token.ThrowIfCancellationRequested();
			ProcessNode(child, target);
		}
	}

	void ProcessNode(BamlNode node, XElement target)
	{
		if (recursionDepth > 512)
			throw new InvalidDataException("BAML nesting is too deep.");
		recursionDepth++;
		try {
			if (node is BamlBlockNode block)
				ProcessBlock(block, target);
			else if (node is BamlRecordNode recordNode)
				ProcessRecord(recordNode, recordNode.Record, target);
		}
		finally {
			recursionDepth--;
		}
	}

	void ProcessBlock(BamlBlockNode block, XElement target)
	{
		switch (block.Type) {
			case BamlRecordType.DocumentStart:
				ProcessChildren(block, target);
				break;

			case BamlRecordType.ElementStart:
			case BamlRecordType.NamedElementStart: {
				var rec = (ElementStartRecord)block.Header;
				var type = types.ResolveType(rec.TypeId);
				var elem = new XElement(types.GetElementXName(type));
				elemTypes[elem] = type;
				target.Add(elem);
				if (rec is NamedElementStartRecord named && !string.IsNullOrEmpty(named.RuntimeName))
					elem.SetAttributeValue(XNameName, named.RuntimeName);
				ProcessChildren(block, elem);

				bool isDocumentRoot = target.Name == XNamespace.Get(BamlTypeSystem.PseudoNamespace) + "Document";
				if (isDocumentRoot && localClassTypeDef is null && types.IsLocalType(type))
					localClassTypeDef = types.FindLocalTypeDef(type);

				if (block.Annotation is XamlResourceKey key && key.KeyNode.Record != block.Record)
					TranslateDeferKey(key.KeyNode, elem);
				break;
			}

			case BamlRecordType.PropertyComplexStart:
			case BamlRecordType.PropertyListStart:
			case BamlRecordType.PropertyDictionaryStart:
			case BamlRecordType.PropertyArrayStart: {
				var rec = (PropertyComplexStartRecord)block.Header;
				var prop = types.ResolveProperty(rec.AttributeId);
				var propElem = new XElement(types.GetPropertyElementXName(prop));
				elemProps[propElem] = prop;
				target.Add(propElem);
				ProcessChildren(block, propElem);
				break;
			}

			case BamlRecordType.ConstructorParametersStart: {
				var ctorElem = new XElement(CtorName);
				ctorElements.Add(ctorElem);
				target.Add(ctorElem);
				ProcessChildren(block, ctorElem);
				break;
			}

			case BamlRecordType.KeyElementStart:
				XamlResourceKey.Create(block);
				break;

			case BamlRecordType.StaticResourceStart: {
				var key = XamlResourceKey.FindKeyInSiblings(block);
				if (key is not null)
					key.StaticResources.Add(block);
				else
					AddWarning($"StaticResourceStart at position {block.Record.Position} has no matching resource key.");
				break;
			}

			default:
				AddWarning($"Unsupported BAML block '{block.Type}' at position {block.Record.Position} was skipped.");
				AddErrorComment(target, $" Unsupported BAML block: {block.Type} (position {block.Record.Position}) ");
				break;
		}
	}

	void ProcessRecord(BamlRecordNode node, BamlRecord record, XElement target)
	{
		switch (record) {
			case AssemblyInfoRecord:
			case TypeInfoRecord:
			case AttributeInfoRecord:
			case StringInfoRecord:
			case PIMappingRecord:
			case LineNumberAndPositionRecord:
			case LinePositionRecord:
			case ContentPropertyRecord:
			case DeferableContentStartRecord:
				break;

			case PropertyWithConverterRecord converterProp:
				AddPropertyAttribute(target, converterProp.AttributeId, XamlValueUtils.Escape(converterProp.Value ?? ""));
				break;

			case DefAttributeKeyStringRecord:
			case DefAttributeKeyTypeRecord:
				XamlResourceKey.Create(node);
				break;

			case OptimizedStaticResourceRecord opt: {
				var key = XamlResourceKey.FindKeyInSiblings(node);
				if (key is not null)
					key.StaticResources.Add(node);
				else
					AddWarning($"OptimizedStaticResource at position {record.Position} has no matching resource key.");
				break;
			}

			case XmlnsPropertyRecord xmlns:
				AddXmlnsAttribute(target, xmlns);
				break;

			case PropertyRecord propRec: {
				string value = propRec.Value ?? "";
				AddPropertyAttribute(target, propRec.AttributeId, XamlValueUtils.Escape(value));
				break;
			}

			case PropertyWithExtensionRecord extRec:
				ApplyPropertyWithExtension(target, extRec);
				break;

			case PropertyCustomRecord customRec:
				ApplyPropertyCustom(target, customRec);
				break;

			case PropertyTypeReferenceRecord typeRefRec: {
				var type = types.ResolveType(typeRefRec.TypeId);
				var ext = MakeTypeExtensionMarkup(type);
				AddPropertyAttribute(target, typeRefRec.AttributeId, FormatExtension(ext), escape: false);
				break;
			}

			case PropertyStringReferenceRecord strRefRec: {
				var value = types.ResolveString(strRefRec.StringId);
				AddPropertyAttribute(target, strRefRec.AttributeId, XamlValueUtils.Escape(value));
				break;
			}

			case PropertyWithStaticResourceIdRecord staticProp: {
				var prop = types.ResolveProperty(staticProp.AttributeId);
				var resNode = ResolveStaticResourceNode(node, staticProp.StaticResourceId);
				if (resNode is null) {
					AddWarning($"Static resource id {staticProp.StaticResourceId} at position {record.Position} could not be resolved.");
					break;
				}
				var propElem = new XElement(types.GetPropertyElementXName(prop));
				elemProps[propElem] = prop;
				target.Add(propElem);
				RenderDeferredStaticResource(resNode, propElem);
				break;
			}

			case StaticResourceIdRecord staticId: {
				var resNode = ResolveStaticResourceNode(node, staticId.StaticResourceId);
				if (resNode is null) {
					AddWarning($"Static resource id {staticId.StaticResourceId} at position {record.Position} could not be resolved.");
					break;
				}
				RenderDeferredStaticResource(resNode, target);
				break;
			}

			case DefAttributeRecord defAttr: {
				var name = types.ResolveString(defAttr.NameId);
				var attrName = XamlNs + XmlConvert.EncodeLocalName(name);
				target.SetAttributeValue(attrName, XamlValueUtils.Escape(defAttr.Value ?? ""));
				break;
			}

			case PresentationOptionsAttributeRecord presOpts: {
				var name = types.ResolveString(presOpts.NameId);
				var attrName = XNamespace.Get(BamlTypeSystem.KnownNamespace_PresentationOptions) + XmlConvert.EncodeLocalName(name);
				target.SetAttributeValue(attrName, presOpts.Value ?? "");
				break;
			}

			case RoutedEventRecord routed: {
				AddPropertyAttribute(target, routed.AttributeId, XamlValueUtils.Escape(routed.Value ?? ""));
				break;
			}

			case TextWithIdRecord textId: {
				var value = types.ResolveString(textId.ValueId);
				target.Add(new XText(value));
				break;
			}

			case TextWithConverterRecord textConv:
				target.Add(new XText(textConv.Value ?? ""));
				break;

			case TextRecord text:
				target.Add(new XText(text.Value ?? ""));
				break;

			case LiteralContentRecord literal: {
				var value = literal.Value ?? "";
				var xdata = new XElement(XDataName);
				try {
					xdata.Add(XElement.Parse(value));
				}
				catch (Exception) {
					AddWarning($"LiteralContent at position {record.Position} is not valid XML.");
					xdata.Add(new XText(value));
				}
				target.Add(xdata);
				break;
			}

			case ConstructorParameterTypeRecord ctorParam: {
				var type = types.ResolveType(ctorParam.TypeId);
				target.Add(MakeTypeExtensionElement(type));
				break;
			}

			case ConnectionIdRecord connId: {
				if (!connectionIds.TryGetValue(target, out var list))
					connectionIds[target] = list = new List<uint>();
				list.Add(connId.ConnectionId);
				break;
			}

			case ClrEventRecord clrEvent:
				AddPropertyAttribute(target, clrEvent.AttributeId, XamlValueUtils.Escape(clrEvent.Value ?? ""));
				break;

			case XmlAttributeRecord xmlAttr:
				if (!string.IsNullOrEmpty(xmlAttr.Name))
					AddRawXmlAttribute(target, xmlAttr.Name!, xmlAttr.Value ?? "");
				else if (xmlAttr.AttributeId <= 0x7fff &&
					!types.HasAttributeInfo(xmlAttr.AttributeId) &&
					types.HasStringInfo(xmlAttr.AttributeId))
					AddRawXmlAttribute(target, types.ResolveString(xmlAttr.AttributeId), xmlAttr.Value ?? "");
				else
					AddPropertyAttribute(target, xmlAttr.AttributeId, XamlValueUtils.Escape(xmlAttr.Value ?? ""));
				break;

			case ProcessingInstructionRecord pi:
				AddProcessingInstruction(target, pi, record.Position);
				break;

			case CommentRecord comment:
				AddComment(target, comment.Value ?? "", record.Position);
				break;

			case DefTagRecord defTag: {
				var name = !string.IsNullOrEmpty(defTag.Name)
					? defTag.Name!
					: defTag.NameId != 0 ? types.ResolveString(defTag.NameId) : "";
				var text = name.Length > 0 ? $"{name}: {defTag.Value}" : defTag.Value;
				AddComment(target, $" DefTag {text} ", record.Position);
				break;
			}

			case EndAttributesRecord:
			case LastRecordTypeRecord:
				break;

			default:
				AddWarning($"Unsupported BAML record '{record.Type}' at position {record.Position} was skipped.");
				AddErrorComment(target, $" Unsupported BAML record: {record.Type} (position {record.Position}) ");
				break;
		}
	}

	void AddComment(XElement target, string value, long position)
	{
		try {
			if (value.Contains("--", StringComparison.Ordinal) || value.EndsWith('-')) {
				AddWarning($"Comment at position {position} contains characters that are invalid in XML comments.");
				value = value.Replace("--", "- -", StringComparison.Ordinal);
				if (value.EndsWith('-'))
					value += " ";
			}
			target.Add(new XComment(value));
		}
		catch (Exception ex) when (ex is not OutOfMemoryException) {
			AddWarning($"Comment at position {position} could not be emitted: {ex.Message}");
		}
	}

	void AddProcessingInstruction(XElement target, ProcessingInstructionRecord record, long position)
	{
		var name = !string.IsNullOrEmpty(record.Name) ? record.Name! : types.ResolveString(record.NameId);
		var value = record.Value ?? "";
		try {
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("Processing instruction target name is empty.");
			target.Add(new XProcessingInstruction(name, value));
		}
		catch (Exception ex) when (ex is not OutOfMemoryException) {
			AddWarning($"ProcessingInstruction at position {position} could not be emitted: {ex.Message}");
			AddComment(target, $" ProcessingInstruction {name} {value} ", position);
		}
	}

	void AddRawXmlAttribute(XElement target, string name, string value)
	{
		try {
			XName xname;
			var colon = name.IndexOf(':');
			if (colon > 0) {
				var prefix = name[..colon];
				var local = XmlConvert.EncodeLocalName(name[(colon + 1)..]);
				if (prefix == "xml") {
					xname = XNamespace.Xml + local;
				}
				else if (prefix == "xmlns") {
					xname = XNamespace.Xmlns + local;
				}
				else {
					var bound = FindInScopeXmlns(target, prefix);
					if (bound is not null)
						xname = XNamespace.Get(bound.Value) + local;
					else {
						AddWarning($"XmlAttribute '{name}' at position {target.Nodes().Count()} uses an undeclared prefix.");
						xname = XName.Get(local);
					}
				}
			}
			else {
				xname = XName.Get(XmlConvert.EncodeLocalName(name));
			}
			target.SetAttributeValue(xname, XamlValueUtils.Escape(value));
		}
		catch (Exception ex) when (ex is not OutOfMemoryException) {
			AddWarning($"XmlAttribute '{name}' could not be emitted: {ex.Message}");
		}
	}

	void AddXmlnsAttribute(XElement target, XmlnsPropertyRecord xmlns)
	{
		var nsValue = xmlns.XmlNamespace ?? "";
		if (xmlns.Prefix is null or "") {
			var existing = FindInScopeXmlns(target, "");
			if (existing is null)
				target.SetAttributeValue("xmlns", nsValue);
			else if (!string.Equals(existing.Value, nsValue, StringComparison.Ordinal))
				AddWarning($"Skipped conflicting default XML namespace declaration '{nsValue}' (already bound to '{existing.Value}').");
		}
		else {
			var encodedPrefix = XmlConvert.EncodeLocalName(xmlns.Prefix);
			var name = XNamespace.Xmlns + encodedPrefix;
			var existing = FindInScopeXmlns(target, encodedPrefix);
			if (existing is null)
				target.SetAttributeValue(name, nsValue);
			else if (!string.Equals(existing.Value, nsValue, StringComparison.Ordinal))
				AddWarning($"Skipped conflicting XML namespace declaration 'xmlns:{xmlns.Prefix}=\"{nsValue}\"' (already bound to '{existing.Value}').");
		}
	}

	static XAttribute? FindInScopeXmlns(XElement? element, string prefix)
	{
		for (var current = element; current is not null; current = current.Parent) {
			foreach (var attr in current.Attributes()) {
				if (!attr.IsNamespaceDeclaration)
					continue;
				var attrPrefix = attr.Name.Namespace == XNamespace.Xmlns ? attr.Name.LocalName : "";
				if (string.Equals(attrPrefix, prefix, StringComparison.Ordinal))
					return attr;
			}
		}
		return null;
	}

	void AddPropertyAttribute(XElement target, ushort attributeId, string? value, bool escape = true)
	{
		if (value is null)
			return;
		var prop = types.ResolveProperty(attributeId);
		var elementType = elemTypes.TryGetValue(target, out var t) ? t : null;
		var name = types.GetPropertyAttributeXName(prop, elementType, target);
		target.SetAttributeValue(name, escape ? XamlValueUtils.Escape(value) : value);
	}

	void ApplyPropertyWithExtension(XElement target, PropertyWithExtensionRecord record)
	{
		var extTypeId = record.ExtensionTypeId;
		bool valTypeExt = record.IsValueTypeExtension;
		bool valStaticExt = record.IsValueStaticExtension;
		var extType = types.ResolveType(unchecked((ushort)-extTypeId));
		var ext = new MarkupExtensionValue { TypeName = types.GetMarkupTypeName(extType) };

		if (valTypeExt || extTypeId == (short)KnownTypes.TypeExtension) {
			var valueType = types.ResolveType(record.ValueId);
			var member = new MemberNameValue(types.GetMarkupTypeName(valueType));
			if (valTypeExt) {
				var nestedTypeExtension = types.ResolveType(unchecked((ushort)-(short)KnownTypes.TypeExtension));
				var nested = new MarkupExtensionValue { TypeName = types.GetMarkupTypeName(nestedTypeExtension) };
				nested.Initializer.Add(member);
				ext.Initializer.Add(nested);
			}
			else {
				ext.Initializer.Add(member);
			}
		}
		else if (extTypeId == (short)KnownTypes.TemplateBindingExtension) {
			var prop = types.ResolveProperty(record.ValueId);
			var targetType = elemTypes.TryGetValue(target, out var t) ? t : null;
			ext.Initializer.Add(new MemberNameValue(GetPropertyMarkupName(prop, targetType)));
		}
		else if (valStaticExt || extTypeId == (short)KnownTypes.StaticExtension) {
			string attrName = GetStaticMemberName(record.ValueId);
			var member = new MemberNameValue(attrName);
			if (valStaticExt) {
				var nestedStatic = types.ResolveType(unchecked((ushort)-(short)KnownTypes.StaticExtension));
				var nested = new MarkupExtensionValue { TypeName = types.GetMarkupTypeName(nestedStatic) };
				nested.Initializer.Add(member);
				ext.Initializer.Add(nested);
			}
			else {
				ext.Initializer.Add(member);
			}
		}
		else {
			var value = types.ResolveString(record.ValueId);
			ext.Initializer.Add(XamlValueUtils.Escape(value));
		}

		AddPropertyAttribute(target, record.AttributeId, FormatExtension(ext), escape: false);
	}

	string GetStaticMemberName(ushort valueId)
	{
		if (valueId > 0x7fff) {
			var resId = BamlUtils.GetKnownResourceIdFromBamlId(valueId, out bool isKey);
			var res = GetKnownResource(resId);
			if (string.IsNullOrEmpty(res.TypeName))
				return $"Resource_{resId}";
			var local = isKey ? res.TypeName + "." + res.KeyName : res.TypeName + "." + res.PropertyName;
			return GetQName(BamlTypeSystem.KnownNamespace_Presentation, local);
		}
		var prop = types.ResolveProperty(valueId);
		return GetPropertyMarkupName(prop, null);
	}

	(string TypeName, string KeyName, string PropertyName) GetKnownResource(int resId)
	{
		// KnownThings resources are looked up through the internal table.
		return types.GetKnownResource(resId);
	}

	string GetQName(string xmlNs, string localName)
	{
		if (string.Equals(xmlNs, types.DefaultXmlNamespace, StringComparison.Ordinal))
			return localName;
		var prefix = types.GetPrefixForXmlns(xmlNs);
		return prefix.Length != 0 ? prefix + ":" + localName : localName;
	}

	string GetPropertyMarkupName(XamlPropertyInfo prop, XamlTypeInfo? elementType)
	{
		if (prop.Owner is null)
			return XmlConvert.EncodeLocalName(prop.Name);
		bool attached = types.IsAttachedTo(prop, elementType);
		if (!attached)
			return XmlConvert.EncodeLocalName(prop.Name);
		return types.GetMarkupTypeName(prop.Owner) + "." + XmlConvert.EncodeLocalName(prop.Name);
	}

	void ApplyPropertyCustom(XElement target, PropertyCustomRecord record)
	{
		string? value;
		try {
			value = DeserializeCustomProperty(record, target);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException) {
			AddWarning($"Unsupported or malformed PropertyCustom serializer at position {record.Position}: {ex.Message}");
			AddErrorComment(target, $" Unsupported PropertyCustom serializer {record.SerializerTypeId} at position {record.Position}: {ex.Message} ");
			return;
		}
		if (value is not null)
			AddPropertyAttribute(target, record.AttributeId, value, escape: false);
	}

	string? DeserializeCustomProperty(PropertyCustomRecord record, XElement target)
	{
		var data = record.Data ?? Array.Empty<byte>();
		using var reader = new BinaryReader(new MemoryStream(data, writable: false));
		var ser = (KnownTypes)record.SerializerTypeId;
		bool isValueTypeId = record.IsValueTypeId;
		switch (ser) {
			case KnownTypes.DependencyPropertyConverter: {
				if (data.Length == 2 || !isValueTypeId) {
					if (data.Length < 2)
						return "";
					var prop = types.ResolveProperty(reader.ReadUInt16());
					return GetPropertyMarkupName(prop, null);
				}
				else {
					var type = types.ResolveType(reader.ReadUInt16());
					var name = reader.ReadString();
					return types.GetMarkupTypeName(type) + "." + name;
				}
			}

			case KnownTypes.EnumConverter: {
				uint enumVal = reader.ReadUInt32();
				return enumVal.ToString("D", CultureInfo.InvariantCulture);
			}

			case KnownTypes.BooleanConverter:
				return (reader.ReadByte() == 1).ToString(CultureInfo.InvariantCulture);

			case KnownTypes.XamlBrushSerializer: {
				switch (reader.ReadByte()) {
					case 1:
						return "#" + reader.ReadUInt32().ToString("X8", CultureInfo.InvariantCulture);
					case 2:
						return reader.ReadString();
				}
				return null;
			}

			case KnownTypes.XamlPathDataSerializer:
				return XamlPathDeserializer.Deserialize(reader);

			case KnownTypes.XamlPoint3DCollectionSerializer:
			case KnownTypes.XamlVector3DCollectionSerializer: {
				var sb = new StringBuilder();
				var count = reader.ReadUInt32();
				if (count > 1_000_000)
					throw new InvalidDataException("Point3D collection is too large.");
				for (uint i = 0; i < count; i++) {
					sb.AppendFormat(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R} ",
						reader.ReadXamlDouble(), reader.ReadXamlDouble(), reader.ReadXamlDouble());
				}
				return sb.ToString().Trim();
			}

			case KnownTypes.XamlPointCollectionSerializer: {
				var sb = new StringBuilder();
				var count = reader.ReadUInt32();
				if (count > 1_000_000)
					throw new InvalidDataException("Point collection is too large.");
				for (uint i = 0; i < count; i++) {
					sb.AppendFormat(CultureInfo.InvariantCulture, "{0:R},{1:R} ",
						reader.ReadXamlDouble(), reader.ReadXamlDouble());
				}
				return sb.ToString().Trim();
			}

			case KnownTypes.XamlInt32CollectionSerializer: {
				var sb = new StringBuilder();
				var type = reader.ReadByte();
				var count = reader.ReadInt32();
				if (count < 0 || count > 1_000_000)
					throw new InvalidDataException("Int32 collection has an invalid size.");
				switch (type) {
					case 1: {
						var start = reader.ReadInt32();
						for (int i = 0; i < count; i++)
							sb.AppendFormat(CultureInfo.InvariantCulture, "{0:D}", start + i);
						break;
					}
					case 2:
						for (int i = 0; i < count; i++)
							sb.AppendFormat(CultureInfo.InvariantCulture, "{0:D}", reader.ReadByte());
						break;
					case 3:
						for (int i = 0; i < count; i++)
							sb.AppendFormat(CultureInfo.InvariantCulture, "{0:D}", reader.ReadUInt16());
						break;
					case 4:
						for (int i = 0; i < count; i++)
							sb.AppendFormat(CultureInfo.InvariantCulture, "{0:D}", reader.ReadInt32());
						break;
					default:
						throw new NotSupportedException($"Unknown Int32 collection encoding {type}.");
				}
				return sb.ToString().Trim();
			}

			default:
				throw new NotSupportedException(ser.ToString());
		}
	}

	XElement MakeTypeExtensionElement(XamlTypeInfo valueType)
	{
		var typeExtType = types.ResolveType(unchecked((ushort)-(short)KnownTypes.TypeExtension));
		var typeExtElem = new XElement(types.GetElementXName(typeExtType));
		elemTypes[typeExtElem] = typeExtType;
		var ctorElem = new XElement(CtorName);
		ctorElements.Add(ctorElem);
		var text = new XText(types.GetMarkupTypeName(valueType));
		memberNameTexts.Add(text);
		ctorElem.Add(text);
		typeExtElem.Add(ctorElem);
		return typeExtElem;
	}

	XElement MakeStaticExtensionElement(ushort valueId)
	{
		var staticType = types.ResolveType(unchecked((ushort)-(short)KnownTypes.StaticExtension));
		var elem = new XElement(types.GetElementXName(staticType));
		elemTypes[elem] = staticType;
		var ctorElem = new XElement(CtorName);
		ctorElements.Add(ctorElem);
		var text = new XText(GetStaticMemberName(valueId));
		memberNameTexts.Add(text);
		ctorElem.Add(text);
		elem.Add(ctorElem);
		return elem;
	}

	MarkupExtensionValue MakeTypeExtensionMarkup(XamlTypeInfo valueType)
	{
		var typeExtType = types.ResolveType(unchecked((ushort)-(short)KnownTypes.TypeExtension));
		var ext = new MarkupExtensionValue { TypeName = types.GetMarkupTypeName(typeExtType) };
		ext.Initializer.Add(new MemberNameValue(types.GetMarkupTypeName(valueType)));
		return ext;
	}

	void TranslateDeferKey(BamlNode keyNode, XElement valueElem)
	{
		switch (keyNode) {
			case BamlBlockNode block when block.Header is KeyElementStartRecord keyStart: {
				var xKey = new XElement(XKeyName);
				valueElem.Add(xKey);
				var keyType = types.ResolveType(keyStart.TypeId);
				var keyElem = new XElement(types.GetElementXName(keyType));
				elemTypes[keyElem] = keyType;
				xKey.Add(keyElem);
				ProcessChildren(block, keyElem);
				break;
			}
			case BamlRecordNode rn when rn.Record is DefAttributeKeyStringRecord keyString:
				valueElem.Add(new XElement(XKeyName, types.ResolveString(keyString.ValueId)));
				break;
			case BamlRecordNode rn when rn.Record is DefAttributeKeyTypeRecord keyType: {
				var xKey = new XElement(XKeyName);
				valueElem.Add(xKey);
				var valueType = types.ResolveType(keyType.TypeId);
				xKey.Add(MakeTypeExtensionElement(valueType));
				break;
			}
			default:
				AddWarning($"Unsupported resource key record '{keyNode.Record.Type}' at position {keyNode.Record.Position}.");
				break;
		}
	}

	BamlNode? ResolveStaticResourceNode(BamlNode node, ushort staticResourceId)
	{
		BamlNode? found = node;
		XamlResourceKey? key = null;
		for (int i = 0; i < 64; i++) {
			key = XamlResourceKey.FindKeyInAncestors(found?.Parent, out found);
			if (key is null)
				return null;
			if (staticResourceId < key.StaticResources.Count)
				return key.StaticResources[staticResourceId];
		}
		return null;
	}

	void RenderDeferredStaticResource(BamlNode resNode, XElement parent)
	{
		switch (resNode) {
			case BamlRecordNode rn when rn.Record is OptimizedStaticResourceRecord rec: {
				var extType = types.ResolveType(unchecked((ushort)-(short)KnownTypes.StaticResourceExtension));
				var extElem = new XElement(types.GetElementXName(extType));
				elemTypes[extElem] = extType;
				parent.Add(extElem);
				var ctor = new XElement(CtorName);
				ctorElements.Add(ctor);
				extElem.Add(ctor);
				if (rec.IsValueTypeExtension) {
					var valueType = types.ResolveType(rec.ValueId);
					ctor.Add(MakeTypeExtensionElement(valueType));
				}
				else if (rec.IsValueStaticExtension) {
					ctor.Add(MakeStaticExtensionElement(rec.ValueId));
				}
				else {
					ctor.Add(new XText(types.ResolveString(rec.ValueId)));
				}
				break;
			}
			case BamlBlockNode block when block.Header is StaticResourceStartRecord sr: {
				var type = types.ResolveType(sr.TypeId);
				var elem = new XElement(types.GetElementXName(type));
				elemTypes[elem] = type;
				parent.Add(elem);
				ProcessChildren(block, elem);
				break;
			}
			default:
				AddWarning($"Unsupported deferred static resource '{resNode.Record.Type}' at position {resNode.Record.Position}.");
				break;
		}
	}

	// -----------------------------------------------------------------
	// Rewrite passes
	// -----------------------------------------------------------------

	void RunRewrites(XElement root, XElement? originalRootElement)
	{
		ApplyXClassRewrite(root);

		int guard = 0;
		bool changed;
		do {
			bool changed1 = InlineMarkupExtensions(root);
			bool changed2 = FoldSimpleProperties(root);
			changed = changed1 || changed2;
		} while (changed && guard++ < 10000);

		// Unwrap remaining pseudo Ctor elements only if they are not needed anymore.
		CleanupPseudoElements(root);
		FinalizeConnectionIdComments(root);
	}

	void ApplyXClassRewrite(XElement root)
	{
		var module = types.Module;
		if (module is null)
			return;
		if (!elemTypes.TryGetValue(root, out var rootType) || !types.IsLocalType(rootType))
			return;
		var typeDef = types.FindLocalTypeDef(rootType);
		if (typeDef is null)
			return;
		localClassTypeDef ??= typeDef;
		var baseRef = typeDef.BaseType;
		if (baseRef is null)
			return;

		var baseInfo = types.CreateTypeInfoFromTypeDef(baseRef);
		root.Name = types.GetElementXName(baseInfo);

		RootTypeName = typeDef.ReflectionFullName.Replace('/', '+');
		var xClassAttr = XamlNs + "Class";
		if (typeDef.IsNotPublic)
			root.SetAttributeValue(XamlNs + "ClassModifier", "internal");
		root.SetAttributeValue(xClassAttr, typeDef.ReflectionFullName.Replace('/', '+'));
	}

	bool InlineMarkupExtensions(XElement element)
	{
		bool changed = false;
		foreach (var child in element.Elements().ToList()) {
			if (TryInlineMarkupExtension(element, child)) {
				changed = true;
				continue;
			}
			if (InlineMarkupExtensions(child))
				changed = true;
		}
		return changed;
	}

	bool TryInlineMarkupExtension(XElement parent, XElement child)
	{
		bool isKey = child.Name == XKeyName;
		XamlPropertyInfo? prop = null;
		if (!isKey) {
			if (!elemProps.TryGetValue(child, out prop))
				return false;
			if (!elemTypes.ContainsKey(parent))
				return false;
		}
		if (child.Attributes().Any(a => a.Name.Namespace == XamlNs && !a.IsNamespaceDeclaration))
			return false;
		var childElements = child.Elements().ToList();
		if (childElements.Count != 1)
			return false;
		var value = childElements[0];
		if (!CanInlineExtension(value, 0))
			return false;
		var ext = InlineExtension(value, 0);
		if (ext is null)
			return false;

		var parentType = elemTypes.TryGetValue(parent, out var pt) ? pt : null;
		XName attrName = isKey ? XKeyName : types.GetPropertyAttributeXName(prop!, parentType, parent);
		if (parent.Attribute(attrName) is not null)
			return false;
		parent.SetAttributeValue(attrName, FormatExtension(ext));
		child.Remove();
		return true;
	}

	bool CanInlineExtension(XElement element, int depth)
	{
		if (depth > 128)
			return false;
		if (elemTypes.TryGetValue(element, out var type)) {
			if (!types.IsMarkupExtension(type))
				return false;
		}
		else if (!elemProps.ContainsKey(element) && element.Name != CtorName)
			return false;
		if (element.Attributes().Any(a => a.Name.Namespace == XamlNs && !a.IsNamespaceDeclaration))
			return false;
		foreach (var child in element.Elements()) {
			if (!CanInlineExtension(child, depth + 1))
				return false;
		}
		return true;
	}

	MarkupExtensionValue? InlineExtension(XElement element, int depth)
	{
		if (depth > 128)
			return null;
		if (!elemTypes.TryGetValue(element, out var type))
			return null;
		var ext = new MarkupExtensionValue { TypeName = types.GetMarkupTypeName(type) };

		foreach (var attr in element.Attributes()) {
			if (attr.IsNamespaceDeclaration)
				continue;
			if (attr.Name.Namespace == XamlNs)
				return null;
			ext.NamedArguments.Add(new KeyValuePair<string, object>(attr.Name.LocalName, attr.Value));
		}

		foreach (var node in element.Nodes()) {
			if (node is XElement child) {
				if (child.Name == CtorName) {
					if (ext.Initializer.Count != 0)
						return null;
					var args = InlineCtor(child, depth + 1);
					if (args is null)
						return null;
					ext.Initializer.AddRange(args);
					continue;
				}
				if (!elemProps.TryGetValue(child, out var prop))
					return null;
				if (child.Nodes().Count() != 1)
					return null;
				if (child.Attributes().Any(a => a.Name.Namespace == XamlNs && !a.IsNamespaceDeclaration))
					return null;
				var value = InlineObject(child.Nodes().First(), depth + 1);
				if (value is null)
					return null;
				ext.NamedArguments.Add(new KeyValuePair<string, object>(prop.Name, value));
			}
			else if (node is XText text) {
				if (!string.IsNullOrWhiteSpace(text.Value))
					return null;
			}
			else {
				return null;
			}
		}
		return ext;
	}

	object[]? InlineCtor(XElement ctor, int depth)
	{
		if (ctor.Attributes().Any(a => !a.IsNamespaceDeclaration))
			return null;
		var args = new List<object>();
		foreach (var node in ctor.Nodes()) {
			var arg = InlineObject(node, depth);
			if (arg is null)
				return null;
			args.Add(arg);
		}
		return args.ToArray();
	}

	object? InlineObject(XNode node, int depth)
	{
		if (node is XText text) {
			if (memberNameTexts.Contains(text))
				return new MemberNameValue(text.Value);
			return text.Value;
		}
		if (node is XElement element)
			return InlineExtension(element, depth);
		return null;
	}

	bool FoldSimpleProperties(XElement element)
	{
		bool changed = false;
		foreach (var child in element.Elements().ToList()) {
			if (child.HasElements || child.HasAttributes) {
				if (FoldSimpleProperties(child))
					changed = true;
				continue;
			}
			XName attrName;
			if (child.Name == XKeyName) {
				attrName = XKeyName;
			}
			else if (elemProps.TryGetValue(child, out var prop)) {
				if (!elemTypes.ContainsKey(element))
					continue;
				var parentType = elemTypes[element];
				attrName = types.GetPropertyAttributeXName(prop, parentType, element);
			}
			else {
				continue;
			}
			var value = XamlValueUtils.Escape(child.Value);
			element.SetAttributeValue(attrName, value);
			child.Remove();
			changed = true;
		}
		return changed;
	}

	void CleanupPseudoElements(XElement root)
	{
		foreach (var elem in root.DescendantsAndSelf().ToList()) {
			if (elem.Name != CtorName)
				continue;
			// A remaining Ctor element cannot be represented in XAML element syntax.
			// Turn it into a property element placeholder when possible, otherwise a comment.
			var parent = elem.Parent;
			if (parent is null)
				continue;
			if (elemTypes.TryGetValue(parent, out var parentType) && types.IsMarkupExtension(parentType)) {
				var comment = new XComment(" " + parentType.Name + " constructor arguments: " + string.Join(", ", elem.Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting))) + " ");
				parent.AddBeforeSelf(comment);
			}
			elem.Remove();
		}
		// Remove extension elements that are no longer referenced inside an attribute and have no children/attrs
		// (the inliner normally handles them; this only cleans up unmatched pseudo elements).
	}

	void FinalizeConnectionIdComments(XElement root)
	{
		// Connection ids are resolved in ApplyConnectionIds when module metadata is available.
	}

	void ApplyConnectionIds(TypeDef typeDef, XElement root)
	{
		if (connectionIds.Count == 0)
			return;
		var resolver = new ConnectionIdResolver(typeDef, types.Module);
		var map = resolver.Resolve();
		if (map.Count == 0) {
			// Keep the information visible even if the Connect method could not be analyzed.
			foreach (var elem in root.DescendantsAndSelf()) {
				if (!connectionIds.TryGetValue(elem, out var ids))
					continue;
				foreach (var id in ids)
					elem.AddBeforeSelf(new XComment($" ConnectionId {id} "));
			}
			return;
		}
		foreach (var elem in root.DescendantsAndSelf().ToList()) {
			if (!connectionIds.TryGetValue(elem, out var ids))
				continue;
			foreach (var id in ids) {
				if (!map.TryGetValue(id, out var info))
					continue;
				if (!string.IsNullOrEmpty(info.Name)) {
					if (elem.Attribute(XNameName) is null && elem.Attribute("Name") is null)
						elem.SetAttributeValue(XNameName, info.Name);
				}
				if (!string.IsNullOrEmpty(info.EventName)) {
					var attrName = XName.Get(XmlConvert.EncodeLocalName(info.EventName));
					if (elem.Attribute(attrName) is null)
						elem.SetAttributeValue(attrName, info.HandlerName ?? "");
				}
			}
		}
	}

	void EnsureNamespaceDeclarations(XElement root)
	{
		// Add any auto-generated namespace prefixes to the root. All XmlnsProperty declarations
		// from the BAML have already been emitted on their owning elements.
		foreach (var kv in types.AutoNamespaces) {
			var attrName = XNamespace.Xmlns + kv.Value;
			if (root.Attribute(attrName) is not null)
				continue;
			// Don't add the default namespace twice or a prefix that the root already binds.
			if (kv.Value.Length == 0) {
				if (root.Attribute("xmlns") is null)
					root.SetAttributeValue("xmlns", kv.Key);
			}
			else {
				root.SetAttributeValue(attrName, kv.Key);
			}
		}
	}

	// -----------------------------------------------------------------
	// Markup extension formatting
	// -----------------------------------------------------------------

	public static string FormatExtension(MarkupExtensionValue ext)
	{
		var sb = new StringBuilder();
		sb.Append('{');
		var typeName = ext.TypeName;
		if (typeName.EndsWith("Extension", StringComparison.Ordinal))
			typeName = typeName[..^9];
		sb.Append(typeName);
		bool comma = false;
		if (ext.Initializer.Count != 0) {
			sb.Append(' ');
			foreach (var arg in ext.Initializer) {
				if (comma)
					sb.Append(", ");
				WriteMarkupObject(sb, arg);
				comma = true;
			}
		}
		foreach (var kv in ext.NamedArguments) {
			if (comma)
				sb.Append(", ");
			else {
				sb.Append(' ');
				comma = true;
			}
			sb.Append(kv.Key);
			sb.Append('=');
			WriteMarkupObject(sb, kv.Value);
		}
		sb.Append('}');
		return sb.ToString();
	}

	static void WriteMarkupObject(StringBuilder sb, object? value)
	{
		switch (value) {
			case null:
				break;
			case MarkupExtensionValue nested:
				sb.Append(FormatExtension(nested));
				break;
			case MemberNameValue member:
				sb.Append(member.Name);
				break;
			case string str:
				sb.Append(EscapeMarkupArgument(str));
				break;
			default:
				sb.Append(System.Convert.ToString(value, CultureInfo.InvariantCulture));
				break;
		}
	}

	static string EscapeMarkupArgument(string value)
	{
		if (value.Length == 0)
			return "''";
		// A property value that is itself a markup extension string (for example a
		// Converter attribute produced while earlier passes inlined an extension)
		// is emitted as a nested markup extension, not as a quoted string.
		if (value.Length >= 3 && value[0] == '{' && value[1] != '}' && value[^1] == '}')
			return value;
		bool needsQuotes = false;
		foreach (char c in value) {
			if (char.IsWhiteSpace(c) || c is ',' or '=' or '\'' or '"' or '{' or '}' or '\\') {
				needsQuotes = true;
				break;
			}
		}
		if (!needsQuotes)
			return value;
		return "'" + value.Replace("'", "\\'") + "'";
	}
}

sealed class MemberNameValue
{
	public string Name { get; }
	public MemberNameValue(string name) => Name = name;
}
