using CoreIns.SharedKernel;

namespace CoreIns.Modules.Rating.Persistence;

/// <summary>
/// <c>rat.golden_case</c> (BO-RAT-07): one golden test case of a product's tariff: a risk tree, a coverage, a rating date and the expected premium.
/// The expected value changes only through an approved rebaseline (<see cref="BaselineVersion"/> counts the changes), never by an update from a request.
/// </summary>
internal sealed class GoldenCaseRow
{
    public Guid CaseId { get; set; }

    public string ProductCode { get; set; } = string.Empty;

    public string Suite { get; set; } = string.Empty;

    public string CaseCode { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>The risk tree as the rating input carries it (vehicle, driver, coverages).</summary>
    public string RiskInput { get; set; } = "{}";

    public string Coverage { get; set; } = string.Empty;

    public DateOnly BasisDate { get; set; }

    public decimal ExpectedPremium { get; set; }

    public int BaselineVersion { get; set; }

    public Instant UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary><c>rat.golden_run</c>: the record of one golden-suite run against a candidate artefact (append only).</summary>
internal sealed class GoldenRunRow
{
    public Guid RunId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string ArtefactHash { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    /// <summary>PASSED or FAILED.</summary>
    public string Outcome { get; set; } = string.Empty;

    /// <summary>JSON array of per-suite results (suite, total, passed, failedCases).</summary>
    public string Results { get; set; } = "[]";

    public Instant RunAt { get; set; }

    public string RunBy { get; set; } = string.Empty;
}

/// <summary><c>rat.golden_rebaseline</c>: a proposal to change the expected premiums, bound to a PLT approval (RAT.GoldenRebaseline).</summary>
internal sealed class GoldenRebaselineRow
{
    public Guid RebaselineId { get; set; }

    public Guid LegalEntityId { get; set; }

    public Guid RunId { get; set; }

    public string ArtefactHash { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    /// <summary>JSON array of proposals: caseCode, suite, expected (current) and proposed.</summary>
    public string Proposals { get; set; } = "[]";

    public string Reason { get; set; } = string.Empty;

    public string PayloadHash { get; set; } = string.Empty;

    public Guid ApprovalRequestId { get; set; }

    /// <summary>PENDING, APPLIED or REJECTED.</summary>
    public string Status { get; set; } = string.Empty;

    public Instant RequestedAt { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public Instant? DecidedAt { get; set; }
}
