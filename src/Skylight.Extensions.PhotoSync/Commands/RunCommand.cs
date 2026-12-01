using System.CommandLine;
using System.Globalization;
using Serilog;
using Serilog.Core;
using Skylight.Core;
using Skylight.Core.Alerts;
using Skylight.Core.Api;
using Skylight.Core.Config;
using Skylight.Core.Infrastructure;
using Skylight.Extensions.PhotoSync.Alerts;
using Skylight.Extensions.PhotoSync.Config;
using Skylight.Extensions.PhotoSync.Delivery;
using Skylight.Extensions.PhotoSync.Imaging;
using Skylight.Extensions.PhotoSync.Models;
using Skylight.Extensions.PhotoSync.Pipeline;
using Skylight.Extensions.PhotoSync.Rotation;
using Skylight.Extensions.PhotoSync.Sources;
using Skylight.Extensions.PhotoSync.State;

namespace Skylight.Extensions.PhotoSync.Commands;

/// <summary><c>run</c>: one sync run (spec §6.9). CLI flags override config.toml for this run only.</summary>
public static class RunCommand
{
    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitNeedsLogin = 3;
    public const int ExitLockHeld = 4;

    /// <summary>Prefix of the error recorded on a run whose config.toml or secrets.toml could not be loaded.</summary>
    internal const string ConfigErrorPrefix = "config_error: ";

    private const string _localSourcePrefix = "local:";

    public static Command Create()
    {
        var dryRun = new Option<bool>("--dry-run")
        {
            Description = "List what would be sent without sending or marking anything.",
        };
        var mode = new Option<string?>("--mode")
        {
            Description = "Override [source] mode for this run.",
        };
        mode.AcceptOnlyFromAmong("album", "all");
        var lookbackDays = new Option<int?>("--lookback-days")
        {
            Description = "Override [source] lookback_days for this run (0 = no date bound, album mode only).",
        };
        var limit = new Option<int?>("--limit")
        {
            Description = "Send at most N items this run instead of [limits] max_items_per_run.",
        };
        var source = new Option<string?>("--source")
        {
            Description = "Where photos come from: local:PATH reads a folder. Default: Amazon Photos with the saved login.",
        };

        var command = new Command("run", "Email new photos to the frame.");
        command.Options.Add(dryRun);
        command.Options.Add(mode);
        command.Options.Add(lookbackDays);
        command.Options.Add(limit);
        command.Options.Add(source);

        command.SetAction((parseResult, ct) => ExecuteAsync(
            new Options(
                parseResult.GetValue(dryRun),
                parseResult.GetValue(mode),
                parseResult.GetValue(lookbackDays),
                parseResult.GetValue(limit),
                parseResult.GetValue(source)),
            parseResult.InvocationConfiguration.Output,
            parseResult.InvocationConfiguration.Error,
            ct));

        return command;
    }

    /// <summary>Applies <c>--mode</c> and <c>--lookback-days</c> to the loaded config, with the loader's rules.</summary>
    internal static AppConfig ApplyOverrides(AppConfig cfg, string? modeText, int? lookbackDays)
    {
        var source = cfg.Source;
        if (modeText is not null)
        {
            var mode = modeText.Equals("all", StringComparison.OrdinalIgnoreCase) ? SourceMode.All : SourceMode.Album;
            if (mode == SourceMode.Album && string.IsNullOrWhiteSpace(source.AlbumName))
            {
                throw new ConfigException("--mode album needs [source] album_name in config.toml.");
            }

            // Album mode defaults to "no date bound", which all mode must never inherit.
            var lookback = mode == SourceMode.All && source.Mode == SourceMode.Album && source.LookbackDays == 0
                ? 30
                : source.LookbackDays;
            source = source with { Mode = mode, LookbackDays = lookback };
        }

        if (lookbackDays is { } days)
        {
            if (days < 0)
            {
                throw new ConfigException("--lookback-days must not be negative.");
            }

            source = source with { LookbackDays = days };
        }

        if (source.Mode == SourceMode.All && source.LookbackDays == 0)
        {
            throw new ConfigException("lookback_days = 0 is not allowed in all mode; it would select every photo in the library.");
        }

        return cfg with { Source = source };
    }

    private static async Task<int> ExecuteAsync(Options options, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        if (options.Limit is < 0)
        {
            stderr.WriteLine("run failed: --limit must not be negative.");
            return ExitError;
        }

        var paths = AppPaths.Resolve();
        Logger log;
        try
        {
            log = Logging.Configure(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"run failed: cannot open the log file {paths.LogFile}: {ex.Message}");
            return ExitError;
        }

        using (log)
        {
            try
            {
                return await RunAsync(paths, options, log, stdout, stderr, ct);
            }
            catch (LockHeldException ex)
            {
                log.Warning("run skipped: {Message}", ex.Message);
                stderr.WriteLine(ex.Message);
                return ExitLockHeld;
            }
            catch (ConfigException ex)
            {
                log.Error("run failed: {Message}", ex.Message);
                stderr.WriteLine($"run failed: {ex.Message}");
                return ExitError;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                log.Warning("run cancelled");
                stderr.WriteLine("run cancelled.");
                return ExitError;
            }
            catch (Exception ex)
            {
                log.Error(ex, "run failed");
                stderr.WriteLine($"run failed: {ex.GetType().Name}: {ex.Message}");
                return ExitError;
            }
        }
    }

    private static async Task<int> RunAsync(
        AppPaths paths, Options options, Logger log, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        AppConfig loaded;
        Secrets secrets;
        try
        {
            loaded = ConfigLoader.LoadConfig(paths.ConfigFile);
            secrets = await CommandSupport.LoadSecretsAsync(paths, ct);
        }
        catch (ConfigException ex)
        {
            await RecordConfigErrorAsync(paths, ex.Message, log, ct);
            throw;
        }

        // A bad flag is a typo at the keyboard, not a broken schedule, so it is not recorded as a run.
        var cfg = ApplyOverrides(loaded, options.Mode, options.LookbackDays);

        IPhotoSource source;
        string sourceLabel;
        if (options.Source is null)
        {
            if (!CommandSupport.HasAmazonAuth(secrets))
            {
                stderr.WriteLine($"run failed: {CommandSupport.NotLoggedInMessage}");
                return ExitNeedsLogin;
            }

            source = CommandSupport.CreateAmazonSource(secrets);
            sourceLabel = "amazon";
        }
        else if (options.Source.StartsWith(_localSourcePrefix, StringComparison.Ordinal)
            && options.Source.Length > _localSourcePrefix.Length)
        {
            source = new LocalFolderSource(options.Source[_localSourcePrefix.Length..]);
            sourceLabel = options.Source;
        }
        else
        {
            stderr.WriteLine($"run failed: unknown source '{options.Source}'; use local:PATH or omit --source for Amazon Photos.");
            return ExitError;
        }

        using var disposableSource = source as IDisposable;
        var apiDelivery = cfg.Delivery.Method == DeliveryMethod.Api;
        if ((apiDelivery || cfg.Rotation.Enabled) && !CommandSupport.HasSkylightLogin(secrets))
        {
            var missing = apiDelivery
                ? CommandSupport.SkylightLoginMissingForDeliveryMessage
                : CommandSupport.SkylightLoginMissingMessage;
            stderr.WriteLine($"run failed: {missing}");
            return ExitError;
        }

        using var skylight = apiDelivery || cfg.Rotation.Enabled ? CommandSupport.CreateSkylightClient(secrets, paths) : null;
        var runner = new ProcessRunner();
        var now = () => DateTimeOffset.UtcNow;

        using var store = new StateStore(paths.StateDb);
        var normalizer = new ImageNormalizer(new SipsHeicConverter(runner), cfg.Image);

        // Under API delivery [email] and [smtp] are optional: without them alerts are notifications only.
        var mailer = cfg.Smtp is null ? null : CommandSupport.CreateMailer(cfg.Smtp, secrets);
        var alerter = new Alerter(
            store, mailer, cfg.Alerts.Email ?? "", cfg.Email?.From ?? cfg.Smtp?.Username ?? "", CommandSupport.CreateNotifier(runner), now);
        IPhotoDelivery delivery = apiDelivery
            ? new SkylightApiDelivery(cfg.Delivery, cfg.Rotation, skylight!, store, now)
            : new EmailDelivery(cfg.Email!, cfg.Source, mailer!, store, now);

        // Pruning picks uploaded photos by the ids recorded at upload and emailed ones by [email] from,
        // which API delivery may leave out; then only the uploads are pruned.
        var rotator = skylight is null || !cfg.Rotation.Enabled
            ? null
            : new FrameRotator(cfg.Rotation, cfg.Email?.From, skylight, store, now, CommandSupport.RotationDelay);
        var signInGate = skylight is null ? null : CommandSupport.CreateSkylightSignInGate(secrets, store);
        var pipeline = new SyncPipeline(cfg, source, store, normalizer, delivery, alerter, now, paths.LockFile, rotator, signInGate,
            new RunReporter(options.DryRun, apiDelivery, stdout, log));

        log.Information(
            "run started: mode={Mode} album={Album} lookbackDays={LookbackDays} limit={Limit} dryRun={DryRun} source={Source} delivery={Delivery} rotation={Rotation}",
            cfg.Source.Mode, cfg.Source.AlbumName, cfg.Source.LookbackDays, options.Limit, options.DryRun, sourceLabel,
            apiDelivery ? "api" : "email",
            cfg.Rotation.Enabled ? $"keep {cfg.Rotation.Keep}" : "off");

        var result = await pipeline.RunAsync(options.DryRun, options.Limit, ct);

        var summary = result.DryRun
            ? $"found {result.Found}, would send {result.Sent}, skipped {result.Skipped}, batches {result.Batches}"
                + (cfg.Rotation.Enabled ? $", would recycle {result.Recycled}, would prune {result.Pruned}" : "")
            : $"found {result.Found}, sent {result.Sent}, skipped {result.Skipped}, batches {result.Batches}"
                + (cfg.Rotation.Enabled ? $", recycled {result.Recycled}, pruned {result.Pruned}" : "");
        summary += (result.PrunePaused ? ", pruning paused (Skylight sign-in needed)" : "")
            + (result.DryRun ? " (dry run)" : "");
        stdout.WriteLine(summary);
        if (result.PrunePaused)
        {
            log.Warning("pruning paused: an earlier Skylight sign-in was refused and [skylight] has not changed");
            stderr.WriteLine(CommandSupport.SkylightPausedHint);
        }

        if (result.Error is null)
        {
            log.Information("run finished: {Summary}", summary);
            return ExitOk;
        }

        log.Error("run failed: {Error} ({Summary})", result.Error, summary);
        stderr.WriteLine($"run failed: {result.Error}");
        if (result.Error == SyncPipeline.SkylightSignInNeededError)
        {
            stderr.WriteLine(CommandSupport.SkylightDeliveryPausedHint);
        }
        else if (result.Error.StartsWith(SyncPipeline.SkylightSignInFailedErrorPrefix, StringComparison.Ordinal))
        {
            stderr.WriteLine(apiDelivery ? CommandSupport.SkylightDeliveryPausedHint : CommandSupport.SkylightPausedHint);
        }

        return result.Error is SyncPipeline.NeedsLoginError or SyncPipeline.AuthExpiredError
            ? ExitNeedsLogin
            : ExitError;
    }

    /// <summary>
    /// Records a failed run for a config.toml or secrets.toml that cannot be loaded, so a broken config under
    /// launchd reaches the repeated-failure alert instead of failing silently. Without a config there is no
    /// mail server or alert address, so that alert is a notification only. Best effort: the run fails anyway.
    /// </summary>
    private static async Task RecordConfigErrorAsync(AppPaths paths, string message, ILogger log, CancellationToken ct)
    {
        try
        {
            using var store = new StateStore(paths.StateDb);
            var error = ConfigErrorPrefix + message;
            store.RecordFailedRun(error);
            var failures = store.ConsecutiveFailures();
            if (failures >= SyncPipeline.RepeatedFailureThreshold)
            {
                var alerter = new Alerter(
                    store, mailer: null, alertTo: "", from: "", CommandSupport.CreateNotifier(new ProcessRunner()), () => DateTimeOffset.UtcNow);
                await alerter.AlertAsync(
                    AlertKind.RepeatedFailure, SyncPipeline.RepeatedFailureTitle, SyncPipeline.RepeatedFailureBody(failures, error), ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Warning(ex, "could not record the config error as a failed run");
        }
    }

    /// <summary>Decimal units, to match the byte limits in config.toml (17_000_000 reads as 17.0 MB).</summary>
    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1_000 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        < 999_500 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_000d:0} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_000_000d:0.0} MB"),
    };

    private static string ItemCount(int count) => count == 1 ? "1 item" : $"{count} items";

    /// <summary>
    /// A dry run lists every delivery (an email, or one photo uploaded to one frame), its items and every
    /// skip on stdout. A real run keeps stdout to the summary line and writes one log line per delivery
    /// and per skip instead.
    /// </summary>
    private sealed class RunReporter(bool dryRun, bool apiDelivery, TextWriter stdout, ILogger log) : IRunReporter
    {
        public void Delivered(DeliveryReport delivery)
        {
            var items = ItemCount(delivery.Items.Count);
            var size = FormatSize(delivery.TotalBytes);
            if (!dryRun)
            {
                if (apiDelivery)
                {
                    log.Information(
                        "uploaded {Number} to frame {Frame}: {Items}, {Size}", delivery.Number, delivery.Destination, items, size);
                }
                else
                {
                    log.Information(
                        "sent email {Number} to {Recipient}: {Items}, {Size}", delivery.Number, delivery.Destination, items, size);
                }

                return;
            }

            stdout.WriteLine(apiDelivery
                ? $"upload {delivery.Number} to frame \"{delivery.Destination}\": {items}, {size}"
                : $"email {delivery.Number} to {delivery.Destination}: {items}, {size}");
            foreach (var entry in delivery.Items)
            {
                stdout.WriteLine(
                    $"  {Date(entry.Item)}  {entry.Item.Name}  {FormatSize(entry.Bytes)}" + (entry.Recycled ? "  (resend)" : ""));
            }
        }

        public void Skipped(Item item, SkipReason reason, string detail)
        {
            if (dryRun)
            {
                stdout.WriteLine($"skipped: {Date(item)}  {item.Name}  {reason}: {detail}");
            }

            // With include_videos off every video is skipped again on every run; logging each would bury the rest.
            if (reason != SkipReason.VideoDisabled)
            {
                log.Warning("skipped {Name}: {Reason}: {Detail}", item.Name, reason, detail);
            }
        }

        private static string Date(Item item) => item.CapturedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private sealed record Options(bool DryRun, string? Mode, int? LookbackDays, int? Limit, string? Source);
}
