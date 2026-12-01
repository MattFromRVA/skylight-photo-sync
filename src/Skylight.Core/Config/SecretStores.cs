namespace Skylight.Core.Config;

/// <summary>Builds the <see cref="SecretStore"/> every command reads and writes secrets through.</summary>
public static class SecretStores
{
    /// <summary>Test hook: the Keychain every command uses instead of the real one (or none).</summary>
    internal static Func<IKeychain?>? KeychainFactory { get; set; }

    /// <summary>
    /// The macOS Keychain through <c>security</c>, or null for secrets.toml only: on any other OS,
    /// and whenever <see cref="AppPaths.HomeEnvVar"/> is set, so tests never touch the real Keychain.
    /// </summary>
    public static IKeychain? CreateKeychain()
    {
        if (KeychainFactory is not null)
        {
            return KeychainFactory();
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppPaths.HomeEnvVar)))
        {
            return null;
        }

        return SecurityCliKeychain.IsSupported ? new SecurityCliKeychain() : null;
    }

    /// <summary>Where secrets are read from and written to: the Keychain first, secrets.toml as the fallback.</summary>
    public static SecretStore Create(AppPaths paths) => new(paths.SecretsFile, CreateKeychain());
}
