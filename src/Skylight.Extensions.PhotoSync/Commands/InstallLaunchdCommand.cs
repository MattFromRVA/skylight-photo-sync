using System.CommandLine;
using Skylight.Core;
using Skylight.Core.Config;
using Skylight.Core.Infrastructure;
using Skylight.Extensions.PhotoSync.Config;
using Skylight.Scheduling.Launchd;

namespace Skylight.Extensions.PhotoSync.Commands;

/// <summary><c>install-launchd</c>: write the LaunchAgent plist and load it.</summary>
public static class InstallLaunchdCommand
{
    public static Command Create()
    {
        var command = new Command(
            "install-launchd",
            "Write and load the LaunchAgent that runs 'skylight-sync run' on the configured interval.");

        command.SetAction(async (parseResult, ct) =>
        {
            var stdout = parseResult.InvocationConfiguration.Output;
            var stderr = parseResult.InvocationConfiguration.Error;
            try
            {
                var cfg = ConfigLoader.LoadConfig(AppPaths.Resolve().ConfigFile);
                var programPath = Environment.ProcessPath
                    ?? throw new LaunchdException("Could not determine the path of the running program.");
                var environment = LaunchdInstaller.ForwardedEnvironment(Environment.GetEnvironmentVariable);
                var installer = new LaunchdInstaller(new ProcessRunner(), LaunchdInstaller.DefaultPlistDir);
                var plist = await installer.InstallAsync(cfg.Schedule.IntervalMinutes, programPath, ct, environment);
                stdout.WriteLine(plist);
                foreach (var (name, value) in environment)
                {
                    stdout.WriteLine($"forwarding {name}={value} to the agent");
                }
                return 0;
            }
            catch (Exception ex) when (ex is ConfigException or LaunchdException or IOException or UnauthorizedAccessException)
            {
                stderr.WriteLine($"install-launchd failed: {ex.Message}");
                return 1;
            }
        });

        return command;
    }
}
