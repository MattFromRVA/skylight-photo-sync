using Skylight.Core.Config;
using Tomlyn.Model;
using static Skylight.Core.Config.TomlReader;

namespace Skylight.Extensions.PhotoSync.Config;

/// <summary>Reads the photo sync tables of config.toml described in spec §6.8.</summary>
public static class ConfigLoader
{
    public static AppConfig LoadConfig(string path)
    {
        var root = ParseFile(path);

        var source = ReadSource(Table(root, "source"));
        var limits = Table(root, "limits");
        var image = Table(root, "image");
        var email = Table(root, "email");
        var smtp = Table(root, "smtp");
        var alerts = Table(root, "alerts");
        var schedule = Table(root, "schedule");
        var rotation = ReadRotation(Table(root, "rotation"));
        var delivery = ReadDelivery(Table(root, "delivery"));

        // Email delivery cannot work without both tables. API delivery needs neither, but a table that
        // is there is still read in full: [smtp] sends alert emails and [email] from is how pruning
        // matches emailed photos.
        var emailRequired = delivery.Method == DeliveryMethod.Email;
        var hasSmtp = emailRequired || smtp is not null;

        // Spec 6.7: alerts go to the SMTP username unless [alerts] email says otherwise.
        var smtpUsername = hasSmtp ? RequireString(smtp, "smtp", "username") : null;
        var emailConfig = emailRequired || email is not null
            ? new EmailConfig(
                To: RequireStringList(email, "email", "to"),
                From: RequireString(email, "email", "from"),
                MaxAttachments: GetInt(email, "email", "max_attachments") ?? 12,
                MaxTotalBytes: GetLong(email, "email", "max_total_bytes") ?? 17_000_000L)
            : null;
        var smtpConfig = smtpUsername is not null
            ? new SmtpConfig(
                Host: RequireString(smtp, "smtp", "host"),
                Port: GetInt(smtp, "smtp", "port") ?? 587,
                Username: smtpUsername)
            : null;
        var alertEmail = GetString(alerts, "alerts", "email");

        return new AppConfig(
            Source: source,
            Limits: new LimitsConfig(
                MaxItemsPerRun: GetInt(limits, "limits", "max_items_per_run") ?? 25),
            Image: new ImageConfig(
                MaxLongEdge: GetInt(image, "image", "max_long_edge") ?? 2048,
                JpegQuality: GetInt(image, "image", "jpeg_quality") ?? 88),
            Email: emailConfig,
            Smtp: smtpConfig,
            Alerts: new AlertsConfig(
                Email: string.IsNullOrWhiteSpace(alertEmail) ? smtpConfig?.Username : alertEmail),
            Schedule: new ScheduleConfig(
                IntervalMinutes: GetInt(schedule, "schedule", "interval_minutes") ?? 60))
        {
            Rotation = rotation,
            Delivery = delivery,
        };
    }

    private static SourceConfig ReadSource(TomlTable? source)
    {
        var modeText = GetString(source, "source", "mode") ?? "album";
        SourceMode mode;
        if (modeText.Equals("album", StringComparison.OrdinalIgnoreCase))
        {
            mode = SourceMode.Album;
        }
        else if (modeText.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            mode = SourceMode.All;
        }
        else
        {
            throw new ConfigException($"[source] mode must be \"album\" or \"all\", got \"{modeText}\".");
        }

        var albumName = GetString(source, "source", "album_name");
        if (mode == SourceMode.Album && string.IsNullOrWhiteSpace(albumName))
        {
            throw new ConfigException("[source] album_name is required when mode = \"album\".");
        }

        // The default depends on the mode and applies only when the key is absent.
        var lookbackDays = GetInt(source, "source", "lookback_days") ?? (mode == SourceMode.Album ? 0 : 30);
        if (lookbackDays < 0)
        {
            throw new ConfigException("[source] lookback_days must not be negative.");
        }

        if (mode == SourceMode.All && lookbackDays == 0)
        {
            throw new ConfigException(
                "[source] lookback_days = 0 is not allowed when mode = \"all\"; it would select every photo in the library.");
        }

        var includeVideos = GetBool(source, "source", "include_videos") ?? false;

        return new SourceConfig(mode, albumName, lookbackDays, includeVideos);
    }

    private static DeliveryConfig ReadDelivery(TomlTable? delivery)
    {
        var methodText = GetString(delivery, "delivery", "method") ?? "email";
        DeliveryMethod method;
        if (methodText.Equals("email", StringComparison.OrdinalIgnoreCase))
        {
            method = DeliveryMethod.Email;
        }
        else if (methodText.Equals("api", StringComparison.OrdinalIgnoreCase))
        {
            method = DeliveryMethod.Api;
        }
        else
        {
            throw new ConfigException($"[delivery] method must be \"email\" or \"api\", got \"{methodText}\".");
        }

        return new DeliveryConfig(method, GetStringList(delivery, "delivery", "frames").Select(name => name.Trim()).ToList());
    }

    private static RotationConfig ReadRotation(TomlTable? rotation)
    {
        var defaults = RotationConfig.Disabled;
        var keep = GetInt(rotation, "rotation", "keep") ?? defaults.Keep;
        if (keep < 1)
        {
            throw new ConfigException("[rotation] keep must be at least 1.");
        }

        var maxDeletes = GetInt(rotation, "rotation", "max_deletes_per_run") ?? defaults.MaxDeletesPerRun;
        if (maxDeletes < 1)
        {
            throw new ConfigException("[rotation] max_deletes_per_run must be at least 1.");
        }

        var wait = GetInt(rotation, "rotation", "arrival_wait_minutes") ?? defaults.ArrivalWaitMinutes;
        if (wait < 0)
        {
            throw new ConfigException("[rotation] arrival_wait_minutes must not be negative.");
        }

        var frameName = GetString(rotation, "rotation", "frame_name");
        return new RotationConfig(
            Enabled: GetBool(rotation, "rotation", "enabled") ?? false,
            Keep: keep,
            MaxDeletesPerRun: maxDeletes,
            FrameName: string.IsNullOrWhiteSpace(frameName) ? null : frameName.Trim(),
            ArrivalWaitMinutes: wait);
    }
}
