using CoreIns.SharedKernel;

namespace CoreIns.Modules.Rating.Persistence;

/// <summary>
/// <c>rat.rate_batch</c> (BO-RAT-01): one rating batch of a legal entity. Status is QUEUED, RUNNING, COMPLETED, COMPLETED_WITH_ERRORS or CANCELLED;
/// a worker owns a RUNNING batch through <see cref="LeaseUntil"/>, renewed after every chunk.
/// </summary>
internal sealed class RateBatchRow
{
    public Guid BatchId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string Status { get; set; } = string.Empty;

    /// <summary>HIGH, NORMAL or LOW; the worker takes the highest priority first, then the oldest.</summary>
    public string PriorityClass { get; set; } = string.Empty;

    /// <summary>LIVE or MIGRATION: the origin the events of the rated items carry.</summary>
    public string Origin { get; set; } = string.Empty;

    public int ItemCount { get; set; }

    public Instant? LeaseUntil { get; set; }

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant UpdatedAt { get; set; }

    public Instant? FinishedAt { get; set; }
}

/// <summary>
/// <c>rat.rate_batch_item</c>: one item of a batch, in submission order (<see cref="Seq"/>). Outcome is PENDING, RATED, FAILED or CANCELLED;
/// a rated item keeps the worksheet id and the totals of its single rating, a failed one the error code and message.
/// </summary>
internal sealed class RateBatchItemRow
{
    public Guid BatchId { get; set; }

    public int Seq { get; set; }

    public string ItemKey { get; set; } = string.Empty;

    /// <summary>The rating request as submitted (the same JSON <c>rat.Rate.rate</c> takes).</summary>
    public string Request { get; set; } = "{}";

    public string Outcome { get; set; } = string.Empty;

    public string? WorksheetId { get; set; }

    public decimal? CoveragePremiumTotal { get; set; }

    public decimal? TaxTotal { get; set; }

    public decimal? GrossTotal { get; set; }

    public string? Currency { get; set; }

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    public Instant? RatedAt { get; set; }
}
