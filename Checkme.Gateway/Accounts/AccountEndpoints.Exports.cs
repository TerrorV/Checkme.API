using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Checkme.Accounts;
using Checkme.Gateway.Accounts.Exports;

namespace Checkme.Gateway.Accounts;

/// <summary>Taking one's data away (accounts-v1.md, "Your data").</summary>
internal static partial class AccountEndpoints
{
    /// <summary>To be read by people: indented, and Cyrillic as it is.</summary>
    private static readonly JsonSerializerOptions RecordJson =
        new(JsonSerializerOptions.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static async Task<IResult> GetMyRecord(
        HttpContext context, RecordStore records, TimeProvider clock, CancellationToken cancellationToken) =>
        await records.ReadAsync(Caller(context), cancellationToken) is { } record
            ? Results.File(JsonSerializer.SerializeToUtf8Bytes(record, RecordJson), "application/json", FileName("my-account", clock.GetUtcNow(), "json"))
            : AccountProblems.SignedOut();

    private static async Task<IResult> GetExportSize(
        Guid partyId, HttpContext context, ExportStore exports, PartyExporter exporter, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var access = await exports.CheckAsync(Caller(context), partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return Refused(access);
        }

        try
        {
            return await exporter.MeasureAsync(partyId, context.Connection.RemoteIpAddress, cancellationToken) is { } size
                ? Results.Ok(size)
                : AccountProblems.NotFound();
        }
        catch (ServiceUnavailableException exception)
        {
            LogNotMeasured(Logger(loggers), partyId, exception);
            AccountProblems.SetRetryAfter(context, exception.RetryAfter ?? TimeSpan.FromSeconds(5));
            return AccountProblems.ExportUnavailable();
        }
    }

    private static async Task<IResult> StartExport(
        Guid partyId, HttpContext context, ExportStore exports, PartyExporter exporter, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var (access, export) = await exports.StartAsync(Caller(context), partyId, cancellationToken);
        if (export is null)
        {
            return Refused(access);
        }

        exporter.Begin();
        LogExportStarted(Logger(loggers), Caller(context), partyId);
        return Results.Accepted($"/accounts/v1/parties/{partyId}/export", export);
    }

    private static async Task<IResult> GetExport(
        Guid partyId, HttpContext context, ExportStore exports, CancellationToken cancellationToken)
    {
        var (access, export) = await exports.FindAsync(Caller(context), partyId, cancellationToken);
        return access != PartyAccess.Allowed ? Refused(access)
            : export is null ? AccountProblems.NotFound()
            : Results.Ok(export);
    }

    private static async Task<IResult> DownloadExport(
        Guid partyId, HttpContext context, ExportStore exports, ExportFiles files, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var (access, export) = await exports.FindAsync(Caller(context), partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return Refused(access);
        }

        if (export is not { Status: ExportStatus.Ready } || files.OpenFinished(export.Id) is not { } file)
        {
            return AccountProblems.NotFound();
        }

        LogExportTaken(Logger(loggers), Caller(context), partyId);
        return Results.File(file, "application/zip", FileName("export", export.StartedAt, "zip"), export.FinishedAt, enableRangeProcessing: true);
    }

    private static async Task<IResult> DeleteExport(
        Guid partyId, HttpContext context, ExportStore exports, PartyExporter exporter, CancellationToken cancellationToken)
    {
        var access = await exports.DeleteAsync(Caller(context), partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return Refused(access);
        }

        exporter.Stop(partyId);
        return Results.NoContent();
    }

    private static string FileName(string what, DateTimeOffset day, string extension) =>
        string.Create(CultureInfo.InvariantCulture, $"{what}-{day.UtcDateTime:yyyy-MM-dd}.{extension}");

    [LoggerMessage(EventId = 23, Level = LogLevel.Information, Message = "Account {AccountId} asked for the export of party {PartyId}")]
    private static partial void LogExportStarted(ILogger logger, Guid accountId, Guid partyId);

    [LoggerMessage(EventId = 24, Level = LogLevel.Information, Message = "Account {AccountId} takes the export of party {PartyId}")]
    private static partial void LogExportTaken(ILogger logger, Guid accountId, Guid partyId);

    [LoggerMessage(EventId = 25, Level = LogLevel.Warning, Message = "The size of an export of party {PartyId} cannot be told now")]
    private static partial void LogNotMeasured(ILogger logger, Guid partyId, Exception exception);
}
