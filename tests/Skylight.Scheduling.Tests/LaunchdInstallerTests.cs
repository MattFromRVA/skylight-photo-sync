using System.Xml.Linq;
using Skylight.Core;
using Skylight.Core.Config;
using Skylight.Scheduling.Launchd;
using Skylight.TestSupport;

namespace Skylight.Scheduling.Tests;

public class LaunchdInstallerTests
{
    private const int _uid = 501;
    private const string _program = "/Users/matt/.dotnet/tools/skylight-sync";

    [Fact]
    public void RenderPlist_contains_interval_and_label()
    {
        var plist = LaunchdInstaller.RenderPlist(_program, 90, "/Users/matt/Library/Logs/sync.log");

        var dict = ParsePlistDict(plist);
        Assert.Equal("com.mattfromrva.skylight-photo-sync", LaunchdInstaller.Label);
        Assert.Equal(LaunchdInstaller.Label, dict["Label"].Value);
        Assert.Equal("5400", dict["StartInterval"].Value);
        Assert.Equal("true", dict["RunAtLoad"].Name.LocalName);
        Assert.Equal([_program, "run"], dict["ProgramArguments"].Elements("string").Select(e => e.Value));
        Assert.Equal("/Users/matt/Library/Logs/sync.log", dict["StandardOutPath"].Value);
        Assert.Equal("/Users/matt/Library/Logs/sync.log", dict["StandardErrorPath"].Value);
    }

    [Fact]
    public void RenderPlist_escapes_xml_in_paths()
    {
        var plist = LaunchdInstaller.RenderPlist("/Apps/Tools & Co/skylight-sync", 60, "/logs/<sync>.log");

        var dict = ParsePlistDict(plist);
        Assert.Equal("/Apps/Tools & Co/skylight-sync", dict["ProgramArguments"].Elements("string").First().Value);
        Assert.Equal("/logs/<sync>.log", dict["StandardOutPath"].Value);
    }

    [Fact]
    public void RenderPlist_includes_environment_variables_when_given()
    {
        var env = new Dictionary<string, string> { ["DOTNET_ROOT"] = "/opt/homebrew/opt/dotnet/libexec" };

        var plist = LaunchdInstaller.RenderPlist(_program, 60, "/logs/sync.log", env);

        var dict = ParsePlistDict(plist);
        var variables = ParseDict(dict["EnvironmentVariables"]);
        Assert.Equal("/opt/homebrew/opt/dotnet/libexec", variables["DOTNET_ROOT"].Value);
    }

    [Fact]
    public void RenderPlist_omits_environment_block_when_none()
    {
        var plist = LaunchdInstaller.RenderPlist(_program, 60, "/logs/sync.log");

        Assert.DoesNotContain("EnvironmentVariables", plist);
        Assert.False(ParsePlistDict(plist).ContainsKey("EnvironmentVariables"));
    }

    [Fact]
    public void ForwardedEnvironment_includes_dotnet_root_only_when_set()
    {
        var set = LaunchdInstaller.ForwardedEnvironment(name => name == "DOTNET_ROOT" ? "/opt/homebrew/opt/dotnet/libexec" : null);
        var unset = LaunchdInstaller.ForwardedEnvironment(_ => null);
        var blank = LaunchdInstaller.ForwardedEnvironment(name => name == "DOTNET_ROOT" ? "  " : "ignored");

        Assert.Equal(new Dictionary<string, string> { ["DOTNET_ROOT"] = "/opt/homebrew/opt/dotnet/libexec" }, set);
        Assert.Empty(unset);
        Assert.Empty(blank);
    }

    [Fact]
    public async Task Install_writes_forwarded_environment_into_plist()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, Path.Combine(dir.Path, "LaunchAgents"), _uid);
        var env = new Dictionary<string, string> { ["DOTNET_ROOT"] = "/opt/homebrew/opt/dotnet/libexec" };

        var path = await installer.InstallAsync(60, _program, CancellationToken.None, env);

        var dict = ParsePlistDict(await File.ReadAllTextAsync(path));
        Assert.Equal("/opt/homebrew/opt/dotnet/libexec", ParseDict(dict["EnvironmentVariables"])["DOTNET_ROOT"].Value);
    }

    [Fact]
    public async Task Install_writes_plist_and_calls_launchctl()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var plistDir = Path.Combine(dir.Path, "LaunchAgents");
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, plistDir, _uid);

        var path = await installer.InstallAsync(30, _program, CancellationToken.None);

        Assert.Equal(Path.Combine(plistDir, LaunchdInstaller.Label + ".plist"), path);
        Assert.True(File.Exists(path));
        var dict = ParsePlistDict(await File.ReadAllTextAsync(path));
        Assert.Equal("1800", dict["StartInterval"].Value);
        Assert.Equal(Path.Combine(home.Dir, "sync.log"), dict["StandardOutPath"].Value);
        var call = Assert.Single(runner.Calls);
        Assert.Equal("launchctl", call.FileName);
        Assert.Equal(["bootstrap", $"gui/{_uid}", path], call.Args);
        Assert.True(installer.IsInstalled());
    }

    [Fact]
    public async Task Install_falls_back_to_load_when_bootstrap_fails()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner()
            .Enqueue(5, stdErr: "Bootstrap failed: 5: Input/output error\n")
            .Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);

        var path = await installer.InstallAsync(60, _program, CancellationToken.None);

        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal(["bootstrap", $"gui/{_uid}", path], runner.Calls[0].Args);
        Assert.Equal(["load", path], runner.Calls[1].Args);
    }

    [Fact]
    public async Task Install_throws_with_launchctl_stderr_when_both_fail()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner()
            .Enqueue(5, stdErr: "Bootstrap failed: 5: Input/output error\n")
            .Enqueue(1, stdErr: "Load failed: 5: Input/output error\n");
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);

        var ex = await Assert.ThrowsAsync<LaunchdException>(() =>
            installer.InstallAsync(60, _program, CancellationToken.None));

        Assert.Contains("Load failed", ex.Message);
    }

    [Fact]
    public async Task Install_removes_plist_when_launchctl_fails()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner()
            .Enqueue(5, stdErr: "Bootstrap failed: 5: Input/output error\n")
            .Enqueue(1, stdErr: "Load failed: 5: Input/output error\n");
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);

        await Assert.ThrowsAsync<LaunchdException>(() =>
            installer.InstallAsync(60, _program, CancellationToken.None));

        Assert.False(File.Exists(installer.PlistPath));
        Assert.False(installer.IsInstalled());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(40_000_000)]
    public async Task Install_rejects_out_of_range_interval(int minutes)
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);
        var path = await installer.InstallAsync(60, _program, CancellationToken.None);
        var before = await File.ReadAllTextAsync(path);

        var ex = await Assert.ThrowsAsync<LaunchdException>(() =>
            installer.InstallAsync(minutes, _program, CancellationToken.None));

        Assert.Contains("[schedule] interval_minutes", ex.Message);
        Assert.Single(runner.Calls);
        Assert.Equal(before, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Reinstall_boots_out_the_existing_agent_first()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);
        var path = await installer.InstallAsync(60, _program, CancellationToken.None);
        runner.Enqueue(0).Enqueue(0);

        await installer.InstallAsync(15, _program, CancellationToken.None);

        Assert.Equal(3, runner.Calls.Count);
        Assert.Equal(["bootout", $"gui/{_uid}/{LaunchdInstaller.Label}"], runner.Calls[1].Args);
        Assert.Equal(["bootstrap", $"gui/{_uid}", path], runner.Calls[2].Args);
        Assert.Equal("900", ParsePlistDict(await File.ReadAllTextAsync(path))["StartInterval"].Value);
    }

    [Fact]
    public async Task Uninstall_removes_plist()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);
        var path = await installer.InstallAsync(60, _program, CancellationToken.None);
        runner.Enqueue(0);

        await installer.UninstallAsync(CancellationToken.None);

        Assert.False(File.Exists(path));
        Assert.False(installer.IsInstalled());
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal("launchctl", runner.Calls[1].FileName);
        Assert.Equal(["bootout", $"gui/{_uid}/{LaunchdInstaller.Label}"], runner.Calls[1].Args);
    }

    [Fact]
    public async Task Uninstall_falls_back_to_unload_when_bootout_fails()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);
        var path = await installer.InstallAsync(60, _program, CancellationToken.None);
        runner.Enqueue(3, stdErr: "Boot-out failed: 3: No such process\n").Enqueue(0);

        await installer.UninstallAsync(CancellationToken.None);

        Assert.False(File.Exists(path));
        Assert.Equal(["unload", path], runner.Calls[2].Args);
    }

    [Fact]
    public async Task Uninstall_removes_plist_and_throws_when_both_fail()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);
        var path = await installer.InstallAsync(60, _program, CancellationToken.None);
        runner.Enqueue(3, stdErr: "Boot-out failed: 3: No such process\n")
              .Enqueue(1, stdErr: "Unload failed: 113: Could not find specified service\n");

        var ex = await Assert.ThrowsAsync<LaunchdException>(() => installer.UninstallAsync(CancellationToken.None));

        Assert.Contains("Could not find specified service", ex.Message);
        Assert.False(File.Exists(path));
        Assert.False(installer.IsInstalled());
    }

    [Fact]
    public async Task Uninstall_is_a_no_op_when_not_installed()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner();
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);

        await installer.UninstallAsync(CancellationToken.None);

        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task NextRun_is_null_when_agent_is_not_loaded()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(113, stdErr: "Could not find service\n");
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);

        var next = await installer.NextRunAsync(CancellationToken.None);

        Assert.Null(next);
        var call = Assert.Single(runner.Calls);
        Assert.Equal(["print", $"gui/{_uid}/{LaunchdInstaller.Label}"], call.Args);
    }

    [Fact]
    public async Task NextRun_adds_run_interval_to_last_log_write()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var log = AppPaths.Resolve().LogFile;
        await File.WriteAllTextAsync(log, "ran\n");
        var lastRun = new DateTime(2026, 11, 5, 14, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(log, lastRun);
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);
        await installer.InstallAsync(60, _program, CancellationToken.None);
        runner.Enqueue(0, stdOut: $"{LaunchdInstaller.Label} = {{\n\tstate = not running\n\trun interval = 3600 seconds\n\truns = 2\n}}\n");

        var next = await installer.NextRunAsync(CancellationToken.None);

        Assert.Equal(new DateTimeOffset(lastRun).AddHours(1), next);
    }

    [Fact]
    public async Task NextRun_is_null_when_log_has_never_been_written()
    {
        using var dir = new TempDir();
        using var home = new TestHome();
        var runner = new FakeProcessRunner().Enqueue(0);
        var installer = new LaunchdInstaller(runner, dir.Path, _uid);
        await installer.InstallAsync(60, _program, CancellationToken.None);
        runner.Enqueue(0, stdOut: "\trun interval = 3600 seconds\n");

        Assert.Null(await installer.NextRunAsync(CancellationToken.None));
    }

    [MacOnlyFact]
    public async Task RenderPlist_passes_plutil_lint()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, LaunchdInstaller.Label + ".plist");
        await File.WriteAllTextAsync(path, LaunchdInstaller.RenderPlist(_program, 60, "/tmp/sync.log"));

        var result = await new Skylight.Core.Infrastructure.ProcessRunner()
            .RunAsync("plutil", ["-lint", path], CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
    }

    [MacOnlyFact]
    public void Current_uid_is_read_from_libc()
    {
        var uid = NativeUid.Current();

        Assert.NotEqual(0u, uid);
    }

    /// <summary>Parses a plist and returns the top-level dict as key → value element.</summary>
    private static Dictionary<string, XElement> ParsePlistDict(string plist)
    {
        var doc = XDocument.Parse(plist);
        Assert.Equal("plist", doc.Root!.Name.LocalName);
        return ParseDict(doc.Root.Element("dict")!);
    }

    private static Dictionary<string, XElement> ParseDict(XElement dict)
    {
        Assert.Equal("dict", dict.Name.LocalName);
        var result = new Dictionary<string, XElement>();
        var elements = dict.Elements().ToList();
        for (var i = 0; i + 1 < elements.Count; i += 2)
        {
            Assert.Equal("key", elements[i].Name.LocalName);
            result[elements[i].Value] = elements[i + 1];
        }

        return result;
    }
}
