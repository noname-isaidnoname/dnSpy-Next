using System;
using System.IO;
using System.Linq;
using DnSpy.App.Services;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LegacyExtensionSettingsMigrationTests
{
    private const string ExtensionGuid = "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE";

    private const string Xml = """
<settings>
  <section _="34CF0AF5-D265-4393-BC68-9B8C9B8EA622" ThemeGuid="64EFBB2C-0ACA-467C-8389-9FA350376F3F" />
  <section _="AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE" SomeSetting="alpha" Number="42">
    <section _="Child" Enabled="true" Text="hello" />
  </section>
</settings>
""";

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-legacy-ext-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void ClassicXmlUnknownSectionsMigrateIntoLegacyExtensionSettings()
    {
        var dir = CreateTempDir();
        try
        {
            var xml = Path.Combine(dir, "dnSpy.xml");
            File.WriteAllText(xml, Xml);
            var legacy = new LegacySettingsService(dir);
            var settings = new AppSettings();
            var result = LegacySettingsImporter.ImportFile(xml, settings, legacy);
            Assert.True(result.Imported);
            Assert.Equal(1, result.ExtensionSectionsImported);
            Assert.Equal("Dark", settings.Theme);

            var guid = new Guid(ExtensionGuid);
            var section = legacy.GetOrCreateSection(guid);
            Assert.Equal("alpha", section.Attribute<string>("SomeSetting"));
            Assert.Equal(42, section.Attribute<int>("Number"));
            var child = Assert.Single(section.SectionsWithName("Child"));
            Assert.Equal("true", child.Attribute<string>("Enabled"));
            Assert.Equal("hello", child.Attribute<string>("Text"));

            legacy.Save();
            var reloaded = new LegacySettingsService(dir);
            var persisted = reloaded.GetOrCreateSection(guid);
            Assert.Equal("alpha", persisted.Attribute<string>("SomeSetting"));
            var persistedChild = Assert.Single(persisted.SectionsWithName("Child"));
            Assert.Equal("hello", persistedChild.Attribute<string>("Text"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ProfileLoadMigratesExtensionSectionsFromDnSpyXmlOnce()
    {
        var dir = CreateTempDir();
        try
        {
            var profile = Path.Combine(dir, "profile");
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "dnSpy.xml"), Xml);
            var service = new SettingsService(profile);
            var loaded = service.Load();
            Assert.Equal("Dark", loaded.Theme);
            Assert.NotNull(service.LastLegacyImport);
            Assert.Equal(1, service.LastLegacyImport!.ExtensionSectionsImported);
            var legacyPath = Path.Combine(profile, "legacy-extensions", "settings.json");
            Assert.True(File.Exists(legacyPath));
            var legacy = new LegacySettingsService(profile);
            var section = legacy.GetOrCreateSection(new Guid(ExtensionGuid));
            Assert.Equal("alpha", section.Attribute<string>("SomeSetting"));

            // Editing the migrated extension setting and loading the profile again must not overwrite it.
            section.Attribute("SomeSetting", "beta");
            legacy.Save();
            var reloaded = new SettingsService(profile);
            reloaded.Load();
            var legacy2 = new LegacySettingsService(profile);
            Assert.Equal("beta", legacy2.GetOrCreateSection(new Guid(ExtensionGuid)).Attribute<string>("SomeSetting"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
