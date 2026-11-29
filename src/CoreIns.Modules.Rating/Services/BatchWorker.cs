using System.Text.Json;
using CoreIns.Modules.Rating.Contracts;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Platform.Configuration;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Telemetry;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Rating.Services;

/// <summary>
/// Rates the items of one batch in chunks (BO-RAT-01). Only PENDING items are taken, in submission order, so a resumed run (after a crash, a lease
/// expiry or a stop) continues where it stopped and an item is never rated twice (a worksheet is content-addressed, so a chunk lost to a crash
/// re-rates to the same worksheet). Each item goes through <see cref="IRatingRateService.RateAsync"/>, the same core a single rating uses, in its
/// own transaction; a failing item is recorded FAILED with its RAT-ERR code and does not stop the batch. A worker owns the batch through a lease
/// renewed per chunk; a cancel is seen between chunks, and an item cancelled while it was being rated is not overwritten.
/// </summary>
internal sealed partial class RatingBatchProcessor(
    DbSession session, IRatingRateService rating, RequestContext context, IClock clock, IOptions<RatingOptions> options, ILogger<RatingBatchProcessor> logger)
{
    private sealed class PendingItem
    {
        public int Seq { get; set; }

        public string Request { get; set; } = "{}";
    }

    /// <summary>Processes the batch until it is finished, cancelled, or <paramref name="maxChunks"/> chunks are done; true when finished.</summary>
    public async Task<bool> ProcessAsync(Guid batchId, int? maxChunks, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var origin = await ClaimAsync(connection, batchId, cancellationToken).ConfigureAwait(false);
        if (origin is null)
        {
            return false;
        }

        context.Origin = origin == "MIGRATION" ? EventOrigin.Migration : EventOrigin.Live;
        var chunks = 0;
        while (true)
        {
            var status = await connection.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
                "SELECT status FROM rat.rate_batch WHERE batch_id = @batchId", new { batchId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (status != "RUNNING")
            {
                return false; // cancelled while we worked
            }

            if (maxChunks is { } max && chunks >= max)
            {
                await ReleaseAsync(connection, batchId, cancellationToken).ConfigureAwait(false);
                return false;
            }

            var chunk = (await connection.QueryAsync<PendingItem>(new CommandDefinition(
                "SELECT seq AS Seq, request::text AS Request FROM rat.rate_batch_item WHERE batch_id = @batchId AND outcome = 'PENDING' ORDER BY seq LIMIT @take",
                new { batchId, take = Math.Max(1, settings.BatchChunkSize) }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            if (chunk.Count == 0)
            {
                await FinishAsync(connection, batchId, cancellationToken).ConfigureAwait(false);
                return true;
            }

            foreach (var item in chunk)
            {
                await RateItemAsync(connection, batchId, item, cancellationToken).ConfigureAwait(false);
            }

            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE rat.rate_batch SET lease_until = @lease, updated_at = @now WHERE batch_id = @batchId AND status = 'RUNNING'",
                new { batchId, lease = clock.Now.Plus(TimeSpan.FromSeconds(settings.BatchLeaseSeconds)).ToUtcDateTime(), now = clock.Now.ToUtcDateTime() },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
            chunks++;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Rating batch {BatchId} item {Seq} failed unexpectedly.")]
    private static partial void LogItemFailed(ILogger logger, Guid batchId, int seq, Exception exception);

    private async Task RateItemAsync(System.Data.Common.DbConnection connection, Guid batchId, PendingItem item, CancellationToken cancellationToken)
    {
        string? errorCode = null;
        string? errorMessage = null;
        RateRateResponse? response = null;
        try
        {
            var request = JsonSerializer.Deserialize<RateRateRequest>(item.Request, SharedKernelJson.Options)
                ?? throw new JsonException("The stored request is empty.");
            response = await rating.RateAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            errorCode = ex.Error.Code.Value;
            errorMessage = ex.Error.Detail;
        }
        catch (JsonException ex)
        {
            errorCode = "RAT-ERR-ENVELOPE";
            errorMessage = "The stored request cannot be read: " + ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // TODO(hardening): tell a transient failure (database blip, MKT timeout) from a permanent one; today an unexpected exception fails the item so a poison item cannot loop forever.
            LogItemFailed(logger, batchId, item.Seq, ex);
            errorCode = "RAT-ERR-INTERNAL";
            errorMessage = "The item could not be rated: " + ex.GetType().Name;
        }

        var now = clock.Now.ToUtcDateTime();
        // Recorded only while the item is still pending: a cancel that landed meanwhile wins.
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE rat.rate_batch_item
               SET outcome = @outcome, worksheet_id = @worksheetId, coverage_premium_total = @premium, tax_total = @tax, gross_total = @gross,
                   currency = @currency, error_code = @errorCode, error_message = @errorMessage, rated_at = @now
             WHERE batch_id = @batchId AND seq = @seq AND outcome = 'PENDING'
            """,
            new
            {
                batchId,
                item.Seq,
                outcome = response is null ? "FAILED" : "RATED",
                worksheetId = response?.WorksheetId.Value,
                premium = response?.CoveragePremiumTotal?.Amount,
                tax = response?.TaxTotal?.Amount,
                gross = response?.GrossTotal?.Amount,
                currency = response?.CoveragePremiumTotal?.Currency.Code,
                errorCode,
                errorMessage = errorMessage is { Length: > 1000 } ? errorMessage[..1000] : errorMessage,
                now,
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Takes the lease of a QUEUED or RUNNING batch whose lease is free or expired; returns its origin, or null when somebody else owns it or it is finished.</summary>
    private async Task<string?> ClaimAsync(System.Data.Common.DbConnection connection, Guid batchId, CancellationToken cancellationToken)
    {
        var now = clock.Now;
        return await connection.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
            """
            UPDATE rat.rate_batch SET status = 'RUNNING', lease_until = @lease, updated_at = @now
             WHERE batch_id = @batchId AND status IN ('QUEUED', 'RUNNING') AND (lease_until IS NULL OR lease_until < @now)
            RETURNING origin
            """,
            new { batchId, now = now.ToUtcDateTime(), lease = now.Plus(TimeSpan.FromSeconds(options.Value.BatchLeaseSeconds)).ToUtcDateTime() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private async Task ReleaseAsync(System.Data.Common.DbConnection connection, Guid batchId, CancellationToken cancellationToken) =>
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE rat.rate_batch SET lease_until = NULL, updated_at = @now WHERE batch_id = @batchId AND status = 'RUNNING'",
            new { batchId, now = clock.Now.ToUtcDateTime() }, cancellationToken: cancellationToken)).ConfigureAwait(false);

    private async Task FinishAsync(System.Data.Common.DbConnection connection, Guid batchId, CancellationToken cancellationToken)
    {
        var now = clock.Now.ToUtcDateTime();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE rat.rate_batch b
               SET status = CASE WHEN EXISTS (SELECT 1 FROM rat.rate_batch_item i WHERE i.batch_id = b.batch_id AND i.outcome = 'FAILED')
                                 THEN 'COMPLETED_WITH_ERRORS' ELSE 'COMPLETED' END,
                   lease_until = NULL, updated_at = @now, finished_at = @now
             WHERE b.batch_id = @batchId AND b.status = 'RUNNING'
            """,
            new { batchId, now }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}

/// <summary>
/// One worker pass (BO-RAT-01): finds the queued or running batches of the stamp's legal entity (highest priority, then oldest) and runs each in its
/// own scope as the service actor <c>rat-batch-worker</c>. Used by <see cref="RatingBatchWorker"/> and directly by tests.
/// </summary>
internal sealed partial class RatingBatchWorkerRunner(IServiceScopeFactory scopes, IClock clock, IOptions<StampOptions> stamp, ILogger<RatingBatchWorkerRunner> logger)
{
    public const string ActorId = "rat-batch-worker";

    /// <summary>Runs one pass; returns how many batches finished.</summary>
    public async Task<int> RunAsync(int? maxChunks, CancellationToken cancellationToken)
    {
        var legalEntity = stamp.Value.LegalEntity is { Length: > 0 } code
            ? LegalEntityCode.Parse(code)
            : throw new InvalidOperationException("Stamp:LegalEntity is not configured.");
        var jurisdiction = Jurisdiction.Parse(stamp.Value.Country ?? throw new InvalidOperationException("Stamp:Country is not configured."));
        var now = clock.Now.ToUtcDateTime();

        IReadOnlyList<Guid> due;
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            await PrepareAsync(scope.ServiceProvider, legalEntity, jurisdiction, cancellationToken).ConfigureAwait(false);
            var legalEntityId = scope.ServiceProvider.GetRequiredService<ILegalEntityDirectory>().Resolve(legalEntity);
            var connection = await scope.ServiceProvider.GetRequiredService<DbSession>().OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            due = (await connection.QueryAsync<Guid>(new CommandDefinition(
                """
                SELECT batch_id FROM rat.rate_batch
                 WHERE legal_entity_id = @legalEntityId AND status IN ('QUEUED', 'RUNNING') AND (lease_until IS NULL OR lease_until < @now)
                 ORDER BY CASE priority_class WHEN 'HIGH' THEN 0 WHEN 'NORMAL' THEN 1 ELSE 2 END, created_at
                """,
                new { legalEntityId = legalEntityId.Value, now }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        }

        var finished = 0;
        foreach (var id in due)
        {
            try
            {
                var inner = scopes.CreateAsyncScope();
                await using (inner.ConfigureAwait(false))
                {
                    await PrepareAsync(inner.ServiceProvider, legalEntity, jurisdiction, cancellationToken).ConfigureAwait(false);
                    var processor = inner.ServiceProvider.GetRequiredService<RatingBatchProcessor>();
                    if (await processor.ProcessAsync(id, maxChunks, cancellationToken).ConfigureAwait(false))
                    {
                        finished++;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // TODO(hardening): a batch that fails every pass (infrastructure error) is retried at every lease expiry; add a poison limit.
                LogFailed(logger, id, ex);
            }
        }

        return finished;
    }

    private static async Task PrepareAsync(IServiceProvider services, LegalEntityCode legalEntity, Jurisdiction jurisdiction, CancellationToken cancellationToken)
    {
        var context = services.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service(ActorId);
        context.LegalEntity = legalEntity;
        context.Jurisdiction = jurisdiction;
        context.Origin = EventOrigin.Live;
        context.ConfigurationHash = await services.GetRequiredService<IConfigurationResolver>().CurrentHashAsync(null, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Rating batch {BatchId} failed in the worker; it is picked up again when its lease expires.")]
    private static partial void LogFailed(ILogger logger, Guid batchId, Exception exception);
}

/// <summary>The hosted job (worker role only): runs <see cref="RatingBatchWorkerRunner"/> every <see cref="RatingOptions.BatchPollSeconds"/> seconds.</summary>
internal sealed partial class RatingBatchWorker(RatingBatchWorkerRunner runner, IOptions<RatingOptions> options, ILogger<RatingBatchWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.BatchPollSeconds)));
        do
        {
            try
            {
                await runner.RunAsync(null, stoppingToken).ConfigureAwait(false);
                CoreInsMetrics.SweeperSucceeded("rating-batch");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRunFailed(logger, ex);
                CoreInsMetrics.SweeperFailed("rating-batch");
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The rating batch worker pass failed; it runs again at the next tick.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
