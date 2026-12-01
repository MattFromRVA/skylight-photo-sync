using Skylight.Cli;
using Skylight.TestSupport;

namespace Skylight.Cli.Tests;

public class LaunchdCommandTests
{
    [Fact]
    public async Task Help_lists_install_and_uninstall_launchd()
    {
        var out_ = new StringWriter();
        var err = new StringWriter();

        var code = await App.RunAsync(["--help"], out_, err);

        Assert.Equal(0, code);
        Assert.Contains("install-launchd", out_.ToString());
        Assert.Contains("uninstall-launchd", out_.ToString());
    }

    [Fact]
    public async Task InstallLaunchd_help_describes_the_command()
    {
        var out_ = new StringWriter();
        var err = new StringWriter();

        var code = await App.RunAsync(["install-launchd", "--help"], out_, err);

        Assert.Equal(0, code);
        Assert.Contains("install-launchd", out_.ToString());
        Assert.Contains("LaunchAgent", out_.ToString());
    }

    [Fact]
    public async Task InstallLaunchd_exits_1_with_one_line_error_when_config_is_missing()
    {
        using var home = new TestHome();
        var out_ = new StringWriter();
        var err = new StringWriter();

        var code = await App.RunAsync(["install-launchd"], out_, err);

        Assert.Equal(1, code);
        var lines = err.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var line = Assert.Single(lines);
        Assert.Contains("config.toml", line);
    }
}
