using DnSpy.App.Automation;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class AutomationOptionAliasTests
{
    [Fact]
    public void AppOptions_AutomateSeparateAndColonAliasesWork()
    {
        var separate = AppOptions.Parse(["--automate", "/tmp/script.txt", "/tmp/sample.dll", "--automate-noexit"]);
        Assert.Equal("/tmp/script.txt", separate.AutomationScript);
        Assert.True(separate.AutomationNoExit);
        Assert.True(separate.HasAutomation);
        Assert.True(separate.Multiple);
        Assert.False(separate.RunInSingleInstance);
        Assert.Contains("/tmp/sample.dll", separate.Files);

        var colon = AppOptions.Parse(["--automate:/tmp/script2.txt", "--profile", "/tmp/prof"]);
        Assert.Equal("/tmp/script2.txt", colon.AutomationScript);
        Assert.False(colon.AutomationNoExit);
        Assert.Equal("/tmp/prof", colon.ProfileDirectory);

        var bare = AppOptions.Parse(["--automate"]);
        Assert.NotNull(bare.AutomationScript);
        Assert.EndsWith("automate.txt", bare.AutomationScript, StringComparison.OrdinalIgnoreCase);

        var modern = AppOptions.Parse(["--automation=/tmp/script3.txt", "--automation-noexit"]);
        Assert.Equal("/tmp/script3.txt", modern.AutomationScript);
        Assert.True(modern.AutomationNoExit);
    }

    [Fact]
    public void AppOptions_UnknownExtensionArgumentsMatchClassicForms()
    {
        var parsed = AppOptions.Parse(["--my-ext:value", "--my-flag", "-x:1", "--my-ext:ignored", "sample.dll"]);
        Assert.Equal("value", parsed.UserArgs["--my-ext"]);
        Assert.True(parsed.UserArgs.ContainsKey("--my-flag"));
        Assert.Equal("", parsed.UserArgs["--my-flag"]);
        Assert.Equal("1", parsed.UserArgs["-x"]);
        Assert.Contains("/", parsed.Files[0]);
        Assert.Single(parsed.Files);

        // Known options that require values still fail as real usage errors.
        Assert.Throws<ArgumentException>(() => AppOptions.Parse(["--profile"]));
        Assert.Throws<ArgumentException>(() => AppOptions.Parse(["--extension-directory"]));
    }

    [Fact]
    public void AppOptions_UnknownExtensionArgumentsCoverColonEqualsBareAndTerminatorForms()
    {
        var parsed = AppOptions.Parse(
        [
            "--colon:value:with:colons",
            "--equals=value=with=equals",
            "--bare",
            "-short",
            "-short-colon:7",
            "--colon:ignored-second-value",
            "--",
            "--after-terminator:value",
            "file.dll",
        ]);
        Assert.Equal("value:with:colons", parsed.UserArgs["--colon"]);
        Assert.Equal("value=with=equals", parsed.UserArgs["--equals"]);
        Assert.True(parsed.UserArgs.ContainsKey("--bare"));
        Assert.Equal("", parsed.UserArgs["--bare"]);
        Assert.Equal("", parsed.UserArgs["-short"]);
        Assert.Equal("7", parsed.UserArgs["-short-colon"]);
        Assert.DoesNotContain("--after-terminator", parsed.UserArgs.Keys);
        Assert.Equal(2, parsed.Files.Count);
        Assert.EndsWith("--after-terminator:value", parsed.Files[0]);
        Assert.EndsWith("file.dll", parsed.Files[1]);
    }

    [Fact]
    public void AppOptions_SearchForAndSearchInUseBaselineAliases()
    {
        var parsed = AppOptions.Parse(["--search", "TaskBoard", "--search-for", "method", "--search-in", "selected-files"]);
        Assert.Equal("TaskBoard", parsed.Search);
        Assert.Equal("method", parsed.SearchFor);
        Assert.Equal("selected-files", parsed.SearchIn);
        Assert.True(AppOptions.TryMapSearchForKind("m", out var method) && method == 15);
        Assert.True(AppOptions.TryMapSearchForKind("type", out var type) && type == 1);
        Assert.True(AppOptions.TryMapSearchForKind("asm", out var assembly) && assembly == 4);
        Assert.True(AppOptions.TryMapSearchForKind("lit", out var literal) && literal == 21);
        Assert.True(AppOptions.TryMapSearchForKind("pm-loc", out var paramLocal) && paramLocal == 25);
        Assert.False(AppOptions.TryMapSearchForKind("no-such-kind", out _));
        Assert.True(AppOptions.TryMapSearchInScope("a", out var all) && all == 0);
        Assert.True(AppOptions.TryMapSearchInScope("all-files", out var allFiles) && allFiles == 0);
        Assert.True(AppOptions.TryMapSearchInScope("sel", out var selected) && selected == 1);
        Assert.True(AppOptions.TryMapSearchInScope("selected-files", out selected) && selected == 1);
        Assert.True(AppOptions.TryMapSearchInScope("same-dir", out var sameDir) && sameDir == 2);
        Assert.True(AppOptions.TryMapSearchInScope("folder", out var folder) && folder == 2);
        Assert.True(AppOptions.TryMapSearchInScope("sel-type", out var selectedType) && selectedType == 3);
        Assert.True(AppOptions.TryMapSearchInScope("type", out selectedType) && selectedType == 3);
        Assert.False(AppOptions.TryMapSearchInScope("no-such-scope", out _));
    }
}
