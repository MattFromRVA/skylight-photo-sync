using Skylight.Core.Config;
using Skylight.TestSupport;

namespace Skylight.Core.Tests;

public class SecretsTomlTests
{
    [Fact]
    public void Secrets_file_must_be_0600()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");
        File.WriteAllText(path, """
            [smtp]
            password = "not-a-real-password"
            """);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var ex = Assert.Throws<ConfigException>(() => SecretsToml.Load(path));

        Assert.Contains("0600", ex.Message);
    }

    [Fact]
    public void WriteSecrets_sets_0600()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");
        var secrets = new Secrets("sid-placeholder", "ubid-placeholder", "at-placeholder", "smtp-placeholder");

        SecretsToml.Write(path, secrets);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(secrets, SecretsToml.Load(path));
    }

    [Fact]
    public void WriteSecrets_tightens_existing_loose_file()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");
        File.WriteAllText(path, "");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        var secrets = new Secrets("sid-placeholder", "ubid-placeholder", "at-placeholder", "smtp-placeholder");

        SecretsToml.Write(path, secrets);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(secrets, SecretsToml.Load(path));
    }

    [Fact]
    public void WriteSecrets_failure_leaves_previous_file_intact()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");
        SecretsToml.Write(path, new Secrets("sid-placeholder", "ubid-placeholder", "at-placeholder", "smtp-placeholder"));
        var before = File.ReadAllBytes(path);
        var homeMode = File.GetUnixFileMode(home.Dir);
        File.SetUnixFileMode(home.Dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            Assert.ThrowsAny<UnauthorizedAccessException>(() =>
                SecretsToml.Write(path, new Secrets(null, null, null, null, AmazonRefreshToken: "refresh-placeholder")));

            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Equal(["secrets.toml"], Directory.GetFiles(home.Dir).Select(Path.GetFileName));
        }
        finally
        {
            File.SetUnixFileMode(home.Dir, homeMode);
        }
    }

    [Fact]
    public void WriteSecrets_to_a_directory_path_fails_and_leaves_no_temp_file()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");
        Directory.CreateDirectory(path);

        Assert.ThrowsAny<IOException>(() => SecretsToml.Write(path, new Secrets(null, null, null, "smtp-placeholder")));

        Assert.True(Directory.Exists(path));
        Assert.Empty(Directory.GetFiles(home.Dir));
    }

    [Fact]
    public void WriteSecrets_omits_null_values()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");

        SecretsToml.Write(path, new Secrets(null, null, null, "smtp-placeholder"));

        var loaded = SecretsToml.Load(path);
        Assert.Null(loaded.AmazonSessionId);
        Assert.Null(loaded.AmazonUbid);
        Assert.Null(loaded.AmazonAt);
        Assert.Equal("smtp-placeholder", loaded.SmtpPassword);
    }

    [Fact]
    public void Accepts_dash_and_underscore_cookie_keys()
    {
        using var home = new TestHome();
        var dashed = WriteSecretsFile(home, "dashed.toml", """
            [amazon]
            session-id = "sid-placeholder"
            ubid-main = "ubid-placeholder"
            at-main = "at-placeholder"
            """);
        var underscored = WriteSecretsFile(home, "underscored.toml", """
            [amazon]
            session_id = "sid-placeholder"
            ubid_main = "ubid-placeholder"
            at_main = "at-placeholder"
            """);

        var fromDashed = SecretsToml.Load(dashed);
        var fromUnderscored = SecretsToml.Load(underscored);

        Assert.Equal("at-placeholder", fromDashed.AmazonAt);
        Assert.Equal("sid-placeholder", fromDashed.AmazonSessionId);
        Assert.Equal("ubid-placeholder", fromDashed.AmazonUbid);
        Assert.Equal(fromDashed, fromUnderscored);
    }

    [Fact]
    public void Secrets_roundtrip_refresh_token()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");
        var secrets = new Secrets(
            AmazonSessionId: null,
            AmazonUbid: null,
            AmazonAt: null,
            SmtpPassword: "smtp-placeholder",
            AmazonRefreshToken: "Atnr|PLACEHOLDER_REFRESH_TOKEN_NOT_REAL",
            AmazonDeviceSerial: "ABCDEFGHIJ0123456789KLMNOPQRST0123456789");

        SecretsToml.Write(path, secrets);

        Assert.Equal(secrets, SecretsToml.Load(path));
        var text = File.ReadAllText(path);
        Assert.Contains("[amazon]", text);
        Assert.Contains("refresh_token = ", text);
        Assert.Contains("device_serial = ", text);
        Assert.DoesNotContain("session_id", text);
        Assert.DoesNotContain("at_main", text);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void Secrets_without_any_amazon_keys_load_with_nulls()
    {
        using var home = new TestHome();
        var path = WriteSecretsFile(home, "secrets.toml", """
            [smtp]
            password = "smtp-placeholder"
            """);

        var loaded = SecretsToml.Load(path);

        Assert.Null(loaded.AmazonRefreshToken);
        Assert.Null(loaded.AmazonDeviceSerial);
        Assert.Null(loaded.AmazonAt);
        Assert.Equal("smtp-placeholder", loaded.SmtpPassword);
    }

    [Fact]
    public void Skylight_sign_in_round_trips_through_secrets()
    {
        using var home = new TestHome();
        var path = Path.Combine(home.Dir, "secrets.toml");
        var secrets = new Secrets(
            null, null, null, "smtp-placeholder", AmazonRefreshToken: "refresh-placeholder",
            SkylightEmail: "me@example.com", SkylightPassword: "skylight-placeholder");

        SecretsToml.Write(path, secrets);

        Assert.Equal(secrets, SecretsToml.Load(path));
        Assert.Contains("[skylight]", File.ReadAllText(path));
    }

    private static string WriteSecretsFile(TestHome home, string name, string contents)
    {
        var path = Path.Combine(home.Dir, name);
        File.WriteAllText(path, contents);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return path;
    }
}
