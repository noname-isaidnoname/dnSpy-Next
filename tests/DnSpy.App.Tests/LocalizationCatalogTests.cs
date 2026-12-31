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

	// Keys whose English values are intentionally identical technical strings in one or more
	// locales: keyboard shortcuts, symbols, format strings, product/version labels, code
	// identifiers, metadata table names and universal UI tokens.
	private static readonly HashSet<string> IntentionalIdenticalKeys = new(StringComparer.Ordinal)
	{
		"About_Wiki",
		"AssemblyExplorerKey",
		"Button_No",
		"Button_OK",
		"CopyKey",
		"DisassemblerDlgTabTitle",
		"ExitAppKey",
		"FindKey",
		"FullScreenKey",
		"GoToMetadata_Index_Label",
		"GoToMetadata_Token_Label",
		"GoToTokenKey",
		"HexToolTipIndex",
		"HexToolTipOffset",
		"NumberBaseFormatString",
		"OpenInNewTabKey",
		"OpenInNewTabKey2",
		"OpenInNewTabKey3",
		"OpenInNewTabKey4",
		"OpenKey",
		"Recreated_0012",
		"Recreated_0126",
		"Recreated_0127",
		"Recreated_0128",
		"Recreated_0150",
		"Recreated_0153",
		"Recreated_0222",
		"Recreated_0230",
		"Recreated_0232",
		"Recreated_0234",
		"Recreated_0236",
		"Recreated_0238",
		"Recreated_0240",
		"Recreated_0241",
		"Recreated_0245",
		"Recreated_0258",
		"Recreated_0268",
		"Recreated_0269",
		"Recreated_0270",
		"Recreated_0271",
		"Recreated_0360",
		"Recreated_0361",
		"Recreated_0362",
		"Recreated_0363",
		"Recreated_0364",
		"Recreated_0394",
		"Recreated_0395",
		"Recreated_0396",
		"Recreated_0397",
		"Recreated_0398",
		"Recreated_0399",
		"Recreated_0400",
		"Recreated_0401",
		"Recreated_0403",
		"Recreated_0445",
		"Recreated_0465",
		"Recreated_0466",
		"Recreated_0467",
		"Recreated_0468",
		"Recreated_0469",
		"Recreated_0519",
		"Recreated_0527",
		"Recreated_0528",
		"Recreated_0531",
		"Recreated_0535",
		"Recreated_0565",
		"Recreated_0579",
		"Recreated_0603",
		"Recreated_0605",
		"Recreated_0607",
		"Recreated_0609",
		"Recreated_0611",
		"Recreated_0613",
		"Recreated_0615",
		"Recreated_0618",
		"Recreated_0630",
		"Recreated_0632",
		"Recreated_0645",
		"Recreated_0651",
		"Recreated_0717",
		"Recreated_0754",
		"Recreated_0755",
		"Recreated_0756",
		"Recreated_0779",
		"Recreated_0780",
		"Recreated_0791",
		"Recreated_0799",
		"Recreated_0800",
		"Recreated_0849",
		"Recreated_0951",
		"Recreated_0977",
		"Recreated_0981",
		"Recreated_0987",
		"Recreated_0988",
		"Recreated_1014",
		"Recreated_3004",
		"Recreated_3009",
		"Recreated_3013",
		"Recreated_3016",
		"Recreated_3017",
		"Recreated_3018",
		"Recreated_3026",
		"Recreated_3027",
		"Recreated_3032",
		"Recreated_3045",
		"Recreated_3058",
		"Recreated_3071",
		"Recreated_3077",
		"Recreated_3079",
		"Recreated_3091",
		"Recreated_3092",
		"Recreated_3095",
		"Recreated_3096",
		"Recreated_3102",
		"Recreated_3105",
		"Recreated_3106",
		"Recreated_3109",
		"Recreated_3110",
		"Recreated_3111",
		"Recreated_3112",
		"Recreated_3113",
		"Recreated_3126",
		"Recreated_3151",
		"Recreated_3152",
		"Recreated_3153",
		"Recreated_3154",
		"Recreated_3165",
		"Recreated_3167",
		"Recreated_3172",
		"Recreated_3186",
		"Recreated_3187",
		"Recreated_3197",
		"Recreated_3209",
		"Recreated_3212",
		"Recreated_3243",
		"Recreated_3245",
		"Recreated_3246",
		"Recreated_3257",
		"Recreated_3264",
		"Recreated_3267",
		"Recreated_3291",
		"Recreated_3292",
		"Recreated_3317",
		"Recreated_3342",
		"Recreated_3343",
		"Recreated_3344",
		"Recreated_3345",
		"Recreated_3346",
		"Recreated_3347",
		"Recreated_3348",
		"Recreated_3349",
		"Recreated_3350",
		"Recreated_3351",
		"Recreated_3352",
		"Recreated_3362",
		"Recreated_3363",
		"Recreated_3364",
		"Recreated_3365",
		"Recreated_3366",
		"Recreated_3367",
		"Recreated_3368",
		"Recreated_3371",
		"Recreated_3372",
		"Recreated_3373",
		"Recreated_3374",
		"Recreated_3375",
		"Recreated_3376",
		"Recreated_3379",
		"Recreated_3380",
		"Recreated_3381",
		"Recreated_3384",
		"Recreated_3385",
		"Recreated_3389",
		"Recreated_3390",
		"Recreated_3391",
		"Recreated_3400",
		"Recreated_3418",
		"Recreated_3420",
		"Recreated_3426",
		"Recreated_3439",
		"Recreated_3440",
		"Recreated_3454",
		"Recreated_3466",
		"Recreated_3470",
		"Recreated_3471",
		"Recreated_3497",
		"Recreated_3502",
		"Recreated_3525",
		"Recreated_3526",
		"Recreated_3530",
		"Recreated_3532",
		"Recreated_3541",
		"Recreated_3550",
		"Recreated_3565",
		"Recreated_3567",
		"Recreated_3568",
		"Recreated_3605",
		"Recreated_3732",
		"Recreated_3733",
		"Recreated_3821",
		"Recreated_3831",
		"Recreated_3880",
		"Recreated_3881",
		"Recreated_3882",
		"Recreated_3883",
		"Recreated_3884",
		"Recreated_3885",
		"Recreated_3886",
		"Recreated_3887",
		"Recreated_3906",
		"Recreated_4000",
		"Recreated_4003",
		"Recreated_4017",
		"Recreated_4026",
		"Recreated_4028",
		"Recreated_4037",
		"Recreated_4040",
		"Recreated_4046",
		"Recreated_4054",
		"Recreated_4059",
		"Recreated_4084",
		"Recreated_4085",
		"Recreated_4086",
		"Recreated_4101",
		"Recreated_4113",
		"Recreated_4116",
		"Recreated_4118",
		"Recreated_4120",
		"Recreated_4126",
		"Recreated_4154",
		"Recreated_4156",
		"Recreated_4207",
		"Recreated_4213",
		"Recreated_4214",
		"Recreated_4215",
		"Recreated_4216",
		"Recreated_4217",
		"Recreated_4219",
		"Recreated_4223",
		"Recreated_4230",
		"Recreated_4231",
		"Recreated_4234",
		"Recreated_4238",
		"Recreated_4255",
		"Recreated_4267",
		"Recreated_4270",
		"Recreated_4284",
		"Recreated_4293",
		"Recreated_4327",
		"Recreated_4358",
		"Recreated_4363",
		"Recreated_4370",
		"Recreated_4374",
		"Recreated_4387",
		"Recreated_4431",
		"Recreated_4468",
		"Recreated_4511",
		"Recreated_4523",
		"Recreated_4524",
		"Recreated_4537",
		"Recreated_4548",
		"Recreated_4549",
		"Recreated_4607",
		"Recreated_4608",
		"Recreated_4609",
		"Recreated_4612",
		"Recreated_4613",
		"Recreated_4614",
		"Recreated_4616",
		"Recreated_4619",
		"Recreated_4680",
		"Recreated_4704",
		"Recreated_4754",
		"Recreated_4755",
		"Recreated_4756",
		"Recreated_4913",
		"Recreated_4918",
		"Recreated_4919",
		"Recreated_4921",
		"Recreated_4926",
		"Recreated_5098",
		"Recreated_5099",
		"Recreated_5140",
		"Recreated_5146",
		"Recreated_5148",
		"Recreated_5149",
		"Recreated_5206",
		"Recreated_5216",
		"Recreated_6004",
		"Recreated_6012",
		"Recreated_6016",
		"Recreated_6018",
		"Recreated_6030",
		"Recreated_6084",
		"Recreated_6093",
		"Recreated_6118",
		"Recreated_6156",
		"Recreated_6251",
		"Recreated_6334",
		"Recreated_6335",
		"Recreated_6341",
		"Recreated_6366",
		"Recreated_6376",
		"Recreated_6398",
		"Recreated_6413",
		"Recreated_6452",
		"Recreated_6467",
		"Recreated_6495",
		"Recreated_6509",
		"Recreated_6510",
		"Recreated_6511",
		"Recreated_6512",
		"Recreated_6515",
		"Recreated_6555",
		"Recreated_6604",
		"Recreated_6605",
		"Recreated_6606",
		"Recreated_6607",
		"Recreated_6617",
		"Recreated_6691",
		"Recreated_6692",
		"Recreated_6814",
		"Recreated_6838",
		"Recreated_6848",
		"Recreated_6877",
		"Recreated_6880",
		"Recreated_6882",
		"Recreated_6883",
		"Recreated_6895",
		"Recreated_6916",
		"Recreated_6922",
		"Recreated_6926",
		"Recreated_6930",
		"Recreated_6931",
		"ReplSettings",
		"SaveKey",
		"SearchWindow_AllAbove_Key",
		"SearchWindow_AssemblyRef",
		"SearchWindow_Event_Key",
		"SearchWindow_Field_Key",
		"SearchWindow_Literal_Key",
		"SearchWindow_Local_Key",
		"SearchWindow_Member_Key",
		"SearchWindow_Method_Key",
		"SearchWindow_ModuleRef",
		"SearchWindow_ParameterLocal_Key",
		"SearchWindow_Parameter_Key",
		"SearchWindow_Property_Key",
		"SearchWindow_Resource_Key",
		"SearchWindow_Type_Key",
		"ShortCutKeyAlt2",
		"ShortCutKeyAlt8",
		"ShortCutKeyAltA",
		"ShortCutKeyAltB",
		"ShortCutKeyAltC",
		"ShortCutKeyAltE",
		"ShortCutKeyAltH",
		"ShortCutKeyAltPlusAnyKey",
		"ShortCutKeyAltR",
		"ShortCutKeyAltRightArrow",
		"ShortCutKeyAltU",
		"ShortCutKeyAltW",
		"ShortCutKeyBackspace",
		"ShortCutKeyCtrl1",
		"ShortCutKeyCtrl2",
		"ShortCutKeyCtrl3",
		"ShortCutKeyCtrl4",
		"ShortCutKeyCtrl5",
		"ShortCutKeyCtrl6",
		"ShortCutKeyCtrl8",
		"ShortCutKeyCtrlA",
		"ShortCutKeyCtrlAltO",
		"ShortCutKeyCtrlAltS",
		"ShortCutKeyCtrlB",
		"ShortCutKeyCtrlC",
		"ShortCutKeyCtrlD",
		"ShortCutKeyCtrlDIGIT",
		"ShortCutKeyCtrlECtrlF",
		"ShortCutKeyCtrlECtrlN",
		"ShortCutKeyCtrlECtrlS",
		"ShortCutKeyCtrlECtrlW",
		"ShortCutKeyCtrlF",
		"ShortCutKeyCtrlF12",
		"ShortCutKeyCtrlF4",
		"ShortCutKeyCtrlG",
		"ShortCutKeyCtrlI",
		"ShortCutKeyCtrlKCtrl8",
		"ShortCutKeyCtrlKCtrlU",
		"ShortCutKeyCtrlK_CtrlK",
		"ShortCutKeyCtrlK_CtrlL",
		"ShortCutKeyCtrlK_CtrlN",
		"ShortCutKeyCtrlK_CtrlP",
		"ShortCutKeyCtrlK_CtrlW",
		"ShortCutKeyCtrlL",
		"ShortCutKeyCtrlM",
		"ShortCutKeyCtrlO",
		"ShortCutKeyCtrlS",
		"ShortCutKeyCtrlShift8",
		"ShortCutKeyCtrlShiftA",
		"ShortCutKeyCtrlShiftB",
		"ShortCutKeyCtrlShiftC",
		"ShortCutKeyCtrlShiftD",
		"ShortCutKeyCtrlShiftH",
		"ShortCutKeyCtrlShiftK",
		"ShortCutKeyCtrlShiftO",
		"ShortCutKeyCtrlShiftP",
		"ShortCutKeyCtrlShiftQ",
		"ShortCutKeyCtrlShiftR",
		"ShortCutKeyCtrlShiftU",
		"ShortCutKeyCtrlShiftV",
		"ShortCutKeyCtrlU",
		"ShortCutKeyCtrlV",
		"ShortCutKeyCtrl_DIGIT",
		"ShortCutKeyDelete",
		"ShortCutKeyEnter",
		"ShortCutKeyEsc",
		"ShortCutKeyF12",
		"ShortCutKeyF2",
		"ShortCutKeyF3",
		"ShortCutKeyF5",
		"ShortCutKeyShiftEsc",
		"ShortCutKeyShiftF3",
		"ShowCodeKey",
		"ToolTip_OpCode",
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
		var staleAllowlist = IntentionalIdenticalKeys.Except(english.Keys).OrderBy(key => key, StringComparer.Ordinal).ToArray();
		Assert.True(staleAllowlist.Length == 0, $"allowlist contains unknown keys: {string.Join(", ", staleAllowlist)}");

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

			// Only explicitly allowlisted technical strings may stay identical to English.
			var identical = english
				.Where(pair => string.Equals(pair.Value, catalog[pair.Key], StringComparison.Ordinal))
				.Select(pair => pair.Key)
				.OrderBy(key => key, StringComparer.Ordinal)
				.ToArray();
			var unexpected = identical.Where(key => !IntentionalIdenticalKeys.Contains(key)).ToArray();
			Assert.True(unexpected.Length == 0,
				$"{locale}: {unexpected.Length} English-identical values are not in the technical allowlist: {string.Join(", ", unexpected.Take(12))}");
			var translated = english.Count(pair => !string.Equals(pair.Value, catalog[pair.Key], StringComparison.Ordinal));
			var minimumTranslated = (int)Math.Ceiling(english.Count * 0.89);
			Assert.True(translated >= minimumTranslated,
				$"{locale}: only {translated} of {english.Count} values differ from English (need at least {minimumTranslated}); catalog has hidden English leftovers");
		}
	}

	[Fact]
	public void EmbeddedEnglishCatalog_IsLoadedByCultureService()
	{
		_ = CultureService.GetEnglishCatalog();
		Assert.True(CultureService.KeyCount >= 1598, $"CultureService.KeyCount={CultureService.KeyCount}");
	}
}
