# Restructure into a Skylight extension app

Date: 2026-11-30. Status: built in this change.

## Why

The repo began as one tool with one job: send Amazon Photos to the Skylight frame. Matt wants to
extend the Skylight Calendar in other ways it does not support itself. The first new idea is a daily
text or Telegram message listing the day's Skylight to-dos. Everything lived in one project, so the
parts any add-on needs (the Skylight sign-in and API client, secrets, mail, alerts, scheduling) were
mixed in with the parts only photo sync needs (Amazon, imaging, batching, rotation).

## Goals

- A place for each add-on ("extension") that is separate from the shared code and from the others.
- Shared code that an extension can use without pulling in photo sync.
- No change in behaviour for the installed tool.

## Non-goals

- Building the to-do digest. This change only makes room for it.
- Renaming anything outside the code: the repo, the `skylight-sync` command, the `SkylightPhotoSync`
  NuGet package id, `~/.config/skylight-photo-sync`, the Keychain item names and the launchd label
  all stay. Matt's hourly job keeps running untouched. A rename can be its own change later.

## Approaches considered

1. **Split into projects, keep the outside names (chosen).** The compiler enforces the boundaries,
   and nothing a user has installed changes.
2. **Split and rename everything now.** Needs migration of config, state, Keychain items and the
   launchd job on a live Mac, which no test or pipeline here can check. Too risky to bundle.
3. **Regroup folders inside the one project.** Cheapest, but nothing stops extensions from reaching
   into each other.

## Layout

```
Skylight.sln
src/
  Skylight.Core/                    shared by every extension; knows nothing about photos
    AppPaths.cs  Logging.cs
    Api/                            ISkylightClient, SkylightClient, SkylightSignInGate, ISkylightSignInLog
    Config/                         Secrets, SecretStore(s), SecretsToml, Keychain, TomlReader, ConfigException, SmtpConfig
    Mail/                           IMailer, SmtpMailer
    Alerts/                         Alerter, AlertKind, INotifier, OsascriptNotifier, IAlertLog
    Infrastructure/                 IProcessRunner, ProcessRunner
    Extensions/ISkylightExtension.cs
  Skylight.Scheduling/              launchd (LaunchdInstaller)
  Skylight.Extensions.PhotoSync/    Amazon source, imaging, batching, delivery, rotation, state, its commands
  Skylight.Cli/                     the host: Program, App, import-secrets; packed as the skylight-sync tool
tests/
  Skylight.TestSupport/             fakes, TestHome, SmtpStub, Fixtures/ (copied next to every test assembly)
  Skylight.Core.Tests/  Skylight.Scheduling.Tests/  Skylight.Extensions.PhotoSync.Tests/  Skylight.Cli.Tests/
  Directory.Build.props             the xUnit setup shared by the test projects
```

References point one way: `Cli` → extensions → `Scheduling` → `Core`. An extension never references
another extension.

## How an extension plugs in

`ISkylightExtension` (in Core) has a `Name` and `CreateCommands()`. `App.Extensions` in the host
lists the extensions the tool ships; the host adds each one's commands to the root command.
Adding an extension is: a new `src/Skylight.Extensions.<Name>` project, a class implementing the
interface, one entry in `App.Extensions`, and a matching test project.

## Seams added to make the split possible

- `Alerter` takes `IAlertLog` and `SkylightSignInGate` takes `ISkylightSignInLog` instead of the
  photo sync `StateStore`, which now implements both. A new extension implements them on its own
  store (or reuses a shared one later).
- `ConfigLoader` was split. `TomlReader` (TOML helpers with user-facing errors) and `SecretsToml`
  (`Load`, `Write`; was `ConfigLoader.LoadSecrets`/`WriteSecrets`) are in Core. `ConfigLoader.LoadConfig`
  stays with photo sync and reads only its tables.
- `LaunchdInstaller.InstallAsync` takes the interval in minutes instead of the whole `AppConfig`.
- `SecretStores.Create`/`CreateKeychain` (Core) replace the same two methods on photo sync's
  `CommandSupport`, so the host's `import-secrets` does not depend on an extension.

## Known leftovers (deliberate; fix when the second extension needs them)

- `Secrets` and `SecretKey` in Core still carry the Amazon fields. A second extension's secret (a
  Telegram bot token, say) would be added there until secrets are made per-extension.
- `AlertKind.AuthExpired` (Amazon) is in Core's enum, and `Alerter.SubjectPrefix` still says
  "Skylight Photo Sync".
- `LaunchdInstaller` has one fixed label and always runs `skylight-sync run` on an interval. A daily
  digest needs a second job: its own label, arguments and a calendar time. `install-launchd`,
  `uninstall-launchd` and `status` therefore live in the photo sync extension for now.
- `state.db` and its `StateStore` belong to photo sync. A second extension needs its own state.
- `SkylightClient` only knows frames and photos. To-do lists need new calls on it.

## Behaviour changes

None intended. Two visible differences: `--help` lists `import-secrets` last (host commands follow
extension commands), and the assembly is `Skylight.Cli.dll` instead of `SkylightPhotoSync.dll`
(the installed command is still `skylight-sync`).

## Verification

`dotnet build -warnaserror`, `dotnet format --verify-no-changes`, `dotnet test`: the same 540 tests
as before, now across four test projects. `dotnet pack src/Skylight.Cli` still produces
`SkylightPhotoSync.<version>.nupkg` containing all four assemblies.
