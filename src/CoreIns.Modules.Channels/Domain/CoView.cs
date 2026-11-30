using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Channels.Domain;

internal static class CoViewStates
{
    /// <summary>The customer issued a code; no agent has used it yet.</summary>
    public const string Offered = "OFFERED";

    public const string Active = "ACTIVE";
    public const string Ended = "ENDED";

    /// <summary>The customer asked for a new code, which withdrew this one.</summary>
    public const string Withdrawn = "WITHDRAWN";

    public static readonly IReadOnlyList<string> All = [Offered, Active, Ended, Withdrawn];
}

internal static class CoViewRules
{
    /// <summary>How long a code the customer reads out stays usable.</summary>
    public static readonly TimeSpan ConsentLifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long a co-view stays open (REQ-CHN-307: 30 minutes).</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(30);

    public const string MethodCode = "CODE";
}

/// <summary>
/// One consented co-view (REQ-CHN-307). The consent code is never stored, only its hash. An OFFERED row is the customer's consent waiting for
/// an agent; starting it makes it ACTIVE for a fixed time; it is read-only and ends by the agent, by expiry (<see cref="ExpiresAt"/>) or never
/// reopens (a new session needs a new code).
/// </summary>
internal sealed class CoViewSessionRow
{
    public Guid SessionId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public PartyId PartyId { get; set; }

    public string CodeHash { get; set; } = string.Empty;

    public string ConsentMethod { get; set; } = CoViewRules.MethodCode;

    public string State { get; set; } = CoViewStates.Offered;

    public Instant OfferedAt { get; set; }

    public Instant OfferExpiresAt { get; set; }

    public string? StaffActor { get; set; }

    public Instant? StartedAt { get; set; }

    public Instant? ExpiresAt { get; set; }

    public Instant? EndedAt { get; set; }

    public string? EndedBy { get; set; }
}
