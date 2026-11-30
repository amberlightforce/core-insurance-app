using CoreIns.SharedKernel;

namespace CoreIns.Modules.Data.Persistence;

/// <summary>A reconciled FIN extract an actuarial valuation is run on (BO-DAT-09). Only hashes and counts are kept; the files stay in FIN.</summary>
internal sealed class ActuarialInputSetRow
{
    public Guid InputSetId { get; set; }

    public string LegalEntity { get; set; } = string.Empty;

    public DateOnly ValuationDate { get; set; }

    public string ModelVersion { get; set; } = string.Empty;

    public Guid ModelId { get; set; }

    public Guid ExtractId { get; set; }

    public int PolicyRowCount { get; set; }

    public int ClaimRowCount { get; set; }

    public string PolicySha256 { get; set; } = string.Empty;

    public string ClaimSha256 { get; set; } = string.Empty;

    public decimal LrcBalance { get; set; }

    public decimal LicBalance { get; set; }

    public string Attestation { get; set; } = string.Empty;

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

/// <summary>An actuarial valuation run (BO-DAT-09): OPEN, RESULT_INVALID, RESULT_SUBMITTED (FIN holds the result set), SUPERSEDED. One non-superseded run per legal entity and valuation date.</summary>
internal sealed class ActuarialRunRow
{
    public Guid RunId { get; set; }

    public Guid InputSetId { get; set; }

    public string LegalEntity { get; set; } = string.Empty;

    public DateOnly ValuationDate { get; set; }

    public string ModelVersion { get; set; } = string.Empty;

    public Guid ExtractId { get; set; }

    public string Status { get; set; } = "OPEN";

    public Guid? FinResultSetId { get; set; }

    public string RunAttestation { get; set; } = string.Empty;

    public string? ResultAttestation { get; set; }

    public string? SupersedeReason { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary>An SCR/MCR result set from the risk function (BO-DAT-09). The layout is Unverified (D-REG).</summary>
internal sealed class ScrResultSetRow
{
    public Guid ResultSetId { get; set; }

    public string LegalEntity { get; set; } = string.Empty;

    public string Period { get; set; } = string.Empty;

    public string Status { get; set; } = "SUBMITTED";

    public string DataPoints { get; set; } = "[]";

    public string Findings { get; set; } = "[]";

    public string FileSha256 { get; set; } = string.Empty;

    public string LegalStatus { get; set; } = "Unverified";

    public string PreparerAttestation { get; set; } = string.Empty;

    public string PreparedBy { get; set; } = string.Empty;

    public string? PreparedOnBehalfOf { get; set; }

    public Instant SubmittedAt { get; set; }

    public string? AcceptedBy { get; set; }

    public Instant? AcceptedAt { get; set; }

    public string? AcceptComment { get; set; }

    public int RecordVersion { get; set; } = 1;
}
