using System.Text.RegularExpressions;
using System.Xml.Linq;
using DnSpy.App.Services;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LocalizationCatalogTests
{
	private static readonly string[] ExpectedLocales =
	{
		"cs", "de", "es-ES", "fa", "fr", "hu", "it", "pt-BR", "pt-PT", "ru", "tr", "uk", "vi", "zh-CN",
	};

	private static string FindRepoRoot()
	{
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
		{
			if (File.Exists(Path.Combine(dir.FullName, "dnSpy.slnx")))
				return dir.FullName;
		}
		throw new Xunit.Sdk.XunitException("Could not locate repository root from " + AppContext.BaseDirectory);
	}

	private static Dictionary<string, string> LoadCatalog(string path)
	{
		var doc = XDocument.Load(path);
		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var data in doc.Root?.Elements("data") ?? Enumerable.Empty<XElement>())
		{
			var name = data.Attribute("name")?.Value;
			Assert.False(string.IsNullOrWhiteSpace(name), $"{path}: data element without name");
			var value = data.Element("value")?.Value ?? "";
			Assert.False(string.IsNullOrWhiteSpace(value), $"{path}: empty value for key '{name}'");
			Assert.False(values.ContainsKey(name!), $"{path}: duplicate key '{name}'");
			values[name!] = value;
		}
		return values;
	}

	private static string[] Placeholders(string value) =>
		Regex.Matches(value, @"\{[^{}]*\}").Select(m => m.Value).OrderBy(s => s, StringComparer.Ordinal).ToArray();

	[Fact]
	public void AllLocaleCatalogs_HaveCompleteKeySetAndMatchingPlaceholders()
	{
		var root = FindRepoRoot();
		var localesDir = Path.Combine(root, "src", "DnSpy.App", "Resources", "Locales");
		Assert.True(Directory.Exists(localesDir), localesDir);

		var actualFiles = Directory.EnumerateFiles(localesDir, "dnSpy.Resources.*.xml")
			.Select(Path.GetFileName)
			.OrderBy(n => n, StringComparer.Ordinal)
			.ToArray();
		var expectedFiles = ExpectedLocales.Select(l => $"dnSpy.Resources.{l}.xml").Append("dnSpy.Resources.en.xml")
			.OrderBy(n => n, StringComparer.Ordinal)
			.ToArray();
		Assert.Equal(expectedFiles, actualFiles);

		var english = LoadCatalog(Path.Combine(localesDir, "dnSpy.Resources.en.xml"));
		Assert.NotEmpty(english);

		foreach (var locale in ExpectedLocales)
		{
			var path = Path.Combine(localesDir, $"dnSpy.Resources.{locale}.xml");
			var catalog = LoadCatalog(path);

			var missing = english.Keys.Except(catalog.Keys).OrderBy(k => k, StringComparer.Ordinal).ToArray();
			var extra = catalog.Keys.Except(english.Keys).OrderBy(k => k, StringComparer.Ordinal).ToArray();
			Assert.True(missing.Length == 0, $"{locale}: missing {missing.Length} keys, e.g. {string.Join(", ", missing.Take(10))}");
			Assert.True(extra.Length == 0, $"{locale}: extra {extra.Length} keys, e.g. {string.Join(", ", extra.Take(10))}");

			foreach (var pair in english)
			{
				var expected = Placeholders(pair.Value);
				var actual = Placeholders(catalog[pair.Key]);
				Assert.True(expected.SequenceEqual(actual),
					$"{locale}: placeholder mismatch for '{pair.Key}': expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
			}

			// Guard against copying the English catalog into a locale.
			var translated = english.Count(pair => !string.Equals(pair.Value, catalog[pair.Key], StringComparison.Ordinal));
			Assert.True(translated >= 500, $"{locale}: only {translated} of {english.Count} values differ from English; catalog looks untranslated");
		}
	}

	[Fact]
	public void EmbeddedEnglishCatalog_IsLoadedByCultureService()
	{
		_ = CultureService.GetEnglishCatalog();
		Assert.True(CultureService.KeyCount >= 1598, $"CultureService.KeyCount={CultureService.KeyCount}");
	}
}
