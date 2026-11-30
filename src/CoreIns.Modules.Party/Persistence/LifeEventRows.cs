using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Party.Persistence;

/// <summary><c>pty.life_event</c> (BO-PTY-13, REQ-PTY-113): STARTED, then COMPLETED (effects applied) and possibly REVERSED.</summary>
internal sealed class LifeEventRow
{
    public Guid LifeEventId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public PartyId PartyId { get; set; }

    public string EventType { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public BusinessDate EffectiveDate { get; set; }

    public AccountId? AccountId { get; set; }

    public string? MemberRole { get; set; }

    public string? EvidenceRef { get; set; }

    public string? Note { get; set; }

    public string? ReverseReason { get; set; }

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant UpdatedAt { get; set; }
}

/// <summary><c>pty.life_event_effect</c>: one membership change made when a life event completed; reverse restores exactly these.</summary>
internal sealed class LifeEventEffectRow
{
    public Guid EffectId { get; set; }

    public Guid LifeEventId { get; set; }

    /// <summary>MEMBER_ADDED or MEMBER_REMOVED.</summary>
    public string Kind { get; set; } = string.Empty;

    public AccountId AccountId { get; set; }

    public PartyId PartyId { get; set; }

    /// <summary>The <c>account_member</c> row that was added or removed.</summary>
    public Guid MemberId { get; set; }
}

/// <summary>
/// <c>pty.account_restructure</c> (BO-PTY-13, REQ-PTY-123/124/126): a merge, split or policy-move request. REQUESTED while the policies wait for
/// <c>pol.PolicyMove.execute</c> (the open job that blocks a second request on the source account); COMPLETED when nothing is left to do.
/// </summary>
internal sealed class AccountRestructureRow
{
    public Guid RequestId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>MERGE, SPLIT or POLICY_MOVE.</summary>
    public string Kind { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public AccountId SourceAccountId { get; set; }

    public AccountId TargetAccountId { get; set; }

    public Guid[] PolicyIds { get; set; } = [];

    public Guid[] MovedPartyIds { get; set; } = [];

    /// <summary>The listed policies POL has confirmed moved (<c>PolicyMoved</c>, BO-POL-15); the request completes when all are.</summary>
    public Guid[] MovedPolicyIds { get; set; } = [];

    public string? WorkActivityRef { get; set; }

    public BusinessDate RequestedOn { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public Instant RequestedAt { get; set; }
}
