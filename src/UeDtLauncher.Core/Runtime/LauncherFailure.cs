using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
namespace UeDtLauncher;

public sealed class AgentOperationException(string code,string correlationId,string message, int? retryAfterSeconds = null) : InvalidOperationException(message)
{
    public string ErrorCode { get; } = code;
    public string CorrelationId { get; } = correlationId;
    public int? RetryAfterSeconds { get; } = retryAfterSeconds;
    public DeviceAuthenticationIdentity? AuthenticationIdentity { get; init; }
}
public sealed class AgentConnectionException(Exception inner) : IOException("Update service connection unavailable.",inner);
internal sealed class ConfigurationAccessException() : IOException("The current account cannot read the launcher configuration.");
public static class LauncherFailure
{
    public static string Code(Exception error)
    {
        for(Exception? ex=error;ex is not null;ex=ex.InnerException)
        {
            if(ex is AgentOperationException agent) return agent.ErrorCode;
            if(ex is DeviceAuthenticationException authentication) return authentication.Code;
            if(ex is CredentialPathAdvice pathAdvice) return pathAdvice.Code;
            if(ex is PackageInputException) return PackageInputException.Code;
            if(ex is SigningKeyMismatchException) return "signing-key-mismatch";
            if(ex is ConfigurationAccessException) return "configuration-access-denied";
            if(ex is PortableConfigurationReadTimeoutException) return "configuration-lock-timeout";
            if(ex is PortableAdoptionJournalAccessException) return "adoption-journal-access-denied";
            if(ex is HttpStatusFailureException status) return status.Code;
            if(ex is NoPromotedReleaseException) return "no-promoted-release";
            if(ex is RuntimeDataException) return "runtime-data-unavailable";
            if(ex is RuntimeBlockedException) return "runtime-blocked";
            if(ex is RuntimeLaunchFailedException) return "runtime-launch-failed";
            if(ex is RollbackPreviewChangedException) return "backup-preview-changed";
            if(ex is AgentConnectionException) return "service-unavailable";
            if(ex is HttpRequestException http) return http.StatusCode switch
            { HttpStatusCode.TooManyRequests=>"rate-limited",HttpStatusCode.Unauthorized=>"authentication-failed",HttpStatusCode.Forbidden=>"access-denied",_=>http.InnerException is AuthenticationException?"integrity-failed":"server-unavailable" };
            if(ex is AuthenticationException or CryptographicException or InvalidDataException)return "integrity-failed";
            if(ex is UnauthorizedAccessException)return "file-access-denied";
            if(ex is OperationCanceledException or TimeoutException)return "timeout";
            if(ex is InstallPathLengthException)return "install-path-too-long";
            if(ex is InstallPathConflictException)return "install-path-conflict";
            if(ex is LauncherSlotWriteException)return "launcher-slot-write";
            if(ex is IOException)return "storage-failed";
            if(ex is ArgumentException)return "configuration-invalid";
        }
        return "unknown";
    }
}
