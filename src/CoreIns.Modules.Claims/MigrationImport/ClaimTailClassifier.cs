namespace CoreIns.Modules.Claims.MigrationImport;

/// <summary>How a legacy claim is carried over (BO-MIG-09).</summary>
internal enum ClaimTailClass
{
    /// <summary>Open short-tail (motor damage) claim: runs off in the legacy system; routing stays Legacy and nothing is imported.</summary>
    ShortTailRunOff,

    /// <summary>Open bodily-injury or long-tail claim: converts with full history and the original clock start.</summary>
    FullHistory,

    /// <summary>Closed claim inside the claims-history period: converts as a closed summary (header and one exposure, no history, no clock).</summary>
    ClosedSummary,

    /// <summary>Closed claim older than the claims-history period: goes to the archive, not into the core.</summary>
    Archive,
}

/// <summary>The class codes carried on the batch item and in the batch report counts.</summary>
internal static class ClaimTailClasses
{
    public const string ShortTailRunOff = "SHORT_TAIL_RUN_OFF";
    public const string FullHistory = "FULL_HISTORY";
    public const string ClosedSummary = "CLOSED_SUMMARY";
    public const string Archive = "ARCHIVE";

    public static string Code(ClaimTailClass tail) => tail switch
    {
        ClaimTailClass.ShortTailRunOff => ShortTailRunOff,
        ClaimTailClass.FullHistory => FullHistory,
        ClaimTailClass.ClosedSummary => ClosedSummary,
        _ => Archive,
    };
}

/// <summary>
/// Pure classification of a legacy claim by tail. Open: property damage (MTPL_PD) without the long-tail flag is short tail and
/// runs off in legacy; everything else open (bodily injury, flagged long tail) converts in full. Closed: inside the history period
/// (closed on or after today minus <c>historyYears</c> years) converts in summary; older goes to the archive. A closed claim with no
/// close date cannot be placed and goes to the archive (the cautious side: no history is asserted in the core).
/// </summary>
internal static class ClaimTailClassifier
{
    public static ClaimTailClass Classify(bool closed, bool propertyDamage, bool longTail, DateOnly? closedOn, DateOnly today, int historyYears)
    {
        if (!closed)
        {
            return propertyDamage && !longTail ? ClaimTailClass.ShortTailRunOff : ClaimTailClass.FullHistory;
        }

        return closedOn is { } on && on >= today.AddYears(-historyYears) ? ClaimTailClass.ClosedSummary : ClaimTailClass.Archive;
    }
}
