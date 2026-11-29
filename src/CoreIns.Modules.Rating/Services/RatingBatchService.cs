using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Paging;
using Dapper;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Rating.Services;

/// <summary>
/// Batch rating, the caller's side (BO-RAT-01, REQ-RAT-002, -054..056): <c>rat.Rate.rateBatch</c> stores the batch and its items and returns at once,
/// <c>getBatch</c> and <c>getBatchResults</c> read progress and per-item outcomes, <c>cancelBatch</c> stops the items nobody rated yet.
/// The items are rated later by <see cref="RatingBatchProcessor"/> through the same <c>rat.Rate.rate</c> core, so each item's worksheet is the one a single rating gives.
/// Everything is scoped to the caller's legal entity; another entity's batch is "not found".
/// </summary>
internal sealed class RatingBatchService(
    DbSession session, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IOptions<RatingOptions> options)
{
    private const int MaxItemKeyLength = 100;

    public async Task<RateRateBatchResponse> CreateAsync(RateRateBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var legalEntity = LegalEntity();
        var items = request.Items ?? [];
        var max = Math.Max(1, options.Value.MaxBatchItems);
        if (items.Count is 0 || items.Count > max)
        {
            throw Error("BATCH-LIMIT", $"Send 1 to {max} items.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ItemKey) || item.ItemKey.Length > MaxItemKeyLength || item.Request is null)
            {
                throw Error("ENVELOPE", $"Every item needs an itemKey of 1 to {MaxItemKeyLength} characters and a request.");
            }

            if (!keys.Add(item.ItemKey))
            {
                throw Error("ENVELOPE", $"The item key {item.ItemKey} is used twice.");
            }
        }

        var priority = (request.PriorityClass ?? RateRateBatchRequest.PriorityClassValue.Normal) switch
        {
            RateRateBatchRequest.PriorityClassValue.High => "HIGH",
            RateRateBatchRequest.PriorityClassValue.Low => "LOW",
            _ => "NORMAL",
        };
        var origin = request.Origin == RateRateBatchRequest.OriginValue.Migration ? "MIGRATION" : "LIVE";
        var batchId = Guid.CreateVersion7();
        var now = clock.Now.ToUtcDateTime();

        await using var transaction = await session.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO rat.rate_batch (batch_id, legal_entity_id, status, priority_class, origin, item_count, lease_until, created_at, created_by, updated_at, finished_at)
            VALUES (@batchId, @legalEntity, 'QUEUED', @priority, @origin, @count, NULL, @now, @actor, @now, NULL)
            """,
            new { batchId, legalEntity = legalEntity.Value, priority, origin, count = items.Count, now, actor = context.Actor.ToString() },
            session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        // TODO(hardening): one INSERT per item; use COPY or multi-row inserts when batches reach the tens of thousands.
        var seq = 0;
        foreach (var item in items)
        {
            seq++;
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO rat.rate_batch_item (batch_id, seq, item_key, request, outcome)
                VALUES (@batchId, @seq, @itemKey, @request::jsonb, 'PENDING')
                """,
                new { batchId, seq, itemKey = item.ItemKey, request = JsonSerializer.Serialize(item.Request, SharedKernelJson.Options) },
                session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RateRateBatchResponse { BatchId = batchId, Status = RateBatchStatus.Queued, ItemCount = items.Count };
    }

    public async Task<RateGetBatchResponse> GetAsync(Guid batchId, CancellationToken cancellationToken)
    {
        var legalEntity = LegalEntity();
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QueryFirstOrDefaultAsync<BatchSummary>(new CommandDefinition(
            """
            SELECT b.status AS Status, b.priority_class AS PriorityClass, b.origin AS Origin, b.item_count AS ItemCount, b.created_at AS CreatedAt, b.finished_at AS FinishedAt,
                   (count(*) FILTER (WHERE i.outcome = 'RATED'))::int AS Rated, (count(*) FILTER (WHERE i.outcome = 'FAILED'))::int AS Failed,
                   (count(*) FILTER (WHERE i.outcome = 'CANCELLED'))::int AS Cancelled, (count(*) FILTER (WHERE i.outcome = 'PENDING'))::int AS Pending
              FROM rat.rate_batch b LEFT JOIN rat.rate_batch_item i ON i.batch_id = b.batch_id
             WHERE b.batch_id = @batchId AND b.legal_entity_id = @legalEntity
             GROUP BY b.batch_id
            """,
            new { batchId, legalEntity = legalEntity.Value }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)
            ?? throw NotFound();
        return new RateGetBatchResponse
        {
            BatchId = batchId,
            Status = ParseStatus(row.Status),
            PriorityClass = row.PriorityClass switch
            {
                "HIGH" => RateGetBatchResponse.PriorityClassValue.High,
                "LOW" => RateGetBatchResponse.PriorityClassValue.Low,
                _ => RateGetBatchResponse.PriorityClassValue.Normal,
            },
            Origin = row.Origin == "MIGRATION" ? RateGetBatchResponse.OriginValue.Migration : RateGetBatchResponse.OriginValue.Live,
            ItemCount = row.ItemCount,
            RatedCount = row.Rated,
            FailedCount = row.Failed,
            CancelledCount = row.Cancelled,
            PendingCount = row.Pending,
            CreatedAt = Iso(row.CreatedAt),
            FinishedAt = row.FinishedAt is { } finished ? Iso(finished) : null,
        };
    }

    public async Task<RateGetBatchResultsPage> ResultsAsync(Guid batchId, string? outcome, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var legalEntity = LegalEntity();
        if (!KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take))
        {
            throw Error("ENVELOPE", "limit must be between 1 and " + KeysetPaging.MaxPageSize + ".");
        }

        outcome = outcome?.Trim().ToUpperInvariant();
        if (outcome is not null and not ("PENDING" or "RATED" or "FAILED" or "CANCELLED"))
        {
            throw Error("ENVELOPE", "outcome must be PENDING, RATED, FAILED or CANCELLED.");
        }

        long afterSeq = 0;
        if (!KeysetPaging.TryDecode(cursor, 1, out var parts) || (parts is not null && !KeysetPaging.TryLong(parts[0], out afterSeq)))
        {
            throw Error("ENVELOPE", "The cursor is malformed.");
        }

        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM rat.rate_batch WHERE batch_id = @batchId AND legal_entity_id = @legalEntity)",
            new { batchId, legalEntity = legalEntity.Value }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (!exists)
        {
            throw NotFound();
        }

        var rows = (await connection.QueryAsync<ItemSummary>(new CommandDefinition(
            """
            SELECT seq AS Seq, item_key AS ItemKey, outcome AS Outcome, worksheet_id AS WorksheetId, coverage_premium_total AS CoveragePremiumTotal,
                   tax_total AS TaxTotal, gross_total AS GrossTotal, currency AS Currency, error_code AS ErrorCode, error_message AS ErrorMessage, rated_at AS RatedAt
              FROM rat.rate_batch_item
             WHERE batch_id = @batchId AND seq > @afterSeq AND (@outcome::text IS NULL OR outcome = @outcome)
             ORDER BY seq LIMIT @take
            """,
            new { batchId, afterSeq = (int)afterSeq, outcome, take = take + 1 }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        var (page, next) = KeysetPaging.Slice(rows, take, r => KeysetPaging.Encode(KeysetPaging.Part(r.Seq)));
        return new RateGetBatchResultsPage
        {
            Items = [.. page.Select(ToItem)],
            NextCursor = next,
            Limit = take,
        };
    }

    /// <summary>
    /// Stops the batch: every item nobody rated yet becomes CANCELLED and the batch CANCELLED; rated and failed items stay as they are. A worker that is
    /// rating an item right now finishes that one (it is recorded only while the item is still pending). A finished batch is returned unchanged.
    /// </summary>
    public async Task<RateCancelBatchResponse> CancelAsync(Guid batchId, CancellationToken cancellationToken)
    {
        var legalEntity = LegalEntity();
        var now = clock.Now.ToUtcDateTime();
        await using var transaction = await session.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var status = await connection.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
            "SELECT status FROM rat.rate_batch WHERE batch_id = @batchId AND legal_entity_id = @legalEntity FOR UPDATE",
            new { batchId, legalEntity = legalEntity.Value }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)
            ?? throw NotFound();
        var cancelled = 0;
        if (status is "QUEUED" or "RUNNING")
        {
            cancelled = await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE rat.rate_batch_item SET outcome = 'CANCELLED' WHERE batch_id = @batchId AND outcome = 'PENDING'",
                new { batchId }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE rat.rate_batch SET status = 'CANCELLED', lease_until = NULL, updated_at = @now, finished_at = @now WHERE batch_id = @batchId",
                new { batchId, now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            status = "CANCELLED";
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RateCancelBatchResponse { BatchId = batchId, Status = ParseStatus(status), CancelledCount = cancelled };
    }

    internal static RateBatchStatus ParseStatus(string status) => status switch
    {
        "QUEUED" => RateBatchStatus.Queued,
        "RUNNING" => RateBatchStatus.Running,
        "COMPLETED" => RateBatchStatus.Completed,
        "COMPLETED_WITH_ERRORS" => RateBatchStatus.CompletedWithErrors,
        "CANCELLED" => RateBatchStatus.Cancelled,
        _ => throw new InvalidOperationException($"Unknown batch status {status}."),
    };

    private static RateGetBatchResultsItem ToItem(ItemSummary r)
    {
        Money? ToMoney(decimal? amount) => amount is { } a && r.Currency is { } c ? new Money(a, Currency.FromCode(c.Trim())) : null;
        return new RateGetBatchResultsItem
        {
            ItemKey = r.ItemKey,
            Seq = r.Seq,
            Outcome = r.Outcome switch
            {
                "RATED" => RateGetBatchResultsItem.OutcomeValue.Rated,
                "FAILED" => RateGetBatchResultsItem.OutcomeValue.Failed,
                "CANCELLED" => RateGetBatchResultsItem.OutcomeValue.Cancelled,
                _ => RateGetBatchResultsItem.OutcomeValue.Pending,
            },
            WorksheetId = r.WorksheetId?.Trim(),
            CoveragePremiumTotal = ToMoney(r.CoveragePremiumTotal),
            TaxTotal = ToMoney(r.TaxTotal),
            GrossTotal = ToMoney(r.GrossTotal),
            ErrorCode = r.ErrorCode,
            ErrorMessage = r.ErrorMessage,
            RatedAt = r.RatedAt is { } at ? Iso(at) : null,
        };
    }

    private static string Iso(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private LegalEntityId LegalEntity() =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static DomainException NotFound() => Error("BATCH-NOT-FOUND", "The batch does not exist.");

    private static DomainException Error(string code, string detail) => new(DomainError.Of(ModuleCode.RAT, code, detail));

    private sealed class BatchSummary
    {
        public string Status { get; set; } = string.Empty;

        public string PriorityClass { get; set; } = string.Empty;

        public string Origin { get; set; } = string.Empty;

        public int ItemCount { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        public int Rated { get; set; }

        public int Failed { get; set; }

        public int Cancelled { get; set; }

        public int Pending { get; set; }
    }

    private sealed class ItemSummary
    {
        public int Seq { get; set; }

        public string ItemKey { get; set; } = string.Empty;

        public string Outcome { get; set; } = string.Empty;

        public string? WorksheetId { get; set; }

        public decimal? CoveragePremiumTotal { get; set; }

        public decimal? TaxTotal { get; set; }

        public decimal? GrossTotal { get; set; }

        public string? Currency { get; set; }

        public string? ErrorCode { get; set; }

        public string? ErrorMessage { get; set; }

        public DateTime? RatedAt { get; set; }
    }
}
