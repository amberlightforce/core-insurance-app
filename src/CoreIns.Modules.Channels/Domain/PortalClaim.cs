using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Channels.Domain;

/// <summary>Channel codes CHN sends to <c>clm.Fnol.submit</c> (shared channel list R-84).</summary>
internal static class ClaimReportChannels
{
    public const string Portal = "WEB_DIRECT";
    public const string Partner = "PARTNER_API";
}

/// <summary>Lifecycle of a claimant's payee proposal (BO-CHN-07).</summary>
internal static class ClaimPayeeProposalStatuses
{
    /// <summary>Proposed by the claimant; staff collect the account details through CLM.</summary>
    public const string Proposed = "PROPOSED";

    public static readonly IReadOnlyList<string> All = [Proposed];
}

/// <summary>Who the proposed payee is, relative to the claimant.</summary>
internal static class ClaimPayeeRelationships
{
    public const string Claimant = "CLAIMANT";
    public const string Repairer = "REPAIRER";
    public const string Other = "OTHER";

    public static readonly IReadOnlyList<string> All = [Claimant, Repairer, Other];
}

/// <summary>
/// A claim reported through a CHN channel: ids only (the claim itself lives in CLM, REQ-CHN-305). Remembers who reported it on which channel so the
/// reporter's own reports can be found again, and makes a replayed report idempotent for the channel (one row per claim).
/// </summary>
internal sealed class ClaimReportRow
{
    public Guid ReportId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public ClaimId ClaimId { get; set; }

    public ClaimNumber ClaimNumber { get; set; }

    public PolicyId PolicyId { get; set; }

    /// <summary>The customer party for a portal report; null for a partner report.</summary>
    public PartyId? PartyId { get; set; }

    /// <summary>The producer code the partner reported under; null for a portal report.</summary>
    public string? ProducerCode { get; set; }

    public string Channel { get; set; } = string.Empty;

    public string ReportedBy { get; set; } = string.Empty;

    public Instant ReportedAt { get; set; }
}

/// <summary>
/// The claimant's proposal of who is paid for a claim. Holds NO bank data (no IBAN, no account number, no holder name): the account is captured
/// by staff in CLM (<c>clm.PayeeAccount.capture</c>), the free-text note rides on the staff ticket only.
/// </summary>
internal sealed class ClaimPayeeProposalRow
{
    public Guid ProposalId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public ClaimId ClaimId { get; set; }

    public ClaimNumber ClaimNumber { get; set; }

    public PartyId PartyId { get; set; }

    public string Relationship { get; set; } = ClaimPayeeRelationships.Claimant;

    public string Status { get; set; } = ClaimPayeeProposalStatuses.Proposed;

    public Guid TicketId { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}
