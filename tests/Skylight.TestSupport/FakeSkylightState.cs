using Skylight.Core.Api;

namespace Skylight.TestSupport;

/// <summary>An in-memory alert log and Skylight sign-in log, standing in for an extension's state store.</summary>
public sealed class FakeSkylightState : ISkylightSignInLog
{
    private readonly Dictionary<string, DateTimeOffset> _alerts = new(StringComparer.Ordinal);
    private SkylightSignInFailure? _failure;

    public DateTimeOffset? LastAlertAt(string kind) => _alerts.TryGetValue(kind, out var at) ? at : null;

    public void RecordAlert(string kind, DateTimeOffset at) => _alerts[kind] = at;

    public void ClearAlert(string kind) => _alerts.Remove(kind);

    public SkylightSignInFailure? SkylightSignInFailure() => _failure;

    public void SetSkylightSignInFailure(string reason, string fingerprint, DateTimeOffset at) =>
        _failure = new SkylightSignInFailure(at, reason, fingerprint);

    public void ClearSkylightSignInFailure() => _failure = null;
}
