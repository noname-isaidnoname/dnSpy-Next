using System.Resources;
using System.Text;
using dnlib.DotNet;
using DnSpy.Core;
using DnSpy.Extension.BamlDecompiler;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class BamlParityTests
{
	private const string PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

	private static byte[] BuildHeader()
	{
		using var ms = new MemoryStream();
		using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
		bw.Write((uint)12);
		bw.Write(Encoding.Unicode.GetBytes("MSBAML"));
		for (int i = 0; i < 3; i++) {
			bw.Write((ushort)0);
			bw.Write((ushort)0x60);
		}
		bw.Flush();
		return ms.ToArray();
	}

	private static int EncodedIntSize(int value)
	{
		int size = 1;
		while ((value & ~0x7F) != 0) {
			value >>= 7;
			size++;
		}
		return size;
	}

	private static void Write7Bit(BinaryWriter bw, int value)
	{
		uint v = unchecked((uint)value);
		while (v >= 0x80) {
			bw.Write((byte)(v | 0x80));
			v >>= 7;
		}
		bw.Write((byte)v);
	}

	private static void FixedRecord(MemoryStream ms, byte type, Action<BinaryWriter>? payload = null)
	{
		ms.WriteByte(type);
		using var pms = new MemoryStream();
		using (var bw = new BinaryWriter(pms, Encoding.UTF8, leaveOpen: true))
			payload?.Invoke(bw);
		ms.Write(pms.ToArray());
	}

	private static void SizedRecord(MemoryStream ms, byte type, Action<BinaryWriter> payload)
	{
		byte[] data;
		using (var pms = new MemoryStream()) {
			using (var bw = new BinaryWriter(pms, Encoding.UTF8, leaveOpen: true))
				payload(bw);
			data = pms.ToArray();
		}
		int size = data.Length + EncodedIntSize(EncodedIntSize(data.Length) + data.Length);
		ms.WriteByte(type);
		using var wms = new MemoryStream();
		using (var bw = new BinaryWriter(wms, Encoding.UTF8, leaveOpen: true))
			Write7Bit(bw, size);
		ms.Write(wms.ToArray());
		ms.Write(data);
	}

	private static byte[] BuildLegacyDocument(Action<MemoryStream>? extra = null, Action<MemoryStream>? extraAttributes = null, Action<MemoryStream>? extraContent = null)
	{
		using var ms = new MemoryStream();
		ms.Write(BuildHeader());
		// DocumentStart(loadAsync=false, maxAsync=0, debug=false)
		FixedRecord(ms, 0x01, bw => {
			bw.Write(false);
			bw.Write((uint)0);
			bw.Write(false);
		});
		// AssemblyInfo 0
		SizedRecord(ms, 0x1c, bw => {
			bw.Write((ushort)0);
			bw.Write("TestAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");
		});
		// PIMapping System.Windows.Controls -> presentation ns
		SizedRecord(ms, 0x1b, bw => {
			bw.Write(PresentationNs);
			bw.Write("System.Windows.Controls");
			bw.Write((ushort)0);
		});
		// TypeInfo 0 = TextBlock
		SizedRecord(ms, 0x1d, bw => {
			bw.Write((ushort)0);
			bw.Write((ushort)0);
			bw.Write("System.Windows.Controls.TextBlock");
		});
		// AttributeInfo 0 = Text, 1 = Click, 2 = Tag
		SizedRecord(ms, 0x1f, bw => {
			bw.Write((ushort)0);
			bw.Write((ushort)0);
			bw.Write((byte)0);
			bw.Write("Text");
		});
		SizedRecord(ms, 0x1f, bw => {
			bw.Write((ushort)1);
			bw.Write((ushort)0);
			bw.Write((byte)0);
			bw.Write("Click");
		});
		SizedRecord(ms, 0x1f, bw => {
			bw.Write((ushort)2);
			bw.Write((ushort)0);
			bw.Write((byte)0);
			bw.Write("Tag");
		});
		// StringInfo 0 = xml-stylesheet, 1 = mytag
		SizedRecord(ms, 0x20, bw => {
			bw.Write((ushort)0);
			bw.Write("xml-stylesheet");
		});
		SizedRecord(ms, 0x20, bw => {
			bw.Write((ushort)1);
			bw.Write("mytag");
		});
		// Default XML namespace property
		SizedRecord(ms, 0x14, bw => {
			bw.Write("");
			bw.Write(PresentationNs);
			bw.Write((ushort)0);
		});
		// Root element TextBlock
		FixedRecord(ms, 0x03, bw => {
			bw.Write((ushort)0);
			bw.Write((byte)0);
		});
		// Comment record
		SizedRecord(ms, 0x17, bw => bw.Write("hello comment"));
		// ProcessingInstruction record (Value + NameId)
		SizedRecord(ms, 0x16, bw => {
			bw.Write("type='text/xsl' href='a.xsl'");
			bw.Write((ushort)0);
		});
		// XmlAttribute record (AttributeId + Value + ConverterTypeId)
		SizedRecord(ms, 0x15, bw => {
			bw.Write((ushort)0);
			bw.Write("XmlAttrValue");
			bw.Write((ushort)0);
		});
		// ClrEvent record (AttributeId + Value)
		SizedRecord(ms, 0x13, bw => {
			bw.Write((ushort)1);
			bw.Write("OnClick");
		});
		// Regular Property record
		SizedRecord(ms, 0x05, bw => {
			bw.Write((ushort)2);
			bw.Write("PropertyValue");
		});
		// DefTag record (Value + NameId)
		SizedRecord(ms, 0x18, bw => {
			bw.Write("def tag value");
			bw.Write((ushort)1);
		});
		extraAttributes?.Invoke(ms);
		// EndAttributes and LastRecordType legacy structural records
		FixedRecord(ms, 0x1a);
		SizedRecord(ms, 0x10, bw => bw.Write("Element text"));
		extraContent?.Invoke(ms);
		FixedRecord(ms, 0x39);
		extra?.Invoke(ms);
		FixedRecord(ms, 0x04);
		FixedRecord(ms, 0x02);
		return ms.ToArray();
	}

	[Fact]
	public void DecompileBytes_LegacyRecords_EmitCommentsPiAttributesAndEvents()
	{
		var extension = new BamlDecompilerExtension();
		var result = extension.DecompileBytes(BuildLegacyDocument(), null);
		Assert.True(result.Success, result.Error);
		Assert.NotNull(result.Xaml);
		var xaml = result.Xaml!;
		Assert.Contains("<!--hello comment-->", xaml);
		Assert.Contains("<?xml-stylesheet", xaml);
		Assert.Contains("type='text/xsl' href='a.xsl'", xaml);
		Assert.Contains("Text=\"XmlAttrValue\"", xaml);
		Assert.Contains("Click=\"OnClick\"", xaml);
		Assert.Contains("Tag=\"PropertyValue\"", xaml);
		Assert.Contains("def tag value", xaml);
		Assert.Contains("Element text", xaml);
		Assert.Contains("xmlns=\"" + PresentationNs + "\"", xaml);
		Assert.DoesNotContain(result.Warnings ?? Array.Empty<string>(), w => w.Contains("Unsupported", StringComparison.Ordinal));

		// The reader dispatches every legacy record kind (visible through disassembly).
		var listing = extension.DisassembleBytes(BuildLegacyDocument());
		Assert.True(listing.Success, listing.Error);
		Assert.Contains("Comment", listing.Xaml);
		Assert.Contains("ProcessingInstruction", listing.Xaml);
		Assert.Contains("XmlAttribute", listing.Xaml);
		Assert.Contains("ClrEvent", listing.Xaml);
		Assert.Contains("DefTag", listing.Xaml);
		Assert.Contains("EndAttributes", listing.Xaml);
		Assert.Contains("LastRecordType", listing.Xaml);
	}

	[Fact]
	public void DecompileBytes_LegacyAlternateLayoutsAndInvalidComment_AreHandledGracefully()
	{
		// Build a stream using alternative legacy layouts:
		// ProcessingInstruction = Name + Value, XmlAttribute = Name + Value, DefTag = Name + Value,
		// with an XML comment that must be sanitized.
		using var ms = new MemoryStream();
		ms.Write(BuildHeader());
		FixedRecord(ms, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		SizedRecord(ms, 0x1c, bw => { bw.Write((ushort)0); bw.Write("TestAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"); });
		SizedRecord(ms, 0x1b, bw => { bw.Write(PresentationNs); bw.Write("System.Windows.Controls"); bw.Write((ushort)0); });
		SizedRecord(ms, 0x1d, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write("System.Windows.Controls.TextBlock"); });
		SizedRecord(ms, 0x14, bw => { bw.Write(""); bw.Write(PresentationNs); bw.Write((ushort)0); });
		FixedRecord(ms, 0x03, bw => { bw.Write((ushort)0); bw.Write((byte)0); });
		// Layout 1: Name + Value
		SizedRecord(ms, 0x16, bw => { bw.Write("custom-pi"); bw.Write("data=1"); });
		// Layout 2: raw XML attribute name + value
		SizedRecord(ms, 0x15, bw => { bw.Write("xml:lang"); bw.Write("en-US"); });
		// Layout 1: Name + Value
		SizedRecord(ms, 0x18, bw => { bw.Write("custom-tag"); bw.Write("tag value"); });
		// Invalid XML comment
		SizedRecord(ms, 0x17, bw => bw.Write("bad -- comment"));
		FixedRecord(ms, 0x04);
		FixedRecord(ms, 0x02);

		var extension = new BamlDecompilerExtension();
		var result = extension.DecompileBytes(ms.ToArray(), null);
		Assert.True(result.Success, result.Error);
		var xaml = result.Xaml!;
		Assert.Contains("<?custom-pi data=1?>", xaml);
		Assert.Contains("xml:lang=\"en-US\"", xaml);
		Assert.Contains("custom-tag", xaml);
		Assert.Contains("bad - - comment", xaml);
		Assert.NotEmpty(result.Warnings ?? Array.Empty<string>());
	}

	[Fact]
	public void ConverterRecords_RoundTripThroughXamlAndDisassembly()
	{
		var bytes = BuildLegacyDocument(
			extraAttributes: ms => {
				// PropertyWithConverter(AttributeId=2 Tag, Value="ConvValue", ConverterTypeId=0)
				SizedRecord(ms, 0x24, bw => {
					bw.Write((ushort)2);
					bw.Write("ConvValue");
					bw.Write((ushort)0);
				});
				// PropertyCustom(AttributeId=2, RawSerializerTypeId=0x4000, Data=0102)
				SizedRecord(ms, 0x06, bw => {
					bw.Write((ushort)2);
					bw.Write((ushort)0x4000);
					bw.Write(new byte[] { 1, 2 });
				});
				// AttributeInfo 3 = ToolTip, 4 = AutomationId
				SizedRecord(ms, 0x1f, bw => {
					bw.Write((ushort)3);
					bw.Write((ushort)0);
					bw.Write((byte)0);
					bw.Write("ToolTip");
				});
				SizedRecord(ms, 0x1f, bw => {
					bw.Write((ushort)4);
					bw.Write((ushort)0);
					bw.Write((byte)0);
					bw.Write("AutomationId");
				});
				// PropertyWithStaticResourceId(AttributeId=3, StaticResourceId=0) (fixed record)
				FixedRecord(ms, 0x38, bw => {
					bw.Write((ushort)3);
					bw.Write((ushort)0);
				});
				// PropertyStringReference(AttributeId=4, StringId=1 => "mytag") (fixed record)
				FixedRecord(ms, 0x21, bw => {
					bw.Write((ushort)4);
					bw.Write((ushort)1);
				});
			},
			extraContent: ms => {
				// TextWithConverter(Value="ConvText", ConverterTypeId=0)
				SizedRecord(ms, 0x11, bw => {
					bw.Write("ConvText");
					bw.Write((ushort)0);
				});
			});
		var extension = new BamlDecompilerExtension();
		var result = extension.DecompileBytes(bytes, null);
		Assert.True(result.Success, result.Error);
		Assert.Contains("Tag=\"ConvValue\"", result.Xaml!);
		Assert.Contains("AutomationId=\"mytag\"", result.Xaml!);
		Assert.Contains("ConvText", result.Xaml!);

		var listing = extension.DisassembleBytes(bytes);
		Assert.True(listing.Success, listing.Error);
		Assert.Contains("PropertyWithConverter", listing.Xaml);
		Assert.Contains("ConverterTypeId=0x0000", listing.Xaml);
		Assert.Contains("TextWithConverter", listing.Xaml);
		Assert.Contains("PropertyCustom", listing.Xaml);
		Assert.Contains("SerializerType=Unknown", listing.Xaml);
		Assert.Contains("Data=0102", listing.Xaml);
		Assert.Contains("PropertyWithStaticResourceId", listing.Xaml);
		Assert.Contains("PropertyStringReference", listing.Xaml);

		var refs = extension.GetTooltipReferences(null, bytes, listing.Xaml, disassemble: true);
		Assert.NotEmpty(refs);
		var lines = (listing.Xaml ?? string.Empty).Replace("\r\n", "\n").Split('\n');
		bool HasRef(string recordName, string kind, string textContains, string token) => refs.Any(r =>
			lines[r.Line].StartsWith("0x", StringComparison.Ordinal) &&
			lines[r.Line].Contains(recordName, StringComparison.Ordinal) &&
			r.Kind == kind && r.Text.Contains(textContains, StringComparison.Ordinal) &&
			lines[r.Line].Substring(r.Column, r.Length) == token);
		Assert.True(HasRef("TypeInfo", "Type", "System.Windows.Controls.TextBlock", "0x0000"));
		Assert.True(HasRef("AttributeInfo", "Attribute", "System.Windows.Controls.TextBlock.Text", "0x0000"));
		Assert.True(HasRef("StringInfo", "String", "xml-stylesheet", "0x0000"));
		Assert.True(HasRef("PropertyStringReference", "String", "mytag", "0x0001"));
	}

	[Fact]
	public void Disassembler_MissingReferencedRecords_ProducesPlaceholdersAndTooltips()
	{
		using var ms = new MemoryStream();
		ms.Write(BuildHeader());
		FixedRecord(ms, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		// Reference unknown type/attribute/string/assembly ids.
		SizedRecord(ms, 0x1d, bw => { bw.Write((ushort)98); bw.Write((ushort)42); bw.Write("Missing.Type"); });
		FixedRecord(ms, 0x03, bw => { bw.Write((ushort)99); bw.Write((byte)0); });
		SizedRecord(ms, 0x05, bw => { bw.Write((ushort)99); bw.Write("value"); });
		SizedRecord(ms, 0x33, bw => bw.Write((ushort)99));
		FixedRecord(ms, 0x04);
		FixedRecord(ms, 0x02);
		var bytes = ms.ToArray();

		var extension = new BamlDecompilerExtension();
		var disasm = extension.DecompileBytes(bytes, null, new BamlDecompilationOptions { DisassembleBaml = true });
		Assert.True(disasm.Success, disasm.Error);
		Assert.Contains("TypeId=0x0063", disasm.Xaml!);
		Assert.Contains("AttributeId=0x0063", disasm.Xaml!);
		Assert.Contains("ValueId=0x0063", disasm.Xaml!);
		var refs = extension.GetTooltipReferences(null, bytes, disasm.Xaml!, disassemble: true);
		Assert.Contains(refs, r => r.Kind == "Type" && r.Text == "UnknownType_99");
		Assert.Contains(refs, r => r.Kind == "Attribute" && r.Text == "Attribute_99");
		Assert.Contains(refs, r => r.Kind == "String" && r.Text == "String_99");
	}

	[Fact]
	public void Options_DisassembleFormattingAndGracefulTruncation()
	{
		var extension = new BamlDecompilerExtension();
		var bytes = BuildLegacyDocument();

		extension.Options = new BamlDecompilationOptions {
			DisassembleBaml = true,
		};
		var disassembled = extension.DecompileBytes(bytes, null);
		Assert.True(disassembled.Success, disassembled.Error);
		Assert.Contains("ElementStart", disassembled.Xaml);
		Assert.Contains("ClrEvent", disassembled.Xaml);
		Assert.Contains("Comment", disassembled.Xaml);
		Assert.Contains("ProcessingInstruction", disassembled.Xaml);
		Assert.Contains("XmlAttribute", disassembled.Xaml);

		extension.Options = new BamlDecompilationOptions {
			DisassembleBaml = false,
			UseTabs = false,
			NewLineOnAttributes = false,
		};
		var inline = extension.DecompileBytes(bytes, null);
		Assert.True(inline.Success, inline.Error);
		Assert.DoesNotContain("\n\t", inline.Xaml!);
		var rootLine = inline.Xaml!.Split('\n').First(l => l.Contains("<TextBlock", StringComparison.Ordinal));
		Assert.Contains("Text=\"XmlAttrValue\"", rootLine);
		Assert.Contains("Click=\"OnClick\"", rootLine);

		// Truncated legacy record remains a graceful failure.
		using var truncatedStream = new MemoryStream();
		truncatedStream.Write(BuildHeader());
		FixedRecord(truncatedStream, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		truncatedStream.WriteByte(0x17); // Comment
		truncatedStream.WriteByte(0x40); // claims 64 bytes, none follow
		var truncated = extension.DecompileBytes(truncatedStream.ToArray(), null);
		Assert.False(truncated.Success);
		Assert.False(string.IsNullOrWhiteSpace(truncated.Error));

		// Real BAML bytes with new options still work through the option overloads.
		var original = new BamlDecompilationOptions();
		Assert.True(original.UseTabs);
		Assert.True(original.NewLineOnAttributes);
		Assert.False(original.DisassembleBaml);
		Assert.True(original.Clone().UseTabs);
	}

	private static string RequireBaselineDir() =>
		BaselineTestPaths.RequireBaselineDir("dnSpy.dll", "dnSpy.BamlDecompiler.x.dll");

	[BaselineFact("dnSpy.dll", "dnSpy.BamlDecompiler.x.dll")]
	public void Corpus_AllBaselineResourceBundles_DecompileWithoutCrashing()
	{
		var dir = RequireBaselineDir();
		var extension = new BamlDecompilerExtension();
		using var workspace = new AssemblyWorkspace();
		int bundles = 0;
		int entries = 0;
		int successes = 0;
		var failures = new List<string>();

		foreach (var file in Directory.EnumerateFiles(dir, "*.dll").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) {
			LoadedAssembly assembly;
			try {
				assembly = workspace.LoadAssembly(file);
			}
			catch {
				continue;
			}
			foreach (var resource in assembly.Module.Resources.OfType<EmbeddedResource>()) {
				var resourceName = resource.Name?.String;
				if (string.IsNullOrEmpty(resourceName))
					continue;
				if (!resourceName.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase) &&
					!resourceName.EndsWith(".resources", StringComparison.OrdinalIgnoreCase) &&
					!resourceName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
					continue;
				IReadOnlyList<string> list;
				try {
					list = extension.ListBamlEntries(assembly, resourceName!);
				}
				catch {
					continue;
				}
				if (list.Count == 0)
					continue;
				bundles++;
				foreach (var entry in list) {
					entries++;
					var result = extension.Decompile(assembly, resourceName!, entry);
					if (result.Success)
						successes++;
					else if (failures.Count < 50)
						failures.Add($"{assembly.Name}/{resourceName}/{entry}: {result.Error}");
				}
			}
		}

		Assert.True(entries >= 400, $"Expected baseline BAML corpus (~459 entries), found {entries}.");
		Assert.True(bundles > 0);
		// No regressions are accepted on the baseline corpus.
		Assert.True(failures.Count == 0, $"BAML corpus failures:\n{string.Join("\n", failures)}");
		Assert.Equal(entries, successes);
	}
}
