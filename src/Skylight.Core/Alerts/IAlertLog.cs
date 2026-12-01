namespace Skylight.Core.Alerts;

/// <summary>
/// Where the last alert time per kind is remembered, so <see cref="Alerter"/> can rate-limit. Each
/// extension's state store implements it.
/// </summary>
public interface IAlertLog
{
    /// <summary>When an alert of this kind last went out, or null when none has.</summary>
    DateTimeOffset? LastAlertAt(string kind);

    void RecordAlert(string kind, DateTimeOffset at);

    /// <summary>Forgets the last alert of this kind, so the next one is sent straight away.</summary>
    void ClearAlert(string kind);
}
