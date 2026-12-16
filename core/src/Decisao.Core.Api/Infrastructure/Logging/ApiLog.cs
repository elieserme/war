namespace Decisao.Core.Api.Infrastructure.Logging;

/// <summary>
/// Source-generated zero-allocation structured logging methods.
/// </summary>
public static partial class ApiLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "Decisao Core AOT API starting on port {Port}")]
    public static partial void ApiStarting(ILogger logger, int port);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "Applied database migration {MigrationName}")]
    public static partial void MigrationApplied(ILogger logger, string migrationName);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Synchronized {PermissionCount} permissions to catalog")]
    public static partial void PermissionsSynced(ILogger logger, int permissionCount);

    [LoggerMessage(EventId = 1010, Level = LogLevel.Debug, Message = "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs}ms (requestId={RequestId})")]
    public static partial void RequestCompleted(ILogger logger, string method, string path, int statusCode, long elapsedMs, string requestId);

    [LoggerMessage(EventId = 1020, Level = LogLevel.Warning, Message = "Problem {StatusCode} {Code} on {Method} {Path} (requestId={RequestId}): {Detail}")]
    public static partial void ServerProblem(ILogger logger, int statusCode, string code, string method, string path, string requestId, string detail);

    [LoggerMessage(EventId = 1021, Level = LogLevel.Error, Message = "Unhandled exception on {Method} {Path} (requestId={RequestId})")]
    public static partial void UnhandledException(ILogger logger, Exception exception, string method, string path, string requestId);

    [LoggerMessage(EventId = 1030, Level = LogLevel.Warning, Message = "Fiscal worker call failed for operation {Operation}")]
    public static partial void FiscalWorkerFailed(ILogger logger, Exception exception, string operation);

    [LoggerMessage(EventId = 1031, Level = LogLevel.Information, Message = "Local NFS-e engine initialized (provider={Provider}, environment={Environment})")]
    public static partial void LocalNfseInitialized(ILogger logger, string provider, string environment);

    [LoggerMessage(EventId = 1040, Level = LogLevel.Information, Message = "Background job {JobName} completed (affected={AffectedCount})")]
    public static partial void BackgroundJobCompleted(ILogger logger, string jobName, int affectedCount);

    [LoggerMessage(EventId = 1041, Level = LogLevel.Warning, Message = "Background job {JobName} failed")]
    public static partial void BackgroundJobFailed(ILogger logger, Exception exception, string jobName);

    [LoggerMessage(EventId = 1042, Level = LogLevel.Warning, Message = "Digital certificate for tenant {TenantId} expires in {DaysRemaining} days")]
    public static partial void CertificateExpiringSoon(ILogger logger, string tenantId, int daysRemaining);
}
