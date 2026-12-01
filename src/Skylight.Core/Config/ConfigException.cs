namespace Skylight.Core.Config;

/// <summary>Raised for any problem with config.toml or secrets.toml; the message is user-facing.</summary>
public sealed class ConfigException : Exception
{
    public ConfigException(string message)
        : base(message)
    {
    }

    public ConfigException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
