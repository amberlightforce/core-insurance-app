using CoreIns.SharedKernel;

namespace CoreIns.Modules.Rating.Persistence;

/// <summary>
/// <c>rat.legacy_rating</c> (BO-RAT-13): the rating of a migrated policy as the legacy system produced it (premium, per-coverage split, factors),
/// kept read-only (origin MIGRATION, never updated) so a renewal can be compared with it. Unique per legal entity and legacy policy number;
/// <see cref="PolicyId"/> links the migrated POL policy when it is known (no cross-schema foreign key).
/// </summary>
internal sealed class LegacyRatingRow
{
    public Guid LegacyRatingId { get; set; }

    public Guid LegalEntityId { get; set; }

    /// <summary>The legacy policy number (the migration source key).</summary>
    public string SourceKey { get; set; } = string.Empty;

    public Guid? PolicyId { get; set; }

    public string ProductCode { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public DateOnly? RatedOn { get; set; }

    public decimal LegacyPremium { get; set; }

    public decimal? LegacyTaxTotal { get; set; }

    /// <summary>Per-coverage legacy premium: a JSON array of <c>{coverageCode, amount}</c>.</summary>
    public string Coverages { get; set; } = "[]";

    /// <summary>The legacy factors: a JSON array of <c>{code, value, label}</c>.</summary>
    public string Factors { get; set; } = "[]";

    public Guid BatchId { get; set; }

    /// <summary>Always MIGRATION.</summary>
    public string Origin { get; set; } = "MIGRATION";

    public Instant ImportedAt { get; set; }

    public string ImportedBy { get; set; } = string.Empty;
}
