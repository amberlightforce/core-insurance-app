using CoreIns.SharedKernel;

namespace CoreIns.Modules.Data.Persistence;

/// <summary>
/// A purpose grant (BO-DAT-07): one grantee may read the named columns of one data set for one purpose until the expiry.
/// REQUESTED -> ACTIVE | REJECTED (a second person decides), ACTIVE -> REVOKED. Nothing is deleted.
/// </summary>
internal sealed class PurposeGrantRow
{
    public Guid GrantId { get; set; }

    public string LegalEntity { get; set; } = string.Empty;

    public string Purpose { get; set; } = string.Empty;

    public string DataSet { get; set; } = string.Empty;

    /// <summary>Comma-separated column names, sorted (the catalogue has no commas in names).</summary>
    public string Columns { get; set; } = string.Empty;

    public string Grantee { get; set; } = string.Empty;

    public Instant ExpiresAt { get; set; }

    public string Status { get; set; } = "REQUESTED";

    public string RequestedBy { get; set; } = string.Empty;

    public string? RequestedOnBehalfOf { get; set; }

    public Instant RequestedAt { get; set; }

    public string? DecidedBy { get; set; }

    public Instant? DecidedAt { get; set; }

    public string? DecisionNote { get; set; }

    public string? RevokedBy { get; set; }

    public Instant? RevokedAt { get; set; }

    public string? RevokeReason { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary>
/// Links a subject token to a business id held in the conformed layer (policy, invoice or claim), so erasure and restriction can reach
/// the <c>rpt_conformed</c> rows. Written by the feed or seeding (<c>SubjectLinkStore</c>); erasure marks the link anonymised and the rows lose their identifiers.
/// </summary>
internal sealed class SubjectLinkRow
{
    public Guid LinkId { get; set; }

    public string SubjectToken { get; set; } = string.Empty;

    public string LegalEntity { get; set; } = string.Empty;

    /// <summary>POLICY (fact_policy_term.policy_id), INVOICE (fact_premium.invoice_id) or CLAIM (fact_claim_movement.claim_id).</summary>
    public string Kind { get; set; } = string.Empty;

    public Guid BusinessId { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant? RestrictedAt { get; set; }

    public Instant? AnonymisedAt { get; set; }
}
