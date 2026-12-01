using System.CommandLine;

namespace Skylight.Core.Extensions;

/// <summary>
/// One add-on for a Skylight device (photo sync today; a daily to-do digest next). The command-line
/// host lists the extensions it ships and adds each one's commands to the root command.
/// </summary>
public interface ISkylightExtension
{
    /// <summary>Short kebab-case name, e.g. <c>photo-sync</c>.</summary>
    string Name { get; }

    /// <summary>The commands this extension adds to the tool, in the order help should list them.</summary>
    IReadOnlyList<Command> CreateCommands();
}
