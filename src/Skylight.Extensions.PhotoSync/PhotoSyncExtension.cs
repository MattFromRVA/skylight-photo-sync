using System.CommandLine;
using Skylight.Core.Extensions;
using Skylight.Extensions.PhotoSync.Commands;

namespace Skylight.Extensions.PhotoSync;

/// <summary>Sends new Amazon Photos to the Skylight frame and rotates old ones off it.</summary>
public sealed class PhotoSyncExtension : ISkylightExtension
{
    public string Name => "photo-sync";

    public IReadOnlyList<Command> CreateCommands() =>
    [
        LoginCommand.Create(),
        LogoutCommand.Create(),
        RunCommand.Create(),
        PruneCommand.Create(),
        StatusCommand.Create(),
        TestEmailCommand.Create(),
        TestUploadCommand.Create(),
        InstallLaunchdCommand.Create(),
        UninstallLaunchdCommand.Create(),
        ResetCommand.Create(),
        RecordFixturesCommand.Create(),
    ];
}
