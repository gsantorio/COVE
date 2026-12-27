namespace Cove.Connectors.Relay;

/// <summary>Codes this adapter returns in addition to the shared <c>ErrorCodes</c>.</summary>
public static class RelayErrorCodes
{
    /// <summary>The account may not SELECT a required object or column.</summary>
    public const string PermissionDenied = "permission_denied";
    public const string LoginFailed = "login_failed";
    /// <summary>The server cannot be reached, timed out or failed. The same checkpoint can be retried.</summary>
    public const string SourceUnavailable = "source_unavailable";
    public const string CredentialUnavailable = "credential_unavailable";
    public const string InvalidConfiguration = "invalid_configuration";
    public const string InvalidCheckpoint = "invalid_checkpoint";
}
