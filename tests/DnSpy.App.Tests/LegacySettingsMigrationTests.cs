using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LegacySettingsMigrationTests
{
    private const string OldXml = """
<settings>
  <section _="071CF92D-ACFA-46A1-8EEF-DFAC1D01E644" AllowMoreThanOneInstance="false" />
  <section _="34CF0AF5-D265-4393-BC68-9B8C9B8EA622" ThemeGuid="61AA341E-281D-4154-985F-C81E9269034B" ShowAllThemes="true" />
  <section _="4D05C47D-3F6A-429E-9CB3-232E10D45468" UIName="de" />
  <section _="1ACE15FD-D689-40DC-B1E7-6EEC25B3116F" RestoreAssemblies="false" RestoreTabs="false" DecompileFullType="false" />
  <section _="611A864B-FD4E-4505-8C5F-0165CD09B77A" CheckForUpdatesOnStartup="true" />
  <section _="642B9276-3C9A-4EFE-9B3B-D62046824B18">
    <section _="file" name="C:\Work\One.dll" />
    <section _="file" name="C:\Work\Two.dll" />
  </section>
  <section _="3E04ABE0-FD5E-4938-B40C-F86AA0FA377D" SyntaxHighlight="false" SingleClickExpandsTreeViewChildren="false" ShowAssemblyVersion="false" ShowAssemblyPublicKeyToken="true" ShowToken="false" FilterDraggedItems="2" MemberKind0="0" MemberKind1="1" MemberKind2="2" MemberKind3="3" MemberKind4="4" />
  <section _="53863C11-DF95-43F2-8F86-5E9DFCCE6893">
    <section _="FileLists" name="My List">
      <section _="FileList" name="My List">
        <section _="File" name="C:\Lib\One.dll" />
        <section _="File" name="C:\Lib\Missing.dll" type="57E89016-3E28-43A2-88C0-42D067520C14" />
      </section>
      <section _="FileList" name="Other">
        <section _="File" name="C:\Lib\Two.dll" />
      </section>
    </section>
  </section>
  <section _="33E1988B-8EFF-4F4C-A064-FA99A7D0C64D">
    <section _="SavedWindowState" Bounds="10,20,1500,950" IsFullScreen="true" WindowState="2" />
    <section _="MainWindowControlState">
      <section _="ToolWindow" location="1" index="0" is-horizontal="false">
        <section _="Group" index="0"><section _="Content" g="A13FFEAD-9F74-4456-9204-034EDBDE3244" /></section>
      </section>
      <section _="ToolWindow" location="3" index="0" is-horizontal="false">
        <section _="Group" index="0"><section _="Content" g="90A45E97-727E-4F31-8692-06E19218D99A" /></section>
      </section>
    </section>
  </section>
  <section _="6A7E565D-DC09-4AAE-A7C8-E86A835FCBFC" LanguageGuid="9EF276FD-3293-42A4-B48A-1D6A69086B3D" />
  <section _="6745457F-254B-4B7B-90F1-F948F0721C3B" DecompilationObject0="0" DecompilationObject1="1" DecompilationObject2="2" DecompilationObject3="3" DecompilationObject4="4" ShowTokenAndRvaComments="false" SortMembers="true" ShowXmlDocumentation="false" UseDebugSymbols="false" HexadecimalNumbers="true" TypeAddInternalModifier="false" MemberAddPrivateModifier="false" OneCustomAttributePerLine="false" EmitCalliAsInvocationExpression="true" InsertParenthesesForReadability="false" FullyQualifyAllTypes="true" />
  <section _="DD6752B1-5336-4601-A9B2-0879E18AE9F3" ShowILComments="false" ShowXmlDocumentation="false" ShowTokenAndRvaComments="false" ShowILBytes="false" SortMembers="true" ShowPdbInfo="false" HexadecimalNumbers="true" />
  <section _="B744AE6D-24E0-47A3-ACF6-388ECCB1C65A">
    <section _="ThemeFontSettings" name="text">
      <section _="FontSettings" theme-guid="64EFBB2C-0ACA-467C-8389-9FA350376F3F" font-family="Fira Code" font-size="15.5" />
    </section>
    <section _="ThemeFontSettings" name="OutputWindow">
      <section _="FontSettings" theme-guid="64EFBB2C-0ACA-467C-8389-9FA350376F3F" font-family="Cascadia Mono" font-size="11.5" />
    </section>
    <section _="ThemeFontSettings" name="HexEditor">
      <section _="FontSettings" theme-guid="64EFBB2C-0ACA-467C-8389-9FA350376F3F" font-family="Consolas" font-size="13" />
    </section>
  </section>
  <section _="0118143A-DAAA-4614-9DE4-034B028F791E" SyntaxHighlight="false" />
  <section _="5E4C09BE-8239-4275-B797-DCBCE63AEFC4" ShowTokens="false" ShowModuleNames="true" ShowParameterTypes="false" ShowParameterNames="false" ShowDeclaringTypes="false" ShowReturnTypes="false" ShowNamespaces="true" ShowIntrinsicTypeKeywords="false" />
  <section _="EAA1BE38-7A55-44AF-AD93-5B7EE2327EDD">
    <section _="Bookmark" IsEnabled="false" Name="Cook©0041Book" Labels="alpha, beta">
      <section _="BML" __BMT="DotNetBody" Token="100663297" Offset="4" AssemblyFullName="DnSpy.SampleLibrary, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null" ModuleName="DnSpy.SampleLibrary.dll" TokenString="System.Void DnSpy.SampleLibrary.TaskBoard::Run()" />
    </section>
  </section>
  <section _="91F1ED94-1BEA-4853-9240-B542A7D022CA" UseHexadecimal="false" SyntaxHighlight="false" UseDigitSeparators="true" AutoOpenLocalsWindow="false" UseMemoryModules="true" PropertyEvalAndFunctionCalls="false" UseStringConversionFunction="false" PreventManagedDebuggerDetection="false" AntiIsDebuggerPresent="false" AntiCheckRemoteDebuggerPresent="false" AntiNtRaiseHardError="true" AntiCloseHandle="false" IgnoreBreakInstructions="true" BreakAllProcesses="false" EnableManagedDebuggingAssistants="false" EnableJustMyCodeDebugging="true" StepOverCodeInSystemModules="true" OnlyStepIntoCodeInPrimaryModule="true" HighlightChangedVariables="false" ShowRawStructureOfObjects="true" SortParameters="true" SortLocals="true" GroupParametersAndLocalsTogether="true" ShowCompilerGeneratedVariables="true" ShowDecompilerGeneratedVariables="false" HideCompilerGeneratedMembers="false" RespectHideMemberAttributes="false" HideDeprecatedError="true" SuppressJITOptimization_SystemModules="false" SuppressJITOptimization_ProgramModules="false" FocusActiveProcess="false" FocusDebuggerWhenProcessBreaks="false" ShowReturnValues="false" RedirectGuiConsoleOutput="false" ShowOnlyPublicMembers="true" ShowRawLocals="true" AsyncDebugging="false" StepOverPropertiesAndOperators="false" IgnoreUnhandledExceptions="true" FullString="true" />
  <section _="FBC6039C-8A7A-49DC-9C32-52C1B73DE0A3">
    <section _="Breakpoint" IsEnabled="true" Labels="bp1, bp2">
      <section _="BPL" Token="100663297" Offset="0" AssemblyFullName="DnSpy.SampleLibrary, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null" ModuleName="DnSpy.SampleLibrary.dll" Method="System.Void DnSpy.SampleLibrary.TaskBoard::Run()" />
      <section _="Condition" Kind="1" Condition="x &gt; 2" />
      <section _="HitCount" Kind="2" Count="5" />
      <section _="Filter" Filter="ThreadId == 1" />
      <section _="Trace" Message="hit" Continue="false" />
    </section>
  </section>
  <section _="A7C5956E-593B-4B04-A237-F837CF17E44E">
    <section _="Breakpoint" IsEnabled="false" ModuleName="foo.dll" Order="3" />
  </section>
  <section _="102DCD2E-BE0A-477C-B4D0-600C5CA28A6A">
    <section _="Category" Name="CLR">
      <section _="Exception" IdKind="1" Code="12345" Description="Desc" DiffType="2" Flags="1">
        <section _="Conditions" Type="0" Condition="My.dll" />
      </section>
      <section _="Exception" IdKind="2" Name="Removed.Exception" DiffType="1" />
    </section>
  </section>
  <section _="4052EF89-2381-4CD0-B296-A5497C204B98">
    <section _="Watch" Index="0"><section _="Expression" Value="x" /><section _="Expression" Value="y" /></section>
    <section _="Watch" Index="2"><section _="Expression" Value="z" /></section>
  </section>
  <section _="7280C4EB-1135-4F39-B6E0-57BD0A2454D6" ShowReturnTypes="false" ShowParameterTypes="true" ShowParameterNames="false" ShowParameterValues="true" ShowModuleNames="false" ShowDeclaringTypes="true" ShowNamespaces="false" ShowIntrinsicTypeKeywords="false" ShowTokens="false" />
  <section _="87C84585-355B-4BF2-B5EE-C61BC1975552" ShowProgramOutputMessages="false" ShowModuleLoadMessages="false" ShowThreadExitMessages="false" ShowExceptionMessages="false" />
  <section _="0A9208EC-CFAB-41C2-82C6-FCDA44A8E684" SyntaxHighlight="false" ShowToken="false" SingleClickExpandsChildren="false" />
  <section _="9A826601-8DEA-4FC5-8A54-C40A1CF2AFBB" SearchCaseSensitive="true" SearchIsRegex="true" SearchMatchFormattedString="true" />
  <section _="68377C1D-228A-4317-AB10-11796F6DEB18" SearchLocation="2" SearchType="5" SyntaxHighlight="false" MatchWholeWords="true" CaseSensitive="true" MatchAnySearchTerm="true" SearchDecompiledData="false" SearchFrameworkAssemblies="false" SearchCompilerGeneratedMembers="false" />
  <section _="EF5C4F77-AC84-413B-93AB-4773F0013514" ProjectVersion="VS2022" />
</settings>
""";

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-legacy-xml-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void ImportsFullClassicDnSpyXmlSchema()
    {
        var dir = CreateTempDir();
        try
        {
            var xmlPath = Path.Combine(dir, "dnSpy.xml");
            File.WriteAllText(xmlPath, OldXml);
            var settings = new AppSettings();
            var result = LegacySettingsImporter.ImportFile(xmlPath, settings);
            settings.Normalize();
            Assert.True(result.Imported);
            Assert.True(result.PropertiesApplied > 40);
            Assert.Empty(result.Warnings);

            Assert.False(settings.AllowMoreThanOneInstance);
            Assert.Equal("Blue", settings.Theme);
            Assert.True(settings.ShowAllThemes);
            Assert.Equal("de", settings.UICulture);
            Assert.False(settings.RestoreLastAssemblyOnStartup);
            Assert.False(settings.RestoreTabsOnStartup);
            Assert.False(settings.DecompileFullType);
            Assert.True(settings.CheckForUpdatesOnStartup);
            Assert.Equal(new[] { "C:\\Work\\One.dll", "C:\\Work\\Two.dll" }, settings.RecentFiles);
            Assert.False(settings.ExplorerSyntaxHighlight);
            Assert.False(settings.ExplorerSingleClickExpand);
            Assert.False(settings.ExplorerShowAssemblyVersion);
            Assert.True(settings.ExplorerShowAssemblyPublicKeyToken);
            Assert.False(settings.ExplorerShowMetadataTokens);
            Assert.Equal(2, settings.ExplorerFilterDraggedItems);
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, settings.GetExplorerMemberOrder());

            Assert.Equal(2, settings.SavedAssemblyLists.Count);
            Assert.Equal(new[] { "C:\\Lib\\One.dll", "C:\\Lib\\Missing.dll" }, settings.SavedAssemblyLists.First(l => l.Name == "My List").Files);
            Assert.Equal("My List", settings.OpenListSelectedName);
            Assert.Equal(new[] { "C:\\Lib\\One.dll", "C:\\Lib\\Missing.dll" }, settings.SavedAssemblies);

            Assert.Equal(1500, settings.WindowWidth);
            Assert.Equal(950, settings.WindowHeight);
            Assert.Equal(10, settings.WindowLeft);
            Assert.Equal(20, settings.WindowTop);
            Assert.True(settings.WindowFullScreen);
            Assert.True(settings.WindowMaximized);
            var bookmarksTw = settings.ToolWindows.Single(t => t.Id == "Bookmarks");
            Assert.Equal("Right", bookmarksTw.Side);
            Assert.True(bookmarksTw.Visible);
            Assert.Equal("Vertical", bookmarksTw.Orientation);
            Assert.Equal(0, bookmarksTw.GroupIndex);
            Assert.Equal(0, bookmarksTw.GroupOrder);
            Assert.True(bookmarksTw.IsActive);
            Assert.True(bookmarksTw.GroupActive);
            var outputTw = settings.ToolWindows.Single(t => t.Id == "Output");
            Assert.Equal("Bottom", outputTw.Side);
            Assert.Equal("Vertical", outputTw.Orientation);
            Assert.True(outputTw.IsActive);
            Assert.True(outputTw.GroupActive);

            Assert.Equal("IL", settings.Language);
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, settings.GetCSharpDecompilationOrder());
            Assert.False(settings.ShowTokenAndRvaComments);
            Assert.True(settings.CSharpSortMembers);
            Assert.False(settings.ShowXmlDocumentation);
            Assert.False(settings.UseDebugSymbols);
            Assert.True(settings.CSharpHexadecimalNumbers);
            Assert.False(settings.CSharpTypeAddInternalModifier);
            Assert.False(settings.CSharpMemberAddPrivateModifier);
            Assert.False(settings.CSharpOneCustomAttributePerLine);
            Assert.True(settings.CSharpEmitCalliAsInvocationExpression);
            Assert.False(settings.CSharpInsertParenthesesForReadability);
            Assert.True(settings.CSharpFullyQualifyAllTypes);
            Assert.False(settings.ILShowILComments);
            Assert.False(settings.ILShowXmlDocumentation);
            Assert.False(settings.ILShowTokenAndRvaComments);
            Assert.False(settings.ILShowInstructionBytes);
            Assert.True(settings.ILSortMembers);
            Assert.False(settings.ILShowSequencePoints);
            Assert.False(settings.ILShowLineNumbersAndFilenames);
            Assert.True(settings.ILHexadecimalNumbers);
            Assert.Equal("Fira Code", settings.EditorFontFamily);
            Assert.Equal(15.5, settings.FontSize);
            Assert.Equal("Cascadia Mono", settings.OutputFontFamily);
            Assert.Equal(11.5, settings.OutputFontSize);
            Assert.Equal("Consolas", settings.HexFontFamily);
            Assert.Equal(13, settings.HexFontSize);
            Assert.False(settings.BookmarksSyntaxHighlight);
            Assert.False(settings.BookmarksShowTokens);
            Assert.True(settings.BookmarksShowModuleNames);
            Assert.True(settings.BookmarksShowNamespaces);

            var bookmark = Assert.Single(settings.Bookmarks);
            Assert.Equal("CookABook", bookmark.Name);
            Assert.Equal(new[] { "alpha", "beta" }, bookmark.Labels);
            Assert.False(bookmark.Enabled);
            Assert.Equal(0x06000001, bookmark.Token);
            Assert.Equal("DnSpy.SampleLibrary.dll", bookmark.ModuleName);
            Assert.Contains("TaskBoard::Run", bookmark.MemberName);

            Assert.False(settings.DebuggerUseHexadecimal);
            Assert.False(settings.DebuggerSyntaxHighlight);
            Assert.True(settings.DebuggerUseDigitSeparators);
            Assert.False(settings.DebuggerAutoOpenLocalsWindow);
            Assert.True(settings.DebuggerUseMemoryModules);
            Assert.True(settings.DebuggerAntiNtRaiseHardError);
            Assert.True(settings.DebuggerEnableJustMyCodeDebugging);
            Assert.True(settings.DebuggerFullString);
            Assert.True(settings.DebuggerIgnoreUnhandledExceptions);

            var bp = Assert.Single(settings.DebuggerBreakpoints);
            Assert.True(bp.Enabled);
            Assert.Equal("System.Void DnSpy.SampleLibrary.TaskBoard::Run()", bp.FunctionName);
            Assert.Equal("x > 2", bp.Condition);
            Assert.Equal(1, bp.ConditionKind);
            Assert.Equal(">=5", bp.HitCondition);
            Assert.Equal("ThreadId == 1", bp.Filter);
            Assert.Equal("hit", bp.LogMessage);
            Assert.False(bp.ContinueOnHit);
            Assert.Equal("bp1, bp2", bp.Labels);
            var mbp = Assert.Single(settings.DebuggerModuleBreakpoints);
            Assert.Equal("foo.dll", mbp.NamePattern);
            Assert.False(mbp.Enabled);
            Assert.Equal(3, mbp.Order);
            var ex = Assert.Single(settings.DebuggerExceptionSettings);
            Assert.Equal("0x00003039", ex.Name);
            Assert.Equal("CLR", ex.Category);
            Assert.Equal(12345, ex.Code);
            Assert.False(ex.IsDefault);
            Assert.True(ex.BreakWhenThrown);
            Assert.Equal("My.dll", Assert.Single(ex.Conditions).ModuleName);
            Assert.Equal(new[] { "x", "y" }, settings.DebuggerWatch1);
            Assert.Equal(new[] { "z" }, settings.DebuggerWatch3);
            Assert.False(settings.DebuggerCallStackShowReturnType);
            Assert.False(settings.DebuggerCallStackShowParameterNames);
            Assert.False(settings.DebuggerCallStackShowModuleNames);
            Assert.False(settings.DebuggerOutputShowProgramStdout);
            Assert.False(settings.DebuggerOutputShowModuleEvents);
            Assert.False(settings.DebuggerOutputShowThreadEvents);
            Assert.False(settings.DebuggerOutputShowExceptionEvents);
            Assert.False(settings.AnalyzerSyntaxHighlight);
            Assert.False(settings.AnalyzerShowTokens);
            Assert.False(settings.AnalyzerSingleClickExpands);
            Assert.True(settings.StringSearcherMatchCase);
            Assert.True(settings.StringSearcherUseRegex);
            Assert.True(settings.StringSearcherMatchFormattedString);
            Assert.Equal(2, settings.SearchLocation);
            Assert.Equal(6, settings.SearchType);
            Assert.False(settings.SearchSyntaxHighlight);
            Assert.True(settings.SearchWholeWord);
            Assert.True(settings.SearchMatchCase);
            Assert.True(settings.SearchMatchAnyTerm);
            Assert.False(settings.SearchDecompiledData);
            Assert.False(settings.SearchFrameworkAssemblies);
            Assert.False(settings.SearchCompilerGeneratedMembers);
            Assert.Equal("VS2022", settings.ExportToProjectVersion);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void AutomaticFirstRunImportRunsOnceAndPersistsJsonProfile()
    {
        var dir = CreateTempDir();
        try
        {
            var profile = Path.Combine(dir, "profile");
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "dnSpy.xml"), OldXml);
            var first = new SettingsService(profile);
            var loaded = first.Load();
            Assert.NotNull(first.LastLegacyImport);
            Assert.True(first.LastLegacyImport!.Imported);
            Assert.Equal("Blue", loaded.Theme);
            var jsonPath = Path.Combine(profile, "settings.json");
            Assert.True(File.Exists(jsonPath));
            Assert.Contains("\"Theme\": \"Blue\"", File.ReadAllText(jsonPath));

            // Second load reads the saved JSON profile and does not re-import the old XML.
            File.WriteAllText(Path.Combine(profile, "dnSpy.xml"), "<settings><section _=\"34CF0AF5-D265-4393-BC68-9B8C9B8EA622\" ThemeGuid=\"B3D71E74-C353-4206-9AD1-05847BE95CBE\" /></settings>");
            var second = new SettingsService(profile);
            var loadedAgain = second.Load();
            Assert.Null(second.LastLegacyImport);
            Assert.Equal("Blue", loadedAgain.Theme);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ExplicitImportSettingsFileAndLegacySettingsFileOptionWork()
    {
        var dir = CreateTempDir();
        try
        {
            var xmlPath = Path.Combine(dir, "old.xml");
            File.WriteAllText(xmlPath, OldXml);
            var profile = Path.Combine(dir, "profile");
            var service = new SettingsService(profile);
            var result = service.ImportLegacySettings(xmlPath);
            Assert.True(result.Imported);
            Assert.True(File.Exists(Path.Combine(profile, "settings.json")));
            var reloaded = new SettingsService(profile).Load();
            Assert.Equal("IL", reloaded.Language);
            Assert.Equal("Fira Code", reloaded.EditorFontFamily);

            // Baseline --settings-file <dnSpy.xml> also imports XML directly.
            var settingsPath = new SettingsService(Path.Combine(dir, "p2"), xmlPath).Load();
            Assert.Equal("Blue", settingsPath.Theme);
            Assert.Equal(1500, settingsPath.WindowWidth);

            // CLI option parsing.
            var options = DnSpy.App.Automation.AppOptions.Parse(new[] { "--import-settings", xmlPath });
            Assert.Equal(Path.GetFullPath(xmlPath), options.ImportSettingsPath);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void BookmarkImportAcceptsClassicExportedXml()
    {
        var dir = CreateTempDir();
        try
        {
            var path = Path.Combine(dir, "bookmarks.xml");
            File.WriteAllText(path, """
<settings>
  <section _="EAA1BE38-7A55-44AF-AD93-5B7EE2327EDD">
    <section _="Bookmark" IsEnabled="true" Name="Exported" Labels="one,two">
      <section _="BML" __BMT="DotNetToken" Token="33554440" AssemblyFullName="Test, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null" ModuleName="Test.dll" />
    </section>
  </section>
</settings>
""");
            var imported = BookmarksSerializer.Import(path);
            var bookmark = Assert.Single(imported);
            Assert.Equal("Exported", bookmark.Name);
            Assert.Equal(new[] { "one", "two" }, bookmark.Labels);
            Assert.Equal(0x02000008, bookmark.Token);
            Assert.True(bookmark.Enabled);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void HighContrastThemeImportsToSelectableThemeId()
    {
        var dir = CreateTempDir();
        try
        {
            var xmlPath = Path.Combine(dir, "dnSpy.xml");
            File.WriteAllText(xmlPath, """
<settings>
  <section _="34CF0AF5-D265-4393-BC68-9B8C9B8EA622" ThemeGuid="D0EA082A-BF0D-439F-B396-547C29D97E37" ShowAllThemes="true" />
</settings>
""");
            var settings = new AppSettings();
            var result = LegacySettingsImporter.ImportFile(xmlPath, settings);
            settings.Normalize();
            Assert.True(result.Imported);
            Assert.Equal("hc", settings.Theme);
            ThemeManager.Apply(ThemeKind.Dark);
            ThemeManager.LoadThemes();
            Assert.True(ThemeManager.Apply(settings.Theme));
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.Current.Kind);
            Assert.True(ThemeManager.Current.IsHighContrast);
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SavedTabsImportClassicPathContentAndUiSections()
    {
        var dir = CreateTempDir();
        try
        {
            var assemblyPath = Path.Combine(dir, "DnSpy.SampleLibrary.dll");
            File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, assemblyPath);
            var escapedPath = System.Security.SecurityElement.Escape(assemblyPath.ToUpperInvariant())!;
            var xmlPath = Path.Combine(dir, "dnSpy.xml");
            File.WriteAllText(xmlPath, $"""
<settings>
  <section _="53863C11-DF95-43F2-8F86-5E9DFCCE6893">
    <section _="TabGroupWindow" name="Main" index="0" is-horizontal="true">
      <section _="TabGroup" index="1">
        <section _="Tab">
          <section _="Content" _g_="DE0390B0-747C-4F53-9CFF-1D10B93DD5DD" Language="F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0" />
          <section _="UI" CaretAffinity="0" CaretVirtualSpaces="0" CaretPosition="40" ViewportLeft="0" TopLinePosition="0" TopLineVerticalDistance="0" />
          <section _="TabUI" zoom="1.5" />
          <section _="Path">
            <section _="Name" id="AB10C139-2735-4595-9E47-2EE0EE247C6D" name="{escapedPath}" />
            <section _="Name" id="21FE74FA-4413-4F4F-964C-63DC966D66CC" name="DnSpy.SampleLibrary" />
            <section _="Name" id="EB18E75B-3627-405F-B7A0-B2F38FCDC071" name="DnSpy.SampleLibrary.TaskBoard" />
          </section>
        </section>
        <section _="Tab">
          <section _="Content" _g_="DE0390B0-747C-4F53-9CFF-1D10B93DD5DD" Language="9EF276FD-3293-42A4-B48A-1D6A69086B3D" />
          <section _="UI" CaretPosition="180" TopLinePosition="90" />
          <section _="TabUI" zoom="1" />
          <section _="Path">
            <section _="Name" id="AB10C139-2735-4595-9E47-2EE0EE247C6D" name="{escapedPath}" />
            <section _="Name" id="21FE74FA-4413-4F4F-964C-63DC966D66CC" name="DnSpy.SampleLibrary" />
            <section _="Name" id="EB18E75B-3627-405F-B7A0-B2F38FCDC071" name="DnSpy.SampleLibrary.TaskBoard" />
          </section>
        </section>
      </section>
    </section>
  </section>
</settings>
""");
            var settings = new AppSettings();
            var result = LegacySettingsImporter.ImportFile(xmlPath, settings);
            settings.Normalize();
            Assert.True(result.Imported);
            Assert.Equal(2, settings.SavedTabs.Count);
            var first = settings.SavedTabs[0];
            Assert.Equal(Path.GetFullPath(assemblyPath), first.AssemblyPath);
            Assert.NotEqual(0, first.NodeToken);
            Assert.Equal("DnSpy.SampleLibrary.TaskBoard", first.NodeFullName);
            Assert.Equal("Type", first.NodeKind);
            Assert.Equal("CSharp", first.DocumentKind);
            Assert.Equal("CSharp", first.Language);
            Assert.Equal(150, first.ZoomLevel);
            Assert.Equal(40, first.CaretCharOffset);
            Assert.False(first.IsActive);
            var second = settings.SavedTabs[1];
            Assert.Equal("IL", second.DocumentKind);
            Assert.Equal("IL", second.Language);
            Assert.Equal(100, second.ZoomLevel);
            Assert.Equal(180, second.CaretCharOffset);
            Assert.Equal(90, second.TopLineCharOffset);
            Assert.True(second.IsActive);
            Assert.Equal("Horizontal", Assert.Single(settings.SavedTabGroups).Orientation);
            Assert.Equal(0, settings.SavedActiveTabGroupIndex);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task SavedTabsClassicPositionsRestoreOnStartup()
    {
        var dir = CreateTempDir();
        try
        {
            var assemblyPath = Path.Combine(dir, "DnSpy.SampleLibrary.dll");
            File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, assemblyPath);
            var escapedPath = System.Security.SecurityElement.Escape(assemblyPath.ToUpperInvariant())!;
            var profile = Path.Combine(dir, "profile");
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "dnSpy.xml"), $"""
<settings>
  <section _="34CF0AF5-D265-4393-BC68-9B8C9B8EA622" ThemeGuid="64EFBB2C-0ACA-467C-8389-9FA350376F3F" />
  <section _="1ACE15FD-D689-40DC-B1E7-6EEC25B3116F" RestoreAssemblies="true" RestoreTabs="true" />
  <section _="53863C11-DF95-43F2-8F86-5E9DFCCE6893">
    <section _="TabGroupWindow" name="Main" index="0" is-horizontal="true">
      <section _="TabGroup" index="0">
        <section _="Tab">
          <section _="Content" _g_="DE0390B0-747C-4F53-9CFF-1D10B93DD5DD" Language="F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0" />
          <section _="UI" CaretPosition="180" TopLinePosition="90" />
          <section _="TabUI" zoom="1" />
          <section _="Path">
            <section _="Name" id="AB10C139-2735-4595-9E47-2EE0EE247C6D" name="{escapedPath}" />
            <section _="Name" id="21FE74FA-4413-4F4F-964C-63DC966D66CC" name="DnSpy.SampleLibrary" />
            <section _="Name" id="EB18E75B-3627-405F-B7A0-B2F38FCDC071" name="DnSpy.SampleLibrary.TaskBoard" />
          </section>
        </section>
      </section>
    </section>
  </section>
</settings>
""");
            var service = new SettingsService(profile);
            var loaded = service.Load();
            Assert.True(loaded.RestoreTabsOnStartup);
            Assert.Single(loaded.SavedTabs);
            var vm = new MainWindowViewModel(service, new HeadlessDialogService());
            try
            {
                var deadline = Environment.TickCount64 + 15000;
                while (vm.Documents.Count == 0 && Environment.TickCount64 < deadline)
                {
                    await Task.Delay(10);
                    Dispatcher.UIThread.RunJobs();
                }
                var doc = Assert.Single(vm.Documents);
                Assert.Contains("TaskBoard", doc.Title);
                var text = doc.Text;
                var offset = Math.Clamp(180, 0, text.Length);
                int line = 1, column = 1;
                for (int i = 0; i < offset; i++)
                {
                    if (text[i] == '\n') { line++; column = 1; }
                    else if (text[i] != '\r') column++;
                }
                Assert.Equal(line, doc.CaretLine);
                Assert.Equal(column, doc.CaretColumn);
                Assert.True(doc.ScrollOffset >= 0);
            }
            finally
            {
                vm.Workspace.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ExportToProjectVersionImportsAndIsNotMigratedAsExtensionSection()
    {
        var dir = CreateTempDir();
        try
        {
            var xml = Path.Combine(dir, "dnSpy.xml");
            File.WriteAllText(xml, """
<settings>
  <section _="EF5C4F77-AC84-413B-93AB-4773F0013514" ProjectVersion="VS2019" />
</settings>
""");
            var legacy = new LegacySettingsService(dir);
            var settings = new AppSettings { ExportToProjectVersion = "VS2010" };
            var result = LegacySettingsImporter.ImportFile(xml, settings, legacy);
            Assert.True(result.Imported);
            Assert.Equal("VS2019", settings.ExportToProjectVersion);
            Assert.Equal(1, result.PropertiesApplied);
            Assert.Equal(0, result.ExtensionSectionsImported);
            Assert.Empty(legacy.Sections);

            // Unknown values fall back to the app's default VS2010 parser result.
            var xml2 = Path.Combine(dir, "dnSpy2.xml");
            File.WriteAllText(xml2, """
<settings>
  <section _="EF5C4F77-AC84-413B-93AB-4773F0013514" ProjectVersion="NotAVersion" />
</settings>
""");
            var settings2 = new AppSettings { ExportToProjectVersion = "VS2022" };
            var result2 = LegacySettingsImporter.ImportFile(xml2, settings2);
            Assert.Equal("VS2010", settings2.ExportToProjectVersion);
            Assert.Equal(1, result2.PropertiesApplied);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
