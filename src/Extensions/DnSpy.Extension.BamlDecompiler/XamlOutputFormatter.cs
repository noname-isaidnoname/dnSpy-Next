using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DnSpy.Extension.BamlDecompiler;

static class XamlOutputFormatter
{
	public static string Serialize(XElement root, BamlDecompilationOptions? options = null)
	{
		options ??= new BamlDecompilationOptions();
		var settings = new XmlWriterSettings {
			Indent = true,
			IndentChars = options.UseTabs ? "\t" : "  ",
			NewLineChars = "\n",
			NewLineOnAttributes = options.NewLineOnAttributes,
			OmitXmlDeclaration = true,
		};
		using var writer = new StringWriter(CultureInfo.InvariantCulture);
		using (var xmlWriter = XmlWriter.Create(writer, settings))
			root.WriteTo(xmlWriter);
		writer.Write('\n');
		return writer.ToString();
	}
}
