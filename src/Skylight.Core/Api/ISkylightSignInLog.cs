using Skylight.Core.Alerts;

namespace Skylight.Core.Api;

/// <summary>
/// Where a refused Skylight sign-in is remembered, so <see cref="SkylightSignInGate"/> can pause
/// later attempts. It also clears the sign-in alert, hence <see cref="IAlertLog"/>.
/// </summary>
public interface ISkylightSignInLog : IAlertLog
{
    /// <summary>The recorded refusal, or null when there is none.</summary>
    SkylightSignInFailure? SkylightSignInFailure();

    void SetSkylightSignInFailure(string reason, string fingerprint, DateTimeOffset at);

    void ClearSkylightSignInFailure();
}
