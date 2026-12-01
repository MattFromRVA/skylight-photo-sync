using Tomlyn;
using Tomlyn.Model;
using static Skylight.Core.Config.TomlReader;

namespace Skylight.Core.Config;

/// <summary>Reads and writes secrets.toml (spec §6.8): mode 0600, replaced atomically.</summary>
public static class SecretsToml
{
    private const UnixFileMode _secretsMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode _groupOrOtherBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public static Secrets Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new ConfigException($"Secrets file not found: {path}");
        }

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & _groupOrOtherBits) != 0)
            {
                throw new ConfigException(
                    $"{path} is accessible by other users; it must be mode 0600. Fix with: chmod 600 \"{path}\"");
            }
        }

        var root = ParseFile(path);
        var amazon = Table(root, "amazon");
        var smtp = Table(root, "smtp");
        var skylight = Table(root, "skylight");

        return new Secrets(
            AmazonSessionId: GetStringEither(amazon, "amazon", "session_id", "session-id"),
            AmazonUbid: GetStringEither(amazon, "amazon", "ubid_main", "ubid-main"),
            AmazonAt: GetStringEither(amazon, "amazon", "at_main", "at-main"),
            SmtpPassword: GetString(smtp, "smtp", "password"),
            AmazonRefreshToken: GetString(amazon, "amazon", "refresh_token"),
            AmazonDeviceSerial: GetString(amazon, "amazon", "device_serial"),
            SkylightEmail: GetString(skylight, "skylight", "email"),
            SkylightPassword: GetString(skylight, "skylight", "password"));
    }

    public static void Write(string path, Secrets s)
    {
        var root = new TomlTable();

        var amazon = new TomlTable();
        AddIfPresent(amazon, "refresh_token", s.AmazonRefreshToken);
        AddIfPresent(amazon, "device_serial", s.AmazonDeviceSerial);
        AddIfPresent(amazon, "session_id", s.AmazonSessionId);
        AddIfPresent(amazon, "ubid_main", s.AmazonUbid);
        AddIfPresent(amazon, "at_main", s.AmazonAt);
        if (amazon.Count > 0)
        {
            root["amazon"] = amazon;
        }

        var smtp = new TomlTable();
        AddIfPresent(smtp, "password", s.SmtpPassword);
        if (smtp.Count > 0)
        {
            root["smtp"] = smtp;
        }

        var skylight = new TomlTable();
        AddIfPresent(skylight, "email", s.SkylightEmail);
        AddIfPresent(skylight, "password", s.SkylightPassword);
        if (skylight.Count > 0)
        {
            root["skylight"] = skylight;
        }

        var text = TomlSerializer.Serialize(root);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write a new file, created already locked down, next to the target and move it over the
        // target: an existing secrets file is either fully replaced or left untouched, and the
        // contents are never readable by other users.
        var temp = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = _secretsMode;
        }

        try
        {
            using (var stream = new FileStream(temp, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(text);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, _secretsMode);
        }
    }

    private static void AddIfPresent(TomlTable table, string key, string? value)
    {
        if (value is not null)
        {
            table[key] = value;
        }
    }
}
