using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Channels.Domain;

/// <summary>States of a quote-and-buy journey (BO-CHN-06).</summary>
internal static class JourneyStatuses
{
    /// <summary>Answers are being collected; no POL job yet (or the quote lapsed and must be redone).</summary>
    public const string Draft = "DRAFT";

    /// <summary>A POL job was started and quoted; the price is frozen on that quote version.</summary>
    public const string Quoted = "QUOTED";

    /// <summary>The down payment was requested from BIL and is not cleared yet; confirming again checks it.</summary>
    public const string PaymentPending = "PAYMENT_PENDING";

    /// <summary>Handed to staff (matrix REFER, underwriting referral); the customer cannot bind it.</summary>
    public const string Referred = "REFERRED";

    /// <summary>The quote version was bound: the policy exists.</summary>
    public const string Purchased = "PURCHASED";

    public const string Abandoned = "ABANDONED";

    /// <summary>The retention of the journey ran out; it can no longer be resumed.</summary>
    public const string Expired = "EXPIRED";

    public static readonly IReadOnlyList<string> All = [Draft, Quoted, PaymentPending, Referred, Purchased, Abandoned, Expired];

    /// <summary>States in which the customer can still work on the journey.</summary>
    public static bool IsOpen(string status) => status is Draft or Quoted or PaymentPending;
}

internal static class JourneyTypes
{
    public const string Motor = "MOTOR";
    public const string Home = "HOME";

    public static readonly IReadOnlyList<string> All = [Motor, Home];
}

internal static class SessionStatuses
{
    public const string Open = "OPEN";
    public const string Expired = "EXPIRED";

    public static readonly IReadOnlyList<string> All = [Open, Expired];
}

/// <summary>
/// One visit of a customer (or anonymous prospect) to a channel (BO-CHN-06). It idles out; the journeys it carried survive it and are resumed
/// into a new session. Holds no personal data: the subject is the sign-in identity (a pseudonymous actor id).
/// </summary>
internal sealed class ChannelSessionRow
{
    public Guid SessionId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>The caller's actor string (<c>user:...</c>).</summary>
    public string Subject { get; set; } = string.Empty;

    /// <summary>The linked party, when the caller is a linked customer.</summary>
    public Guid? PartyId { get; set; }

    public bool Anonymous { get; set; }

    public string Channel { get; set; } = string.Empty;

    public string Status { get; set; } = SessionStatuses.Open;

    public Instant CreatedAt { get; set; }

    public Instant LastActivityAt { get; set; }

    public Instant ExpiresAt { get; set; }
}

/// <summary>
/// The saved state of one journey: the customer's answers, the POL job quoted from them with the price shown, and the purchase outcome. The
/// price columns are what the purchase checks the customer's acknowledged total against; the bind uses exactly this quote version.
/// </summary>
internal sealed class JourneyStateRow
{
    public Guid JourneyId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid SessionId { get; set; }

    public string Subject { get; set; } = string.Empty;

    /// <summary>The policyholder party the quote was started for (linked party, or the configured prospect party).</summary>
    public Guid? PartyId { get; set; }

    public string JourneyType { get; set; } = JourneyTypes.Motor;

    public string Status { get; set; } = JourneyStatuses.Draft;

    /// <summary>The answers collected so far (jsonb object).</summary>
    public string Context { get; set; } = "{}";

    public string? Product { get; set; }

    public Guid? JobId { get; set; }

    public string? JobNumber { get; set; }

    public int? VersionNo { get; set; }

    public decimal? QuotedPremium { get; set; }

    public decimal? QuotedTaxes { get; set; }

    /// <summary>The total shown to the customer and bound.</summary>
    public decimal? QuotedTotal { get; set; }

    public string? Currency { get; set; }

    public Instant? QuoteValidUntil { get; set; }

    /// <summary>POL said the quote can be bound (false for quick quotes and RAT refusals).</summary>
    public bool Bindable { get; set; }

    /// <summary>Underwriting referred the quote: the purchase goes to staff.</summary>
    public bool UwReferred { get; set; }

    public string? PaymentPlanOption { get; set; }

    public string? PaymentMethod { get; set; }

    public string? PaymentLink { get; set; }

    public string? PaymentReference { get; set; }

    public Guid? TicketId { get; set; }

    public Guid? PolicyId { get; set; }

    public string? PolicyNumber { get; set; }

    public Guid? CoverNoteDocumentId { get; set; }

    public Guid? TransactionId { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>After this the journey is EXPIRED (draft retention).</summary>
    public Instant ResumeUntil { get; set; }
}

/// <summary>A wrong co-view code (BO-CHN-11 lockout). The code itself is never stored.</summary>
internal sealed class CoViewAttemptRow
{
    public Guid AttemptId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Actor { get; set; } = string.Empty;

    public Instant AttemptedAt { get; set; }
}
