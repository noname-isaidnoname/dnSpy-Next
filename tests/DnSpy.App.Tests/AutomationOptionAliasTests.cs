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
}
