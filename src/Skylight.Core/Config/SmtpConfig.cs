namespace Skylight.Core.Config;

/// <summary><c>[smtp]</c> in config.toml (the password lives in secrets.toml).</summary>
public sealed record SmtpConfig(string Host, int Port, string Username);
