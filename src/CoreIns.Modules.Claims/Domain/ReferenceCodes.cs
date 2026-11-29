namespace CoreIns.Modules.Claims.Domain;

/// <summary>Code lists the slice validates against. Values come from the PRD text, never invented.</summary>
internal static class ReferenceCodes
{
    /// <summary>Shared channel code list (R-84, REQ-CLM-036).</summary>
    public static IReadOnlySet<string> Channels { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "STAFF", "CONTACT_CENTRE", "WEB_DIRECT", "APP", "BROKER_PORTAL", "AGENT_PORTAL", "BANK_BRANCH", "BANK_EMBEDDED", "PARTNER_API", "AI_AGENT",
    };

    /// <summary>Receipt media (REQ-CLM-036; SCR-CLM-01 field list).</summary>
    public static IReadOnlySet<string> ReceiptMedia { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "TELEPHONE", "EMAIL", "LETTER", "FAX", "SMS", "IN_PERSON", "ELECTRONIC",
    };

    /// <summary>
    /// Channels accepted at FNOL: the staff channels (SL2-CLM-CORE) and, since BO-CHN-07, the customer portal (WEB_DIRECT), the broker/agent portals and
    /// the partner API, whose submissions come through CHN after it checked ownership and the permission matrix.
    /// TODO(hardening): the Draft-confirmation rule of REQ-CLM-038 for partner/repairer FNOL (CHN sends the claim as submitted today).
    /// </summary>
    public static IReadOnlySet<string> SliceChannels { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "STAFF", "CONTACT_CENTRE", "WEB_DIRECT", "BROKER_PORTAL", "AGENT_PORTAL", "PARTNER_API",
    };

    /// <summary>Lines of business the slice accepts (D-SL2-01: motor).</summary>
    public static IReadOnlySet<string> SliceLines { get; } = new HashSet<string>(StringComparer.Ordinal) { "MOTOR" };

    /// <summary>Match reasons of a duplicate candidate (REQ-CLM-041).</summary>
    public const string SamePolicy = "SAME_POLICY";

    /// <summary>Same loss date (Athens business date).</summary>
    public const string SameLossDate = "SAME_LOSS_DATE";

    /// <summary>Same loss cause.</summary>
    public const string SameLossCause = "SAME_LOSS_CAUSE";
}
