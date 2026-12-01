using System.CommandLine;
using System.Reflection;
using Skylight.Cli.Commands;
using Skylight.Core.Extensions;
using Skylight.Extensions.PhotoSync;

namespace Skylight.Cli;

/// <summary>
/// Builds the command-line root and runs it against the supplied writers so
/// that tests can capture output without touching the real console.
/// </summary>
public static class App
{
    public const string Name = "skylight-sync";

    /// <summary>The extensions this tool ships. A new one is added here and nowhere else in the host.</summary>
    public static IReadOnlyList<ISkylightExtension> Extensions { get; } = [new PhotoSyncExtension()];

    /// <summary>
    /// The version this build was stamped with: the csproj <c>Version</c>, or the release tag
    /// when the publish workflow passes <c>-p:Version=</c>.
    /// </summary>
    public static string Version { get; } = DisplayVersion(
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>Drops the <c>+&lt;commit&gt;</c> suffix the SDK appends to the informational version.</summary>
    internal static string DisplayVersion(string? informationalVersion)
    {
        var version = informationalVersion?.Split('+')[0];
        return string.IsNullOrEmpty(version) ? "unknown" : version;
    }

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct = default)
    {
        var root = BuildRootCommand();
        var parseResult = root.Parse(args);
        var configuration = new InvocationConfiguration
        {
            Output = stdout,
            Error = stderr,
        };
        return await parseResult.InvokeAsync(configuration, ct);
    }

    private static RootCommand BuildRootCommand()
    {
        var root = new RootCommand("Emails new Amazon Photos to a Skylight Calendar on a Mac schedule.");

        // Replace the built-in version option so the output goes to the supplied writer
        // and uses the tool's own name rather than the assembly's.
        foreach (var builtIn in root.Options.OfType<VersionOption>().ToList())
        {
            root.Options.Remove(builtIn);
        }

        var versionOption = new Option<bool>("--version")
        {
            Description = "Show version information",
            Arity = ArgumentArity.Zero,
        };
        root.Options.Add(versionOption);
        foreach (var command in Extensions.SelectMany(extension => extension.CreateCommands()))
        {
            root.Subcommands.Add(command);
        }

        root.Subcommands.Add(ImportSecretsCommand.Create());

        root.SetAction(parseResult =>
        {
            if (parseResult.GetValue(versionOption))
            {
                parseResult.InvocationConfiguration.Output.WriteLine($"{Name} {Version}");
                return 0;
            }

            parseResult.InvocationConfiguration.Error.WriteLine("No command given. Run with --help for usage.");
            return 1;
        });

        return root;
    }
}
