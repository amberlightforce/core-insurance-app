using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Product.Persistence;

/// <summary><c>pfc.pog</c>: the product-governance (POG) record of a product (REQ-PFC-007): target markets, strategy, review cadence and status.</summary>
internal sealed class PogRow
{
    public Guid PogId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Jurisdiction { get; set; } = string.Empty;

    public ProductId ProductId { get; set; }

    /// <summary>DRAFT, ACTIVE or RETIRED.</summary>
    public string Status { get; set; } = string.Empty;

    public string TargetMarketJson { get; set; } = "{}";

    public string NegativeTargetMarketJson { get; set; } = "{}";

    public string DistributionStrategy { get; set; } = string.Empty;

    public int ReviewCadenceMonths { get; set; }

    public BusinessDate? LastReviewedOn { get; set; }

    public BusinessDate NextReviewDue { get; set; }

    /// <summary>The due date an overdue alert was already raised for (alerts are raised once per due date).</summary>
    public BusinessDate? AlertRaisedFor { get; set; }

    public int RecordVersion { get; set; }

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary><c>pfc.pog_review</c>: one periodic review of a POG (append-only).</summary>
internal sealed class PogReviewRow
{
    public Guid ReviewId { get; set; }

    public Guid PogId { get; set; }

    public BusinessDate ReviewedOn { get; set; }

    public string Outcome { get; set; } = string.Empty;

    public string Notes { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}

/// <summary><c>pfc.pog_test</c>: one product test result of a POG (append-only).</summary>
internal sealed class PogTestRow
{
    public Guid TestId { get; set; }

    public Guid PogId { get; set; }

    public BusinessDate TestedOn { get; set; }

    public string Scenario { get; set; } = string.Empty;

    public string Result { get; set; } = string.Empty;

    public string? Notes { get; set; }

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}

/// <summary>
/// <c>pfc.regulatory_mapping</c>: a regulatory code of a product coverage under a regime and code list version (REQ-PFC-005).
/// <see cref="LegalStatus"/> is Settled, PendingOpinion or Unverified; only Settled is served in Production.
/// </summary>
internal sealed class RegulatoryMappingRow
{
    public Guid MappingId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Jurisdiction { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    public string CoverageCode { get; set; } = string.Empty;

    public string Regime { get; set; } = string.Empty;

    public string CodeList { get; set; } = string.Empty;

    public string TaxonomyVersion { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;

    public string LegalStatus { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}
