# Skylight Photo Sync v1 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Each task below is also a GitHub issue in the v1 milestone; one task per agent session; issue number = task number.

**Goal:** (v1) A Mac-scheduled CLI that emails new Amazon Photos (from one album or all photos, within a lookback window) to a Skylight household address, never twice, and alerts once when Amazon cookies expire. Phase 2 (below) moves adding photos to Skylight's app API.

**Architecture:** An `IPhotoSource` yields candidate `Item`s; the pipeline filters them through a SQLite sent-state, downloads and normalizes them to JPEG, packs them into size-bounded batches, and hands each batch to an SMTP mailer. Amazon is one `IPhotoSource` implementation built last and verified against live fixtures; `LocalFolderSource` lets everything else be built and tested offline first. Mac-only tools (`sips`, `osascript`, `launchctl`) are called through `IProcessRunner` so tests can fake them.

**Tech Stack:** C# / .NET 10, System.CommandLine, MailKit, Microsoft.Data.Sqlite, Tomlyn, SkiaSharp 4.154.0 (+ `SkiaSharp.NativeAssets.Linux` for CI), Serilog (rolling file), xUnit, `SmtpServer` NuGet (test SMTP stub), GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-11-02-skylight-photo-sync-design.md`

## Global Constraints

- .NET 10 SDK, `net10.0`, `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `<ImplicitUsings>enable</ImplicitUsings>`, file-scoped namespaces. Root namespace `SkylightPhotoSync`.
- Packaged as a .NET global tool: `<PackAsTool>true</PackAsTool>`, `<ToolCommandName>skylight-sync</ToolCommandName>`, `<PackageId>SkylightPhotoSync</PackageId>`, version `0.1.0`.
- Config at `~/.config/skylight-photo-sync/config.toml`; secrets at `~/.config/skylight-photo-sync/secrets.toml` (must be mode `0600`); state at `~/Library/Application Support/skylight-photo-sync/state.db`; lock at `.../run.lock` beside it; logs at `~/Library/Logs/skylight-photo-sync/sync.log` (rolling, 5 MB × 5). All overridable via `SKYLIGHT_SYNC_HOME` env var (tests set it to a temp dir; layout under it: `config.toml`, `secrets.toml`, `state.db`, `run.lock`, `sync.log`).
- Defaults: `source.mode="album"`, album `lookback_days=0`, all-mode `lookback_days=30`, `include_videos=false`, `max_items_per_run=25`, `max_long_edge=2048`, `jpeg_quality=88`, `max_attachments=12`, `max_total_bytes=17_000_000`, `interval_minutes=60`, video size cap `22_000_000` bytes.
- `lookback_days=0` is refused in `all` mode.
- An item is marked sent only after the SMTP server accepts the message. Items are processed oldest-first (by capture date).
- GPS and all other EXIF are stripped from images after orientation is applied.
- Secrets never appear in logs, test fixtures, or the repo. `.gitignore` excludes `secrets.toml`, `*.db`, `*.log`, `bin/`, `obj/`.
- Quality gate for every PR: `dotnet build -warnaserror`, `dotnet format --verify-no-changes`, `dotnet test` all clean, no network in tests.
- Tests needing a real Mac tool use `[MacOnlyFact]` (skips when not `OSPlatform.OSX`); everything else runs on Linux CI with fakes.
- Commit messages: conventional prefix (`feat:`, `fix:`, `test:`, `chore:`, `docs:`). Each task ends in a PR against `main`.

## Review Focus

Inputs the spec implies but no single task's tests would naturally exercise. Each has a test pinned to the owning task.

1. **Two scheduled runs overlap** (previous run still downloading when launchd fires again): the second must exit immediately without sending. → Task 9 lock-file test.
2. **A single photo larger than `max_total_bytes` even after resize** (e.g. a 40 MB panorama): skipped and recorded as `Oversize`, never blocking the oldest-first queue. → Task 6 + Task 9.
3. **HEIC with EXIF orientation 6 (rotated 90°)**: output JPEG upright with no EXIF. → Task 5.
4. **Cookies expire mid-run after some batches were sent**: already-sent items stay sent, `needs_login` set, exactly one alert, non-zero exit. → Task 9.
5. **Switching `mode` from `album` to `all`** with existing state: nothing previously sent is resent, and the all-mode lookback default (30) applies if `lookback_days` is unset. → Task 2 + Task 9.

---

## File structure

Restructured on 2026-11-30 into a shared core plus extensions; see
`docs/superpowers/specs/2026-11-30-skylight-extensions-restructure-design.md`. The tasks below were
written against the old single project (`src/SkylightPhotoSync`), so their relative file paths
(`Config/Secrets.cs`, `tests/.../FooTests.cs`) now resolve under the project shown here.

```
Skylight.sln
Directory.Build.props                 shared: net10.0, nullable, warnaserror, implicit usings
.editorconfig
.github/workflows/ci.yml
src/Skylight.Core/                    shared by every extension
  AppPaths.cs                         Resolve() honoring SKYLIGHT_SYNC_HOME
  Logging.cs
  Infrastructure/IProcessRunner.cs  ProcessRunner.cs
  Config/Secrets.cs  SecretStore.cs  SecretStores.cs  SecretsToml.cs  IKeychain.cs  SecurityCliKeychain.cs
  Config/TomlReader.cs  ConfigException.cs  SmtpConfig.cs
  Mail/IMailer.cs  SmtpMailer.cs  SendFailedException.cs
  Alerts/INotifier.cs  OsascriptNotifier.cs  Alerter.cs  AlertKind.cs  IAlertLog.cs
  Api/ISkylightClient.cs  SkylightClient.cs  SkylightSignInGate.cs  ISkylightSignInLog.cs  SkylightSignInFailure.cs
  Extensions/ISkylightExtension.cs    Name + CreateCommands()
src/Skylight.Scheduling/
  Launchd/LaunchdInstaller.cs  LaunchdException.cs  NativeUid.cs
src/Skylight.Extensions.PhotoSync/
  PhotoSyncExtension.cs               the commands this extension adds
  Config/AppConfig.cs                 records: SourceConfig, LimitsConfig, ImageConfig, EmailConfig, AlertsConfig, ScheduleConfig, ...; enum SourceMode
  Config/ConfigLoader.cs              LoadConfig
  Models/Item.cs  Window.cs  Batch.cs  SkipReason.cs  ItemKind.cs
  Sources/IPhotoSource.cs             + AuthExpiredException
  Sources/LocalFolderSource.cs
  Sources/Amazon/AmazonPhotosSource.cs  AmazonEndpoints.cs  AmazonDeviceAuth.cs
  Imaging/IHeicConverter.cs  SipsHeicConverter.cs  ImageNormalizer.cs  (+ OversizeException, UnsupportedMediaException)
  State/StateStore.cs  RunRecord.cs  RecordedUpload.cs
  Batching/BatchPacker.cs             PackResult
  Mail/MessageBuilder.cs
  Alerts/AlertTexts.cs
  Delivery/IPhotoDelivery.cs  EmailDelivery.cs  SkylightApiDelivery.cs
  Rotation/FrameRotator.cs
  Pipeline/SyncPipeline.cs  RunResult.cs  IRunReporter.cs  LockHeldException.cs
  Recording/FixtureRecorder.cs
  Commands/*.cs                       one static class per CLI command
src/Skylight.Cli/
  Skylight.Cli.csproj                 PackAsTool, PackageId SkylightPhotoSync, ToolCommandName skylight-sync
  Program.cs                          -> App.RunAsync(args, Console.Out, Console.Error)
  App.cs                              builds the System.CommandLine root from App.Extensions; RunAsync
  Commands/ImportSecretsCommand.cs
tests/Directory.Build.props           xUnit setup shared by the *.Tests projects
tests/Skylight.TestSupport/
  MacOnlyFactAttribute.cs  TestHome.cs (temp SKYLIGHT_SYNC_HOME)  FakeProcessRunner.cs  SmtpStub.cs  FakeSkylightState.cs  ...
  Fixtures/Images/  tiny.jpg  tiny.png  tiny_rot6.heic  tiny.gif  tiny.mp4
  Fixtures/Amazon/  recorded + redacted JSON (Task 12)
  Fixtures/AmazonAuth/  exchange_cookies.json (recorded) + placeholder_*.json (issue #30)
tests/Skylight.Core.Tests/  Skylight.Scheduling.Tests/  Skylight.Extensions.PhotoSync.Tests/  Skylight.Cli.Tests/
  *Tests.cs                           one per module, in the test project of the module's own project
```

Names that changed in the restructure (everything else keeps the name its task gives it):

- `ConfigLoader.LoadSecrets` / `WriteSecrets` are now `SecretsToml.Load` / `Write` (Core); `ConfigLoader` keeps `LoadConfig`.
- `Alerter` takes an `IAlertLog` and `SkylightSignInGate` an `ISkylightSignInLog`; `StateStore` implements both.
- `LaunchdInstaller.InstallAsync` takes `int intervalMinutes` where it took `AppConfig cfg`.
- `CommandSupport.KeychainFactory` / `CreateKeychain()` are now on `SecretStores` (Core); `CommandSupport.CreateSecretStore` forwards to `SecretStores.Create`.
- Namespaces follow the projects: `Skylight.Core.*`, `Skylight.Scheduling.Launchd`, `Skylight.Extensions.PhotoSync.*`, `Skylight.Cli`. The Skylight API client is `Skylight.Core.Api`; `FrameRotator` is `Skylight.Extensions.PhotoSync.Rotation`.

---

### Task 1: Project scaffold and CI

**Files:**
- Create: `SkylightPhotoSync.sln`, `Directory.Build.props`, `.editorconfig`, `src/SkylightPhotoSync/SkylightPhotoSync.csproj`, `Program.cs`, `App.cs`, `Infrastructure/IProcessRunner.cs`, `Infrastructure/ProcessRunner.cs`, `tests/SkylightPhotoSync.Tests/SkylightPhotoSync.Tests.csproj`, `TestSupport/MacOnlyFactAttribute.cs`, `TestSupport/TestHome.cs`, `TestSupport/FakeProcessRunner.cs`, `AppTests.cs`, `.github/workflows/ci.yml`; Modify: `.gitignore` (add `bin/`, `obj/`, `*.user`, `.vs/`, `.idea/`).

**Interfaces:**
- Produces:
  - `public static class App { public static Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct = default); public static string Version { get; } }` — reads the assembly informational version (without the `+<commit>` suffix), so `--version` prints `skylight-sync <version>`, exit 0: the csproj `Version` (`0.1.0`) locally, or the release tag when Task 48's publish workflow passes `-p:Version=`.
  - `public interface IProcessRunner { Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> args, CancellationToken ct = default); }` and `public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);` with `ProcessRunner` using `System.Diagnostics.Process`.
  - Tests: `MacOnlyFactAttribute : FactAttribute` (sets `Skip` when not macOS); `TestHome : IDisposable` (creates a temp dir, sets `SKYLIGHT_SYNC_HOME`, exposes `Dir`); `FakeProcessRunner : IProcessRunner` recording calls and returning scripted results.

- [x] **Step 1: Write the failing test**

```csharp
public class AppTests
{
    [Fact]
    public async Task Version_flag_prints_name_and_version()
    {
        var out_ = new StringWriter(); var err = new StringWriter();
        var code = await App.RunAsync(["--version"], out_, err);
        Assert.Equal(0, code);
        Assert.Equal("skylight-sync 0.1.0", out_.ToString().Trim());
    }
}
```

- [x] **Step 2: `dotnet test` → fails to compile (App missing).**
- [x] **Step 3: Create the solution, props, both projects and `App.cs`** using System.CommandLine with a root command whose `--version` option is handled explicitly so output goes to the supplied `TextWriter`. Add `IProcessRunner`/`ProcessRunner` and the three test-support types.
- [x] **Step 4: `dotnet build -warnaserror && dotnet format --verify-no-changes && dotnet test` → green.**
- [x] **Step 5: Create `.github/workflows/ci.yml`**: on push and pull_request; `ubuntu-latest`; `actions/setup-dotnet@v4` with `dotnet-version: 10.0.x`; run the three commands above.
- [x] **Step 6: Commit** `chore: scaffold .NET solution, CLI entry point and CI`.

---

### Task 2: Paths and configuration

**Files:**
- Create: `AppPaths.cs`, `Config/AppConfig.cs`, `Config/Secrets.cs`, `Config/ConfigLoader.cs`, `tests/.../ConfigLoaderTests.cs`, `AppPathsTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record AppPaths(string ConfigFile, string SecretsFile, string StateDb, string LockFile, string LogFile) { public static AppPaths Resolve(); }`
  - `public enum SourceMode { Album, All }`
  - `public sealed record SourceConfig(SourceMode Mode, string? AlbumName, int LookbackDays, bool IncludeVideos);` plus `LimitsConfig(int MaxItemsPerRun)`, `ImageConfig(int MaxLongEdge, int JpegQuality)`, `EmailConfig(IReadOnlyList<string> To, string From, int MaxAttachments, long MaxTotalBytes)`, `SmtpConfig(string Host, int Port, string Username)`, `AlertsConfig(string Email)`, `ScheduleConfig(int IntervalMinutes)`, and `AppConfig(SourceConfig Source, LimitsConfig Limits, ImageConfig Image, EmailConfig Email, SmtpConfig Smtp, AlertsConfig Alerts, ScheduleConfig Schedule)` — TOML keys exactly as spec §6.8.
  - `public sealed record Secrets(string? AmazonSessionId, string? AmazonUbid, string? AmazonAt, string? SmtpPassword, string? AmazonRefreshToken = null, string? AmazonDeviceSerial = null);` (the two optional members were added by issue #30 for the device login; the cookie members remain the fallback)
  - `public static class ConfigLoader { AppConfig LoadConfig(string path); Secrets LoadSecrets(string path); void WriteSecrets(string path, Secrets s); }` and `public sealed class ConfigException : Exception`.
  - `WriteSecrets` sets mode `0600` via `File.SetUnixFileMode`; `LoadSecrets` throws `ConfigException` mentioning `0600` if group/other bits are set.

- [x] **Step 1: Write failing tests**: `Album_mode_defaults_lookback_to_zero`, `All_mode_defaults_lookback_to_thirty`, `All_mode_rejects_lookback_zero`, `Album_mode_requires_album_name`, `Secrets_file_must_be_0600`, `WriteSecrets_sets_0600`, `Accepts_dash_and_underscore_cookie_keys` (`at-main` / `at_main` → `AmazonAt`), `Paths_honor_env`.
- [x] **Step 2: fail. Step 3: implement with Tomlyn (`TomlSerializer.Deserialize<TomlTable>`; Tomlyn 2.x replaced the old `Toml.ToModel`), mode-dependent default applied only when the key is absent. Step 4: green.**
- [x] **Step 5: Commit** `feat: config and secrets loading with mode-aware defaults`.

---

### Task 3: Models, IPhotoSource and LocalFolderSource

**Files:**
- Create: `Models/*.cs`, `Sources/IPhotoSource.cs`, `Sources/LocalFolderSource.cs`, `tests/.../LocalFolderSourceTests.cs`, `WindowTests.cs`, `tests/.../Fixtures/Images/*`, `scripts/make-fixtures.sh`

**Interfaces:**
- Produces:
  - `public enum ItemKind { Photo, Video }`; `public enum SkipReason { Oversize, VideoDisabled, UnsupportedType, DownloadFailed, ProcessingFailed }`
  - `public sealed record Item(string Id, string Name, ItemKind Kind, DateTimeOffset CapturedAt, long SizeBytes, string? Md5, string Mime);`
  - `public sealed record Window(DateTimeOffset? Since) { public static Window FromLookback(int days, DateTimeOffset now); }` (days 0 → `Since = null`).
  - `public sealed record Batch(string Id, IReadOnlyList<Item> Items, IReadOnlyList<string> Files, long TotalBytes);`
  - `public interface IPhotoSource { Task<IReadOnlyList<Item>> ListCandidatesAsync(Window window, SourceMode mode, string? albumName, CancellationToken ct); Task<string> DownloadAsync(Item item, string destDir, CancellationToken ct); }` — results oldest-first.
  - `public sealed class AuthExpiredException : Exception` (in `Sources`, so Task 9 can catch it before Task 12 exists).
  - `public sealed class LocalFolderSource(string root) : IPhotoSource` — `All` = every image/video under root; `Album` = files under `root/<albumName>`; a leading `~` or `~/` in `root` is expanded to the home folder (issue #55); `CapturedAt` from EXIF `DateTimeOriginal` (built-in `JpegExifReader`; ImageSharp was dropped here because 3.1.x carries published vulnerabilities and 3.2+/4.x need a Six Labors license key, see Task 5) else last-write time; `Md5` of bytes.

- [x] **Step 1: Add fixture images** via `scripts/make-fixtures.sh` (ImageSharp-free: uses `sips` on a Mac to make `tiny.jpg` 64×48, `tiny.png`, `tiny.gif`, and `tiny_rot6.heic` from a JPEG that carries EXIF orientation 6; verify with `sips -g all`). Commit the generated files and a ≤10 KB static `tiny.mp4`.
- [x] **Step 2: Write failing tests**: `FromLookback_zero_is_unbounded`, `All_mode_lists_oldest_first`, `Album_mode_only_subfolder`, `Window_filters_by_captured_at`, `Download_copies_file`.
- [x] **Step 3: fail. Step 4: implement. Step 5: green.**
- [x] **Step 6: Commit** `feat: item model, IPhotoSource and LocalFolderSource`.

---

### Task 4: SQLite state store

**Files:**
- Create: `State/StateStore.cs`, `State/RunRecord.cs`, `tests/.../StateStoreTests.cs`

**Interfaces:**
- Produces `public sealed class StateStore(string dbPath) : IDisposable` with:
  - `bool IsSent(string itemId, string recipient)`; `bool IsMd5Sent(string md5, string recipient)`
  - `void MarkSent(IReadOnlyList<Item> items, string recipient, string batchId, DateTimeOffset sentAt)`
  - `void MarkSkipped(string itemId, SkipReason reason, string detail)`; `bool IsSkipped(string itemId)` (true only for the permanent reasons `Oversize` and `UnsupportedType`; other reasons stay recorded but the item is retried)
  - `long StartRun(SourceMode mode)`; `void FinishRun(long runId, int found, int sent, int skipped, string? error)`
  - `int ConsecutiveFailures()` (trailing finished runs with non-null error; unfinished runs are ignored)
  - `void RecordFailedRun(string error)` (issue #53: a run that failed before it started, finished at once with mode `unknown`; it counts towards `ConsecutiveFailures`)
  - `void SetNeedsLogin(bool flag, DateTimeOffset? at)`; `bool NeedsLogin()`
  - `DateTimeOffset? LastAlertAt(string kind)`; `void RecordAlert(string kind, DateTimeOffset at)`
  - `RunRecord? LastRun()`; `int ResetSent()` (clears sent and skipped items; returns the sent rows removed); `int ResetSkipped()` (issue #47: clears only skipped items; returns the rows removed)
  - `public sealed record RunRecord(long Id, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, SourceMode? Mode, int Found, int Sent, int Skipped, string? Error);` — `Mode` became nullable in issue #53: it is null for a run recorded by `RecordFailedRun`, which never read `config.toml`.
  - Schema created on open; `PRAGMA journal_mode=WAL`; timestamps stored as ISO-8601 UTC text.

- [x] **Step 1: Write failing tests** for each method plus `MarkSent_is_per_recipient` and `ConsecutiveFailures_resets_on_success`.
- [x] **Step 2: fail. Step 3: implement with Microsoft.Data.Sqlite, parameterized SQL. Step 4: green.**
- [x] **Step 5: Commit** `feat: sqlite state store for sent items, runs, auth and alerts`.

---

### Task 5: Image normalization

**Files:**
- Create: `Imaging/IHeicConverter.cs`, `Imaging/SipsHeicConverter.cs`, `Imaging/ImageNormalizer.cs`, `Imaging/OversizeException.cs`, `Imaging/UnsupportedMediaException.cs`, `tests/.../ImageNormalizerTests.cs`, `SipsHeicConverterTests.cs`

**Imaging library:** SkiaSharp 4.154.0 (MIT) plus the `SkiaSharp.NativeAssets.Linux` package so Ubuntu CI has the native library; `sips` is used only for HEIC → JPEG. SixLabors.ImageSharp is deliberately excluded: 3.1.x fails the NuGet vulnerability audit (NU1902/NU1903, fatal under `-warnaserror`), and 3.2+/4.x require a Six Labors license key (their `SixLabors_ValidateLicense` target fails Debug `-warnaserror` and Release builds without one). Do not re-add it.

**Interfaces:**
- Consumes `IProcessRunner`, `Item`, `ImageConfig`.
- Produces:
  - `public interface IHeicConverter { Task<string> ToJpegAsync(string heicPath, string destDir, CancellationToken ct); }`
  - `public sealed class SipsHeicConverter(IProcessRunner runner) : IHeicConverter` — runs `sips -s format jpeg -s formatOptions 100 <in> --out <dest>/<name>.jpg`; non-zero exit → `UnsupportedMediaException`.
  - `public sealed class ImageNormalizer(IHeicConverter heic, ImageConfig cfg, long videoCapBytes = 22_000_000) { Task<string> NormalizeAsync(string src, string destDir, Item item, CancellationToken ct); }`
    - photos: HEIC → via `heic` to JPEG first (macOS `sips`, behind `IHeicConverter`); then decode with SkiaSharp (`SKCodec.Create`, read `codec.EncodedOrigin`, decode to `SKBitmap`), apply that origin to get upright pixels, resize if long edge > `MaxLongEdge` (never upscale), and re-encode with `SKImage.Encode(SKEncodedImageFormat.Jpeg, cfg.JpegQuality)`. Re-encoding drops all EXIF, XMP and GPS, so no explicit stripping step is needed (the tests assert it). Output name `yyyy-MM-dd_HHmmss_<Id[..8]>.jpg` from `item.CapturedAt`; if that name is already taken in `destDir`, a numeric suffix is added before the extension (`-2`, `-3`, …) so no existing file is ever overwritten (applies to GIF and video too).
    - GIF: copy unchanged, same naming, `.gif`. Video: copy if `SizeBytes <= videoCapBytes` else throw `OversizeException`. Other → `UnsupportedMediaException`.

- [x] **Step 1: Write failing tests**: `Heic_rot6_becomes_upright_jpeg_without_exif` (`[MacOnlyFact]`, real `SipsHeicConverter`; assert width/height swapped relative to source and that the output JPEG has no APP1 Exif/XMP segment), `Heic_path_uses_converter` (fake `IHeicConverter` returning a JPEG, runs everywhere), `Png_to_jpeg`, `Large_image_resized_to_max_long_edge` (generate 4000×3000 in-test → 2048), `Small_image_not_upscaled`, `Gif_passthrough`, `Video_over_cap_throws_oversize`, `Output_filename_pattern`, `Sips_converter_invokes_expected_arguments` (FakeProcessRunner).
- [x] **Step 2: fail. Step 3: implement. Step 4: green.**
- [x] **Step 5: Commit** `feat: normalize photos to upright, EXIF-free, resized JPEG`.

---

### Task 6: Email batching

**Files:**
- Create: `Batching/BatchPacker.cs`, `tests/.../BatchPackerTests.cs`

**Interfaces:**
- Produces `public sealed record PackResult(IReadOnlyList<Batch> Batches, IReadOnlyList<(Item Item, SkipReason Reason)> Skipped);` and `public static class BatchPacker { PackResult Pack(IReadOnlyList<(Item Item, string File)> prepared, int maxAttachments, long maxTotalBytes); }`. Input oldest-first; order preserved; a file alone larger than `maxTotalBytes` → `Skipped` with `SkipReason.Oversize`. `Batch.Id` = `Guid.NewGuid().ToString("N")[..12]`.

- [x] **Step 1: Write failing tests**: `Splits_on_attachment_count` (13 items, max 12 → 2), `Splits_on_total_bytes`, `Oversize_single_item_is_skipped_not_blocking`, `Preserves_order`.
- [x] **Step 2–4: fail → implement → green. Step 5: Commit** `feat: pack prepared items into size-bounded email batches`.

---

### Task 7: SMTP mailer

**Files:**
- Create: `Mail/MessageBuilder.cs`, `Mail/IMailer.cs`, `Mail/SmtpMailer.cs`, `Mail/SendFailedException.cs`, `tests/.../TestSupport/SmtpStub.cs`, `MessageBuilderTests.cs`, `SmtpMailerTests.cs`

**Interfaces:**
- Produces:
  - `public static class MessageBuilder { MimeMessage Build(Batch batch, string to, string from, SourceMode mode, string? albumName, DateTimeOffset now); }` — subject `Skylight Photo Sync — {n} photos ({yyyy-MM-dd})`; plain body `Source: all` or `Source: album "{albumName}"`; one attachment per file with MIME type from extension.
  - `public interface IMailer { Task SendAsync(MimeMessage message, CancellationToken ct); }`
  - `public sealed class SmtpMailer(SmtpConfig cfg, string password, bool useStartTls = true) : IMailer` using MailKit `SmtpClient`; any `SmtpCommandException`/`SmtpProtocolException`/`SslHandshakeException`/`AuthenticationException`/socket/IO error → `SendFailedException`.
  - `SmtpStub : IAsyncDisposable` wraps the `SmtpServer` package on `127.0.0.1` with an ephemeral port, no auth, no TLS, exposes `Received: List<MimeMessage>` and `Port`.

- [x] **Step 1: Write failing tests**: `Subject_and_body`, `Attachments_present_with_mime`, `Send_delivers_to_stub`, `Send_failure_throws_SendFailed` (connect to a closed port).
- [x] **Step 2–4: fail → implement → green. Step 5: Commit** `feat: build MIME batches and send over SMTP`.

---

### Task 8: Rate-limited alerts

**Files:**
- Create: `Alerts/INotifier.cs`, `Alerts/OsascriptNotifier.cs`, `Alerts/AlertKind.cs`, `Alerts/AlertTexts.cs`, `Alerts/Alerter.cs`, `tests/.../AlerterTests.cs`

**Interfaces:**
- Consumes `StateStore`, `IMailer`, `IProcessRunner`.
- Produces:
  - `public enum AlertKind { AuthExpired, RepeatedFailure, SmtpDown, SkylightSignIn }` — `SkylightSignIn` added by issue #46 (Skylight refused the sign-in rotation uses).
  - `public interface INotifier { Task NotifyAsync(string title, string body, CancellationToken ct); }`; `OsascriptNotifier(IProcessRunner runner)` runs `osascript -e 'display notification "<body>" with title "<title>"'`, swallows failures.
  - `public static class AlertTexts { public const string AuthExpiredBody = ...; }` — re-login steps (run `skylight-sync login`, where to copy cookies).
  - `public sealed class Alerter(StateStore store, IMailer? mailer, string alertTo, string from, INotifier notifier, Func<DateTimeOffset> now) { Task<bool> AlertAsync(AlertKind kind, string title, string body, CancellationToken ct); }` — returns `false` and does nothing if `store.LastAlertAt(kind.ToString())` is within 24 h; otherwise notifies, emails if `mailer != null && kind != SmtpDown`, records, returns `true`.

- [x] **Step 1: Write failing tests** with a fake `INotifier` and `SmtpStub`: `First_alert_sends_email_and_notification`, `Second_alert_within_24h_is_suppressed`, `Alert_after_24h_sends_again`, `SmtpDown_kind_skips_email`.
- [x] **Step 2–4: fail → implement → green. Step 5: Commit** `feat: rate-limited alerts by email and macOS notification`.

---

### Task 9: Sync pipeline

**Files:**
- Create: `Pipeline/SyncPipeline.cs`, `Pipeline/RunResult.cs`, `Pipeline/LockHeldException.cs`, `tests/.../SyncPipelineTests.cs`

**Interfaces:**
- Consumes Tasks 2–8.
- Produces:
  - `public sealed record RunResult(int Found, int Sent, int Skipped, int Batches, bool DryRun, string? Error, int Recycled = 0, int Pruned = 0, bool PrunePaused = false);` — `Recycled` and `Pruned` came with rotation (issue #43); `PrunePaused` with issue #46: pruning was left out because an earlier Skylight sign-in was refused. All three default, so earlier callers are unaffected.
  - `public sealed class LockHeldException : Exception`
  - `public sealed class SyncPipeline(AppConfig cfg, IPhotoSource source, StateStore store, ImageNormalizer normalizer, IPhotoDelivery delivery, Alerter alerter, Func<DateTimeOffset> now, string lockPath, FrameRotator? rotator = null, SkylightSignInGate? signInGate = null, IRunReporter? reporter = null) { Task<RunResult> RunAsync(bool dryRun, int? limit, CancellationToken ct); }` — `IPhotoDelivery` replaced `IMailer` with task C (#57; final shapes in its As-built block). The optional `rotator` came with rotation (issue #43). The optional `reporter` (issue #34) is `public interface IRunReporter { void Delivered(DeliveryReport delivery); void Skipped(Item item, SkipReason reason, string detail); }` in `Pipeline/IRunReporter.cs` (`Email(EmailReport)` until #57): it hears about each delivery (after the server accepted it, or in a dry run when it would have gone) and each skip, so `run --dry-run` can list them while `RunResult` keeps only the totals. The optional `signInGate` (issue #46) remembers a refused Skylight sign-in: a `SkylightSignInException` from pruning is recorded there, alerted once as `AlertKind.SkylightSignIn` and reported as `Error="skylight_sign_in_failed: …"` (not counted towards `RepeatedFailure`); while the gate is closed, runs send as usual and skip pruning without calling Skylight.
- Behavior, in order: open `lockPath` with `FileShare.None` (held for the run), else throw `LockHeldException`. If `store.NeedsLogin()` → return `RunResult` with `Error="needs_login"` without touching the source. `StartRun`. `Window.FromLookback(cfg.Source.LookbackDays, now())`. `ListCandidatesAsync`; drop items `IsSent` for every recipient, `IsSkipped`, or md5 already sent, then collapse byte-identical candidates within the run to the oldest (null `Md5` never collapses); drop videos when `IncludeVideos` is false (record `VideoDisabled` once per item). Take the first `min(limit ?? MaxItemsPerRun, …)`. For each: `DownloadAsync` → `NormalizeAsync` into a temp dir (deleted after the run); failures recorded as `DownloadFailed` / `ProcessingFailed` (and `Oversize` / `UnsupportedType` from the normalizer) and continue. `BatchPacker.Pack`; record its skipped. For each recipient, for each batch: `MessageBuilder.Build`, `SendAsync` unless `dryRun`, then `MarkSent`. On `AuthExpiredException`: `SetNeedsLogin(true, now())`, `AlertAsync(AuthExpired, …)`, `FinishRun(error:"auth_expired")`, return (already-sent items stay sent). On `SendFailedException`: stop sending, finish with error. After `FinishRun`, if `ConsecutiveFailures() >= 3` → `AlertAsync(RepeatedFailure, …)`.

- [x] **Step 1: Write failing tests** using `LocalFolderSource`, a real `StateStore` on temp, `SmtpStub` + `SmtpMailer`, fake notifier, a fake `IHeicConverter`, and a `FailingSource : IPhotoSource` wrapper that throws `AuthExpiredException` after N downloads: `Sends_new_items_and_marks_sent`, `Second_run_sends_nothing`, `Respects_max_items_per_run_oldest_first`, `Dry_run_sends_nothing_and_marks_nothing`, `Needs_login_short_circuits`, `Auth_expired_midrun_keeps_sent_sets_flag_alerts_once` (RF 4), `Lock_prevents_overlap` (RF 1: hold the lock file in the test, expect `LockHeldException`), `Oversize_item_skipped_and_queue_advances` (RF 2), `Mode_switch_does_not_resend` (RF 5), `Three_failures_trigger_repeated_failure_alert`.
- [x] **Step 2–4: fail → implement → green. Step 5: Commit** `feat: sync pipeline with dedupe, batching, lock and auth-expiry handling`.

---

### Task 10: CLI commands: run, status, test-email, reset, login

**Files:**
- Modify: `App.cs`, `State/StateStore.cs` (adds `int TotalSent()` for `status`); Create: `Commands/RunCommand.cs`, `StatusCommand.cs`, `TestEmailCommand.cs`, `ResetCommand.cs`, `LoginCommand.cs`, `CommandSupport.cs` (secrets-if-present and mailer construction shared by `run` and `test-email`), `Logging.cs`, `tests/.../CommandTests.cs`

**Interfaces:**
- Consumes Tasks 2–9.
- Produces commands on the System.CommandLine root (all invoked through `App.RunAsync`):
  - `run [--dry-run] [--mode album|all] [--lookback-days N] [--limit N] [--source local:PATH]` — CLI flags override config; `--source local:PATH` selects `LocalFolderSource`; without `--source` the default is Amazon (Task 12); until then exit 2 with `Amazon source not yet available`. Exit codes: 0 ok, 1 error, 3 `needs_login`, 4 lock held. When `config.toml` or `secrets.toml` cannot be loaded (issue #53), `run` records `RecordFailedRun("config_error: …")` and, at `ConsecutiveFailures() >= 3`, raises `RepeatedFailure` as a notification only (no config means no mail server); a bad flag (`--mode`, `--lookback-days`) is not recorded.
  - `status` — last run time/result, totals sent, `needs_login` state, next launchd run if installed (Task 11 `LaunchdInstaller.NextRun`; print `not installed` otherwise).
  - `test-email [--size-probe]` — sends one generated 800×600 JPEG to each `email.to`; with `--size-probe` sends 5 emails of ~5/10/15/20/24 MB generated-noise JPEGs with size-tagged subjects and prints `Check which arrived on the frame`. An SMTP rejection of one probe is reported and the series continues (base64 pushes the larger probes past Gmail's 25 MB limit); exit 1 only if no probe was accepted.
  - `reset --yes` — `store.ResetSent()`; refuses without `--yes`. `reset --skipped` (issue #47) — `store.ResetSkipped()`, prints `Cleared N skipped items; …`; needs no `--yes` because nothing is resent, and `--skipped --yes` is still skipped-only.
  - `login` — reads stdin: either a pasted cURL command (parse the `Cookie:` header for `session-id`, `ubid-main|ubid_main`, `at-main|at_main`) or three lines of values; `WriteSecrets`; `SetNeedsLogin(false, null)`; prints `Saved. Run 'skylight-sync run --dry-run' to verify.` (live check added in Task 12).
  - `Logging.Configure(AppPaths paths)`: Serilog to `paths.LogFile` with `fileSizeLimitBytes: 5_000_000, rollOnFileSizeLimit: true, retainedFileCountLimit: 5` plus stderr at Information. The stderr sink is only added when stderr is a terminal: under launchd stderr is already appended to the same log file (Task 11 plist), so both sinks would record every line twice.

- [x] **Step 1: Write failing tests** via `App.RunAsync` with `TestHome`, a config file and stdin redirect: `Run_local_source_dry_run_exit_0`, `Run_exit_3_when_needs_login`, `Reset_requires_yes`, `Login_parses_curl_paste`, `Login_accepts_three_values`, `Status_prints_last_run`, `TestEmail_sends_one_message`.
- [x] **Step 2–4: fail → implement → green. Step 5: Commit** `feat: run, status, test-email, reset and login commands`.

---

### Task 11: launchd install and uninstall

**Files:**
- Create: `Launchd/LaunchdInstaller.cs`, `Commands/InstallLaunchdCommand.cs`, `Commands/UninstallLaunchdCommand.cs`, `tests/.../LaunchdInstallerTests.cs`; Modify: `App.cs`

**Interfaces:**
- Produces `public sealed class LaunchdInstaller(IProcessRunner runner, string plistDir, uint? uid = null)` (the optional `uid` names the `gui/<uid>` domain; it defaults to `getuid()` and tests inject it) with `public const string Label = "com.mattfromrva.skylight-photo-sync"`; `static string RenderPlist(string programPath, int intervalMinutes, string logFile, IReadOnlyDictionary<string,string>? environment = null)` (`ProgramArguments=[program,"run"]`, `StartInterval=intervalMinutes*60`, `RunAtLoad=true`, `StandardOutPath`/`StandardErrorPath`=logFile, optional `EnvironmentVariables`); `static IReadOnlyDictionary<string,string> ForwardedEnvironment(Func<string,string?> getenv)` (currently `DOTNET_ROOT` when set; added 2026-11-10 because launchd agents get a minimal environment and a Mac with two .NET installs needs it); `Task<string> InstallAsync(AppConfig cfg, string programPath, CancellationToken ct, IReadOnlyDictionary<string,string>? environment = null)` (writes plist, `launchctl bootstrap gui/<uid> <plist>`, falling back to `launchctl load`); `Task UninstallAsync(CancellationToken ct)`; `bool IsInstalled()`; `Task<DateTimeOffset?> NextRunAsync(CancellationToken ct)` (best-effort from `launchctl print`, null if unavailable). `programPath` defaults to `Environment.ProcessPath`. Default `plistDir` = `~/Library/LaunchAgents`.
- CLI: `install-launchd`, `uninstall-launchd`.

- [x] **Step 1: Write failing tests** with `FakeProcessRunner` and a temp `plistDir`: `RenderPlist_contains_interval_and_label`, `Install_writes_plist_and_calls_launchctl`, `Uninstall_removes_plist`.
- [x] **Step 2–4: fail → implement → green. Step 5: Commit** `feat: launchd agent install and uninstall`.

---

### Task 12: Amazon Photos source and fixture recorder (needs Matt's live session)

**Files:**
- Create: `Sources/Amazon/AmazonPhotosSource.cs`, `Sources/Amazon/AmazonEndpoints.cs`, `Recording/FixtureRecorder.cs` (namespace `Recording`, not `Fixtures`, which would shadow the tests' `Fixtures` helper), `Commands/RecordFixturesCommand.cs`, `tests/.../AmazonPhotosSourceTests.cs`, `tests/.../Fixtures/Amazon/*.json`; Modify: `Commands/LoginCommand.cs`, `Commands/RunCommand.cs`, `App.cs`

**Interfaces:**
- Produces `public sealed class AmazonPhotosSource(Secrets secrets, HttpMessageHandler? handler = null, string tld = "com", Func<TimeSpan, CancellationToken, Task>? delay = null) : IPhotoSource` plus `Task<(string Name, long Count)> WhoAmIAsync(CancellationToken ct)`.
- Endpoints (reference only; the live-verified shapes are in `docs/research-notes.md`): `GET https://www.amazon.{tld}/drive/v1/account/endpoint` → `metadataUrl`, `contentUrl`; `GET {metadataUrl}/nodes?filters=kind:VISUAL_COLLECTION` (albums); `GET {metadataUrl}/nodes/{albumId}/children?...sort=["contentDate ASC"]`; `GET {metadataUrl}/search?filters=type:(PHOTOS OR VIDEOS) AND contentDate:[... TO ...]&sort=["contentDate ASC"]`; `GET {contentUrl}/nodes/{id}/content`. Pagination via `startToken`. Cookies `session-id`, `ubid-main`, `at-main` (accept `_main` too) via `CookieContainer`. Browser-like `User-Agent`, `x-amzn-sessionid` header.
- Errors: 401/403 → `AuthExpiredException`; 429 → `delay(60 s)` and retry up to 3, then throw; sequential requests with a 0.5 s pause between pages.
- `FixtureRecorder.RecordAsync(AmazonPhotosSource source, string outDir, string albumName, CancellationToken ct, DateTimeOffset? now = null) -> IReadOnlyList<string>` (`now`, default UTC now, fixes the clock for the recent-search window and the `_recordedAt` stamp so tests are date-independent; the CLI leaves it unset): calls account endpoint, album list, every page of the album and of an all-mode search (lookback 7), each trimmed to its first 3 nodes with the original counts under `_trimmed`, downloads the smallest kept photo; writes JSON with ids replaced by `node_0001…`, names/emails replaced, binary replaced by a generated stand-in `content_node_NNNN.jpg`.
- CLI: `record-fixtures`; `login` now calls `WhoAmIAsync` and prints `Amazon Photos: connected as {name}, {count} items` when the root node exposes a name, else `Amazon Photos: connected, {count} items` (the usual case: the real root node has no name and its ownerId is opaque, so it is never printed), or the auth error; `run` default source becomes Amazon.

- [x] **Step 1 (agent): Implement the client and recorder** against the documented endpoint shapes, with unit tests driven by hand-written placeholder fixtures (clearly named `placeholder_*.json`) and a scripted `HttpMessageHandler`: `Album_mode_lists_album_children_oldest_first`, `All_mode_uses_search_with_date_range`, `Http401_throws_AuthExpired`, `Http429_backs_off_and_retries`, `Pagination_follows_startToken`, `Accepts_underscore_cookie_names`.
- [x] **Step 2 (Matt):** `skylight-sync login` → `skylight-sync record-fixtures` → commit the redacted fixtures, replacing the placeholders. (Recorded 2026-11-06; every item page is written, trimmed to three nodes, with the original counts under `_trimmed`.)
- [x] **Step 3 (agent): Fix the client against the real fixtures**; `skylight-sync run --dry-run` on Matt's Mac lists expected photos (2026-11-06: `found 595, sent 3, skipped 24, batches 1 (dry run)` with `--limit 3`; the 24 skips are videos with `include_videos = false`). `skylight-sync run --limit 1` landing one photo on the Calendar waits for the real Skylight and SMTP addresses in `config.toml`.
- [x] **Step 4: Commit** `feat: Amazon Photos source with recorded fixtures`.

---

### Task 13: Setup, cookies and troubleshooting docs

**Files:**
- Modify: `README.md`; Create: `docs/setup.md`, `docs/cookies.md`, `docs/troubleshooting.md`

**Deliverable:** README Quick start matches the real CLI (including `dotnet tool install`, or pack-and-install from a clone with `--add-source`); `docs/setup.md` walks spec §7 end to end including Skylight sender approval and the Plus plan note; `docs/cookies.md` explains copying the three cookies (Safari and Chrome dev tools → Network → any `amazon.com` request → Copy as cURL) and that `skylight-sync login` accepts the paste; a Troubleshooting section covers `needs_login`, 429s, photos not appearing (check approval, check 25 MB), Gmail app passwords. Keep the "Runs on a Mac" callout.

- [x] **Step 1: Write docs. Step 2: Verify every documented command exists via `skylight-sync --help`. Step 3: Commit** `docs: setup, cookies and troubleshooting guides`.


### Issue 30: device login with refresh token replaces pasted cookies (follow-up to Tasks 10, 12, 13)

**Files:**
- Create: `Sources/Amazon/AmazonDeviceAuth.cs`, `Commands/LogoutCommand.cs`, `tests/.../AmazonDeviceAuthTests.cs`, `tests/.../Fixtures/AmazonAuth/placeholder_*.json`, `tests/.../Fixtures/AmazonAuth/exchange_cookies.json` (recorded, Step 7); Modify: `Config/Secrets.cs`, `Config/ConfigLoader.cs`, `Sources/Amazon/AmazonPhotosSource.cs`, `Commands/LoginCommand.cs`, `Commands/StatusCommand.cs`, `Commands/CommandSupport.cs`, `Commands/RunCommand.cs`, `Commands/RecordFixturesCommand.cs`, `Recording/FixtureRecorder.cs`, `Alerts/AlertTexts.cs`, `App.cs`, the docs

**Interfaces:**
- `public sealed class AmazonDeviceAuth(HttpMessageHandler? handler = null, string tld = "com") : IDisposable` with `static Uri BuildSignInUrl(string tld, string codeVerifier, string serial)`, `static string ParseAuthorizationCode(string pastedUrl)`, `static string NewCodeVerifier()`, `static string NewSerial()`, `static string ClientId(string serial)`, `Task<DeviceRegistration> RegisterAsync(string authorizationCode, string codeVerifier, string serial, CancellationToken ct)`, `Task<IReadOnlyList<AmazonCookie>> ExchangeCookiesAsync(string refreshToken, CancellationToken ct)` (401/403 or no cookies → `AuthExpiredException`), `Task<string> RefreshAccessTokenAsync(string refreshToken, CancellationToken ct)`, `Task DeregisterAsync(string accessToken, CancellationToken ct)`; other failures → `DeviceAuthException` naming the status and Amazon's `response.error` code/message, never a token. The storefront is a constructor argument rather than a per-call one because every call needs it.
- `public sealed record AmazonCookie(string Name, string Value, DateTimeOffset? Expires)`; `public sealed record DeviceRegistration(string RefreshToken, string AccessToken, TimeSpan AccessTokenLifetime, IReadOnlyList<AmazonCookie> Cookies, string CustomerName)`.
- `AmazonPhotosSource`: constructor signature unchanged. With `Secrets.AmazonRefreshToken` set it mints cookies through `ExchangeCookiesAsync` before its first request and once more on the first 401/403 of the run (retrying that request once), sends `x-amzn-sessionid` from the minted `session-id`, and loads every minted cookie for `.amazon.{tld}` and the resolved hosts; without it, the three pasted cookies as before.
- Secrets file: `[amazon] refresh_token`, `device_serial` (device login) or `session_id`/`ubid_main`/`at_main` (cookies); `[smtp] password` kept by every writer. Neither set present is an error only when Amazon is needed (`not logged in to Amazon Photos; run 'skylight-sync login' first.`, exit 3 from `run`).
- CLI: `login` (device login: prints the sign-in URL and instructions, reads the pasted `/ap/maplanding` address, registers, proves the login with `WhoAmIAsync`, then writes secrets and clears `needs_login`; prints `Amazon Photos: connected as <name>, N items` and `Device registered as "Skylight Photo Sync"; remove it under Manage Your Content and Devices to revoke.`; any failure after registration deregisters and writes nothing), `login --cookies` (the Task 10/12 paste flow, unchanged), `logout` (deregister, drop the Amazon keys, `needs_login` on), `status` adds `auth: device login | pasted cookies | not logged in`.
- Recording (Step 7): `AmazonDeviceAuth.ResponseObserver : Action<AmazonResponse>?` reports every successful JSON body with a `Kind*` constant (`exchange_cookies`, …), like `AmazonPhotosSource.ResponseObserver`; `FixtureRecorder.RecordExchangeAsync(AmazonDeviceAuth auth, string refreshToken, string outDir, CancellationToken ct)` calls the exchange once and writes `exchange_cookies.json` with every cookie `Value` and every other string replaced by a placeholder of the same shape (`000-0000000-0000001`, `Atza|redacted_0001`, quotes kept); `record-fixtures --auth [--out DIR]` runs it for the saved device login and nothing else, writing to `tests/Skylight.TestSupport/Fixtures/AmazonAuth` by default.

- [x] **Step 1: Write failing tests** with `ScriptedHandler` and `placeholder_*.json` fixtures: `SignInUrl_has_pkce_and_device_client_id`, `ParseAuthorizationCode_extracts_code_and_rejects_missing`, `Register_posts_expected_body_and_parses_tokens`, `Exchange_posts_form_and_loads_cookies`, `Exchange_401_throws_AuthExpired`, `Source_refreshes_cookies_before_first_request`, `Source_retries_once_after_401_then_throws`, `Source_without_refresh_token_uses_cookies_unchanged`, `Login_device_flow_writes_refresh_token_not_password`, `Login_failure_after_register_deregisters_and_writes_nothing`, `Logout_deregisters_and_clears_amazon_keys`, `Secrets_roundtrip_refresh_token`; every command test asserts no fake token reaches output or the log.
- [x] **Step 2–4: fail → implement → green. Step 5: Docs** (`docs/cookies.md` leads with the device login, cookies as the fallback; `docs/setup.md` step 4/5; `docs/troubleshooting.md`; README; `docs/research-notes.md` "Device login (issue #30)").
- [x] **Step 6: Commit** `feat: one-time device login with refresh-token cookie exchange`.
- [x] **Step 7 (Matt): live verification** — done 2026-11-10: `skylight-sync login` (`connected as <name>, 52067 items`, device registered, no consent page), `skylight-sync run --dry-run --limit 3` (`found 595, sent 3, skipped 24, batches 1 (dry run)`), `skylight-sync status` (`auth: device login`). The exchange placeholder was replaced by the redacted recording `tests/.../Fixtures/AmazonAuth/exchange_cookies.json` (`record-fixtures --auth`); the register, token and deregister placeholders stay hand-written because the register step runs once per login with a single-use code. Findings in `docs/research-notes.md`.
---

## Phase 2: Skylight API delivery (decided 2026-11-16)

**Goal:** add photos through Skylight's app API as well as remove them, with email kept as a fallback. Spec §6.11 has the decisions and open questions; `docs/research-notes.md` ("Skylight upload API") has the three candidate upload flows.

**Order:** #57 → #58 and #59 can be built now against a fake `ISkylightClient`. #16 was meant to wait for the live check (#44); it was built first (2026-11-25) against hand-written placeholders and stays unverified until #44, which waits for Matt's Skylight sign-in. #60 comes last. Each task is one issue and one PR, as in v1.

### Task A (#44): live check of sign-in, list, delete and upload (needs Matt)

- [ ] **Step 1 (Matt):** sign in once with the tool, and list the frame's messages (`prune --dry-run`).
- [ ] **Step 2 (Matt):** delete one test photo.
- [ ] **Step 3 (Matt):** upload one test image with each candidate flow until one appears on the frame and in the app, not stuck in "processing". Record which flow, whether the message id comes back, the uploaded photo's `from_email`/`sender_id`, and any size limit or Plus requirement.
- [ ] **Step 4:** save redacted fixtures, labelled as recorded live, and replace the placeholders they stand in for. Never try the password sign-in without Matt (lockout risk).

### Task B (#16): upload in `SkylightClient`

**Interfaces:**
- `ISkylightClient` gains `Task<IReadOnlyList<SkylightUpload>> UploadPhotoAsync(IReadOnlyList<string> frameIds, string path, string mime, CancellationToken ct);` with `public sealed record SkylightUpload(string FrameId, string MessageId);`. It returns only after the bytes are accepted and each frame's message id is known (from the response, or by listing the frame if the proven flow does not return one).

- [x] **Step 1: Write failing tests** with `ScriptedHandler`: the happy path, a refused upload (`SkylightApiException`), a 401 mid-upload refreshing the token once. Built before task A, so every Skylight response in them is a HAND-WRITTEN PLACEHOLDER shaped after jakewilkins/skylight-frame, not a recording; task A step 4 replaces them.
- [x] **Step 2–4: fail → implement → green.**
- [ ] **Step 5 (Matt, part of #44):** `skylight-sync test-upload` against the real account; confirm the image shows on each frame and in the app, not stuck in "processing", and that the printed frames got ids recorded.

**As built (#16), unverified live until #44:**
- Interface unchanged: `UploadPhotoAsync(IReadOnlyList<string> frameIds, string path, string mime, CancellationToken ct)` returning `SkylightUpload(FrameId, MessageId)`.
- Flow (jakewilkins/skylight-frame, research notes "Skylight upload API"): list each target frame and note its message ids; `POST /api/message_upload_urls` with `{frame_ids, messages: [{ext, caption: "", local_file_id: <sha256 hex>}]}` (one message, every target frame); `PUT` the bytes to `data.upload_urls[0].url` as `application/octet-stream`, without the Skylight token; then list each frame up to `SkylightClient.UploadListAttempts` (10) times, `UploadListInterval` (3 s) apart. A frame's id is returned only when exactly one new, not-destroyed photo appears there. No new photo in time, or more than one, leaves that frame out of the result, so `SkylightApiDelivery` reports it unconfirmed and marks nothing sent there.
- `POST /api/messages/uploads` is not called. Its only documented body (skylight-mcp) is the S3 `bucket`/`key`/`etag` of the separate STS-credentials multipart flow. If the live check finds single-PUT photos stuck in "processing", switch to that flow.
- `ext` comes from the MIME type (`image/jpeg` → `jpg`, png, heic, gif, webp, mp4, mov), else the file extension (`jpeg` → `jpg`).
- Errors: an HTTP error from `message_upload_urls` is `Skylight answered HTTP N when trying to start a photo upload.`; an `error` in the answer is `Skylight refused the photo upload: …`; no https `url` is `…without an upload URL; the unofficial API may have changed.`; a refused PUT is `Skylight's photo storage answered HTTP N when trying to upload the photo.` (the signed URL is never in a message). A 401/403 from Skylight renews the token once and resends the request, as for list and delete; network errors stay `HttpRequestException`, which `SkylightApiDelivery` turns into `Could not reach Skylight: …`.
- `SkylightClient` gained an optional constructor parameter `Func<TimeSpan, CancellationToken, Task>? delay` (tests), and `CommandSupport.UploadDelay` is the test hook for commands. The stub and its "not built yet (issue #16)" message are gone.

### Task C (#57): delivery seam and `[delivery]` config

**Interfaces:**
- `public interface IPhotoDelivery { Task<DeliveryResult> DeliverAsync(IReadOnlyList<(Item Item, string File)> prepared, bool dryRun, CancellationToken ct); }` in `Delivery/` (`prepared` is what `BatchPacker.Pack` takes today; `DeliveryResult` lists each delivered item with its destination and message id, and the skipped ones; record the final shape here), with `EmailDelivery` (today's `BatchPacker` + `MessageBuilder` + `IMailer`, behaviour unchanged) and `SkylightApiDelivery` (one `UploadPhotoAsync` per photo, oldest first). `SyncPipeline` takes an `IPhotoDelivery` instead of building emails itself; `IRunReporter` reports deliveries as it reports emails today.
- Config: `public sealed record DeliveryConfig(DeliveryMethod Method, IReadOnlyList<string> Frames);`, `enum DeliveryMethod { Email, Api }`; TOML `[delivery] method = "email" | "api"` (default `"email"`), `frames = []` (blank = every frame). `[email]` and `[smtp]` are required only for `"email"`.
- State: `sent_items` gains a nullable `message_id`; API sends use recipient `skylight:frame:<id>`. `MarkSent` takes the message id when there is one.
- Under `"api"` a refused Skylight sign-in closes the `SkylightSignInGate` and pauses delivery (not only pruning), with the existing single `SkylightSignIn` alert.
- **As built (#57), final shapes and what changed from the lines above:**
  - `IPhotoDelivery` also has `Task<IReadOnlyList<DeliveryDestination>> DestinationsAsync(CancellationToken ct);` with `record DeliveryDestination(string Key, string Name)` (`Key` is the `sent_items.recipient` value: the address, or `skylight:frame:<id>`; `Name` is what reports show: the address, or the frame's name). Added because the pipeline decides which items are new per destination before it downloads anything, and because under `"api"` this call is the Skylight sign-in, which must be refused before a run downloads photos it cannot send.
  - `record DeliveryResult(IReadOnlyList<DeliveredBatch> Batches, IReadOnlyList<DeliverySkip> Skipped, Exception? Failure = null)`; `record DeliveredBatch(DeliveryDestination Destination, IReadOnlyList<DeliveredItem> Items, long TotalBytes)` (one email, or one photo on one frame); `record DeliveredItem(Item Item, long Bytes, string? MessageId)`; `record DeliverySkip(Item Item, SkipReason Reason, string Detail)`. A delivery marks its own items sent and returns a failure in `Failure` instead of throwing, so what was delivered before the failure is still counted; the pipeline rethrows it.
  - `EmailDelivery(EmailConfig email, SourceConfig source, IMailer mailer, StateStore store, Func<DateTimeOffset> now)`; `SkylightApiDelivery(DeliveryConfig cfg, ISkylightClient client, StateStore store, Func<DateTimeOffset> now)`. One `UploadPhotoAsync` call per photo carries every target frame.
  - `ISkylightClient.UploadPhotoAsync` and `SkylightUpload` exist as task B specifies them, but the real `SkylightClient` implementation is a stub that fails with "not built yet (issue #16)" until the upload task lands. `[delivery] method = "api"` therefore cannot send anything yet: a real run fails with `upload_failed: …` and marks nothing sent. (Superseded by #16: the upload is built, unverified live until #44.)
  - `IRunReporter.Email(EmailReport)` became `Delivered(DeliveryReport)`: `record DeliveryReport(int Number, string Destination, IReadOnlyList<DeliveryItemReport> Items, long TotalBytes)`, `record DeliveryItemReport(Item Item, long Bytes, bool Recycled)`.
  - `AppConfig.Email` and `AppConfig.Smtp` are nullable (null only under `"api"` when the section is absent), `AlertsConfig.Email` is nullable, and `AppConfig.Delivery` is an init property defaulting to email. `test-email` refuses to run without both sections.
  - `StateStore.MarkSent(items, recipient, batchId, sentAt, string? messageId = null)`, plus `SentMessageId(itemId, recipient)` and `WasSentTo(item, recipient)`. Existing databases get the `message_id` column on open.
  - New `RunResult.Error` values: `upload_failed: …` and `skylight_sign_in_needed` (a paused `"api"` run; like `needs_login` it records no run). Under `"api"` `skylight_sign_in_failed: …` means nothing was sent.
  - `SkylightApiDelivery` reports a network failure or an HTTP timeout from Skylight as a `SkylightApiException`, so the run ends with `upload_failed: Could not reach Skylight: …` like any other refused upload.
  - As #57 shipped, a run under `"api"` with `[rotation] enabled = true` did not top up with recycled items and no rotator was built under `"api"`: without pruning, every resend would have added a second copy to the frame. Task D (#58) built the pruning and turned both on; see its As-built block.
  - Left for later tasks: status wording and `test-upload` (#59). Until then a `prune` that signs in is what lifts a paused `"api"` delivery. (Done in #59: see Task E's as-built note.)

- [x] **Step 1: Write failing tests** against a fake `ISkylightClient`: API delivery marks each photo sent with its message id; nothing is marked sent when an upload fails; the email path is unchanged (existing tests stay green); a refused sign-in pauses delivery and alerts once; `"api"` without `[smtp]` loads and alerts notification-only.
- [x] **Step 2–4: fail → implement → green.** Update spec §6.8 config and this plan's Interfaces if names change.

### Task D (#58): rotation by recorded message id

- **As built (PR for #58):**
  - `state.db` gains `uploaded_messages (recipient, message_id, item_id, uploaded_at, PRIMARY KEY (recipient, message_id))`: one row per photo this tool uploaded to a frame and has not deleted since. `sent_items.message_id` alone is not enough, because it is overwritten when an item is sent again and removed by `reset`, and either would leave a photo on the frame that nothing could delete. `StateStore.MarkSent(…, messageId)` writes the row in the same transaction; a database from #57 gets its `sent_items.message_id` values copied over once, when the table is created. `ResetSent` leaves the table alone.
  - `StateStore.RecordedUploads(string recipient)` returns `IReadOnlyList<RecordedUpload>`, oldest upload first; `record RecordedUpload(string MessageId, string ItemId, DateTimeOffset UploadedAt)` in `State/RecordedUpload.cs`. `StateStore.ForgetUpload(string recipient, string messageId)` drops a row after the photo was deleted.
  - `FrameRotator(RotationConfig cfg, string? senderEmail, ISkylightClient client, StateStore store, Func<DateTimeOffset> now, Func<TimeSpan, CancellationToken, Task>? delay = null)`: the sender is nullable (API delivery without `[email]`), and then no photo is matched by `from_email`. `PruneAsync(bool dryRun, int expectedNew, DateTimeOffset sentSince, CancellationToken ct)` is unchanged; `expectedNew` counts emailed photos only (the pipeline passes 0 under `"api"`), and uploads recorded at `sentSince` or later are waited for by id.
  - `record FramePruneResult(string FrameId, string FrameName, PruneGroup Emailed, PruneGroup Uploaded, IReadOnlyDictionary<string, int> OtherSenders)` with computed `Ours`, `Deleted`, `WouldDelete`; `record PruneGroup(int OnFrame, int Deleted, int WouldDelete)`.
  - Which photos are this tool's: a listed, not-destroyed photo whose id is recorded for that frame is an upload of ours; otherwise one whose `from_email` is `[email] from` is an emailed one of ours; everything else is left alone. A recorded id that the frame no longer lists (deleted by hand) is never sent a delete and never counted.
  - **`keep` covers both groups together**: the newest `keep` of this tool's photos on the frame stay, whichever way they arrived. An uploaded photo's age is the time its upload was recorded (Skylight's `created_at` for uploads is unverified until the live check, #44), an emailed photo's is Skylight's `created_at`.
  - A recycled item is uploaded again as a new photo with a new id. The earlier copy is not deleted at upload; it stays in `uploaded_messages` and, being older than everything kept, is pruned in the same run. So the frame never holds more of this tool's photos than `keep` plus what one run sent, and nothing is orphaned.
  - `SkylightApiDelivery` uploads an item every frame already has (a recycled one) only to the configured frames rotation prunes: every frame, or the one `[rotation] frame_name` names. A `[delivery] frames` frame rotation does not prune still gets new photos but never a recycled re-upload, since nothing would delete the copies; before, it had no frame to send it to. For this the constructor became `SkylightApiDelivery(DeliveryConfig cfg, RotationConfig rotation, ISkylightClient client, StateStore store, Func<DateTimeOffset> now)` and `DeliveryDestination` gained `bool TakesRecycled = true` (false for such a frame; email recipients keep the default).
  - `SyncPipeline` recycles under `"api"` only when it was given a rotator and at least one destination `TakesRecycled`, so a `frame_name` outside `[delivery] frames` turns recycling off; `RunCommand` builds one whenever `[rotation] enabled = true`, with or without `[email]`. `prune` always builds one and prints, per frame, a total line, `uploaded through the API: …`, `emailed from <address>: …` (or `emailed: not counted (config.toml has no [email] from)`), then the `left alone` lines.
  - Not built: a brake on recycling while pruning keeps failing. As under email, a run whose prune fails has still sent its photos; three failed runs raise the "Sync failing" alert.

- [x] **Step 1: Write failing tests:** API-delivered photos are pruned by their stored message ids, oldest send first, keeping the newest `keep`; a photo with no recorded id is never deleted; email-delivered photos still match on `from_email`; `prune --dry-run` lists both groups.
- [x] **Step 2–4: fail → implement → green.**

### Task E (#59): CLI and docs for API delivery

- [x] `skylight-sync test-upload` uploads one generated 800×600 JPEG to each configured frame and prints the frame names.
- [x] `status` prints `delivery: api (Kitchen, Hallway)` or `delivery: email`.
- [x] `docs/setup.md` gains the API path (Skylight sign-in, `[delivery]`, SMTP optional) with email as the alternative; README and `docs/troubleshooting.md` updated.

**As built (#59):**

- **Still not usable for real:** `SkylightClient.UploadPhotoAsync` is the #57 stub until #16 (blocked on the live check, #44). Against the real client `test-upload` signs in, lists the frames, then exits 1 with the single line `test-upload failed: Uploading photos through the Skylight API is not built yet (issue #16). …`. The working path is tested with `FakeSkylightClient` only; nothing was checked against live Skylight. The docs say so (setup step 14 is titled "Not usable yet"). (Superseded by #16: the real upload is built, so `test-upload` now uploads; still unverified live until #44, and step 14 is now titled "Unverified".)
- **`skylight-sync test-upload`** (no options; `Commands/TestUploadCommand.cs`). Needs only `[skylight]` email and password; works under either `[delivery] method`. Order: open the log, load config and secrets, take the run lock, sign in and list every frame (`SkylightApiDelivery.SignInAsync`), then choose the frames (`SkylightApiDelivery.DestinationsAsync`, so `[delivery] frames` selects them and blank means every frame), then one upload of `skylight-sync-test.jpg` (the `test-email` image) to all of them. Output, stdout:
  - `Skylight sign-in works again; scheduled runs will send photos from now on.` (`…will prune from now on.` under email), only when this sign-in lifted a pause;
  - `Uploaded test image to frame "<name>"`, one line per frame;
  - `Rotation removes the test image from "<name>", … before any real photo; you can also delete it in the Skylight app.` for the frames rotation prunes (`DeliveryDestination.TakesRecycled`), and `Rotation does not prune "<name>", …, so the test image stays there until you delete it in the Skylight app.` for the others (every frame when rotation is off).
- **Exit codes and errors** (stderr, one `test-upload failed: <message>` line, no stack trace): 0 on success; 1 for a config problem, missing `[skylight]` sign-in (`secrets.toml has no [skylight] email and password; test-upload needs both.`), an unknown `[delivery] frames` name, no frames, an unreachable Skylight, or a frame Skylight returned no photo id for (`Skylight returned no photo id for the test image on "<name>". …`; the other frames are still printed and recorded); 4 with `Another sync run holds the lock file …` when a run is going (same as `prune`). Unlike `test-email` it takes the lock, because it signs in and writes state.db.
- **Sign-in pause.** A refused sign-in prints `test-upload failed: <Skylight's reason>` and then the paused hint, and records the failure in `SkylightSignInGate` like a scheduled run would, so later runs do not retry that password. A sign-in that works (the frames are listed) calls `RecordSuccess()` before the frames are chosen and before the upload, so a wrong `[delivery] frames` name does not keep the pause, and the pause lifts even if the upload then fails. The api hint and the api alert body (`AlertTexts.SkylightSignInDeliveryBody`) now name `skylight-sync test-upload` first and `skylight-sync prune --dry-run` as the way to sign in without adding a photo; the pruning-only texts still name `prune --dry-run`.
- **Ledger.** New `StateStore.RecordUpload(string recipient, string messageId, string itemId, DateTimeOffset uploadedAt)` writes a row to `uploaded_messages` only. `SkylightApiDelivery.UploadTestPhotoAsync(string file, CancellationToken ct)` returns `(IReadOnlyList<DeliveryDestination> Uploaded, IReadOnlyList<string> Unconfirmed)` and records each returned id under the item id `skylight-sync:test-upload:<guid>` (`RecordedUpload.TestItemPrefix`; `RecordedUpload.IsTest`). No `sent_items` row is written, so the test image is in no "already sent" lookup, not in `total sent`, and not among the items recycling picks from. `FrameRotator` treats a test upload as older than every other photo of the tool's: it is deleted first once a frame is over `keep` and never displaces a real photo, but it is not deleted while the frame is at or under `keep`, and never when rotation is off or does not prune that frame.
- **`status`** gained a `delivery:` line after `total sent:`: `delivery: email`, `delivery: api (Kitchen, Hallway)` (the names as written in `[delivery] frames`), `delivery: api (every frame)` when the list is empty, or `delivery: unknown (<config error>)`. It reads config.toml only: no sign-in, no network, names not checked against the account. `skylight_needs_login:` now reads `yes, delivery paused since …` under `"api"`, `yes, delivery and pruning paused since …` under `"api"` with rotation on, and `yes, pruning paused since …` otherwise.
- Test hook: `CommandSupport.SkylightClientFactory` (`Func<ISkylightClient>?`) replaces the client `test-upload` builds; `run` and `prune` are unchanged and still take `SkylightHandlerFactory`.

### Task F (#60): API delivery becomes the default

- [ ] Settle spec §6.11's open questions with Matt.
- [ ] Default `[delivery] method` to `"api"`; decide the video cap left open in #34 from the upload limit task A found.

## Post-v1 follow-ups (filed as issues, not in the v1 milestone)

- Family Vault / multi-account reading.
- ~~Store secrets in macOS Keychain instead of a 0600 file~~: done in #15, see "Keychain secrets (#15)" below.
- ~~Optional `SkylightApiSender`~~: now Phase 2 above (#16, #57).
- Publish the global tool to NuGet (and/or a Homebrew tap).
- Rotation (PR #42, #43): keep the frame at the newest N photos by deleting the tool's older ones through Skylight's app API. Built; its live check is #44.

### Keychain secrets (#15)

- [x] `login` writes to the Keychain; `logout` removes the Amazon items; `run` and every command that reads secrets read the Keychain first; the 0600 `secrets.toml` stays as the fallback and is all the tests use.
- **As built:** `Config/IKeychain.cs` (`Task<string?> FindAsync(string service, CancellationToken ct)`, `Task SetAsync(string service, string value, CancellationToken ct)`, `Task DeleteAsync(string service, CancellationToken ct)`, plus `KeychainException`); `Config/SecurityCliKeychain.cs` runs `/usr/bin/security` (each call bounded at 30 s, then a `KeychainException`; `find-generic-password -a skylight-photo-sync -s <service> -g`, parsing the plain or `0x` hex `password:` line; `add-generic-password -U` sent to `security -i` on stdin and read back to confirm, since `-i` exits 0 on failure; `delete-generic-password`, exit 44 = not found); `Config/SecretStore.cs` (`SecretStore(string secretsFile, IKeychain? keychain)` with `LoadAsync`, `LoadForUpdateAsync` (fails when the Keychain could not be read; `login`, `logout` and `import-secrets` use it before any Amazon call or write), `SaveAsync` (also refuses after such a fallback), `ImportFileAsync`, `UsesKeychain`, `KeychainProblem`, `HasWritten`, `static string ServiceFor(SecretKey key)`). `ConfigLoader.LoadSecrets`/`WriteSecrets` are unchanged and are the file half.
- `CommandSupport.LoadSecretsIfPresent(AppPaths)` became `Task<Secrets> LoadSecretsAsync(AppPaths, CancellationToken)` (the Keychain is I/O); `CreateSecretStore(AppPaths)` and `CreateKeychain()` are new; test hook `CommandSupport.KeychainFactory` (`Func<IKeychain?>?`). `CreateKeychain()` returns null off macOS and whenever `SKYLIGHT_SYNC_HOME` is set.
- Precedence: Keychain wins per key. Migration: `login`/`logout` save everything to the Keychain and delete `secrets.toml`; new command `import-secrets` moves the file in with its values winning. `status` gains `secrets: macOS Keychain | secrets.toml | secrets.toml (Keychain unavailable: …)`.
- Tests: `SecretStoreTests`, `KeychainCommandTests` (both with `FakeKeychain`), `SecurityCliKeychainTests` (parsing on every OS; one `[MacOnlyFact]` round trip against a throwaway keychain file, never the login keychain).

## Self-review

- Spec coverage: §6.1 → T1, T11; §6.2 → T2, T3, T9; §6.3 → T4, T9, T10 (`reset`); §6.4 → T5; §6.5 → T6, T7; §6.6 → T3, T12; §6.7 → T8, T9, T10; §6.8 → T2; §6.9 → T10, T11, T12; §6.10 → T1; §7 → T13; §8 → task order (T12 last).
- Types consistent: `Item`, `Window`, `Batch`, `SkipReason`, `SourceMode`, `IPhotoSource`, `AuthExpiredException`, `StateStore`, `ImageNormalizer`, `IHeicConverter`, `IMailer`, `Alerter`, `AlertKind`, `RunResult`, `IProcessRunner` used with the same names throughout.
- Review Focus items each pinned to T9 / T6 / T5 / T9 / T2+T9.
- Mac-only seams: `IProcessRunner` (T1) feeds `SipsHeicConverter` (T5), `OsascriptNotifier` (T8), `LaunchdInstaller` (T11); `IHeicConverter` (T5) lets T9 run on Linux.
