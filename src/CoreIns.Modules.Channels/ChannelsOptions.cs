using System.ComponentModel.DataAnnotations;

namespace CoreIns.Modules.Channels;

/// <summary>Configuration section <c>Channels</c>.</summary>
public sealed class ChannelsOptions
{
    /// <summary>Configuration section.</summary>
    public const string Section = "Channels";

    /// <summary>Time zone whose calendar days count the withdrawal window (the last day ends 23:59:59 there).</summary>
    [Required]
    public string TimeZone { get; set; } = "Europe/Athens";

    /// <summary>
    /// ILLUSTRATIVE (legalStatus ILLUSTRATIVE, D-SL6-06; PRD-05/PRD-17 not verified by the builder): days after the conclusion date
    /// in which the right can be exercised. To be replaced by the pack config <c>withdrawal.days</c> once MKT registers the key.
    /// </summary>
    [Range(1, 365)]
    public int WithdrawalDays { get; set; } = 14;

    /// <summary>Hours a confirmation token stays valid after the declaration.</summary>
    [Range(1, 24 * 14)]
    public int WithdrawalTokenHours { get; set; } = 48;

    /// <summary>
    /// Returns the confirmation token in the declare response (demo/ops/test stamps without a mail channel). The token also goes to the
    /// notification seam (<c>IWithdrawalNotifier</c>); production sets this to false once a real e-mail channel replaces the logging default.
    /// </summary>
    public bool ReturnWithdrawalToken { get; set; } = true;

    /// <summary>Seconds between sweeps that re-submit CONFIRMED withdrawals to POL (worker role).</summary>
    [Range(1, 86400)]
    public int SweepIntervalSeconds { get; set; } = 300;

    /// <summary>Seconds a request stays CONFIRMED before the sweeper takes it (the confirm call itself may still be finishing).</summary>
    [Range(0, 86400)]
    public int SweepGraceSeconds { get; set; } = 60;

    /// <summary>Seconds between webhook delivery passes (worker role).</summary>
    [Range(1, 86400)]
    public int WebhookSweepIntervalSeconds { get; set; } = 15;

    /// <summary>Attempts after which a webhook delivery is DEAD (a replay re-queues it).</summary>
    [Range(1, 20)]
    public int WebhookMaxAttempts { get; set; } = 6;

    /// <summary>Minutes of inactivity after which a channel session ends (journeys survive it and resume into a new session).</summary>
    [Range(1, 24 * 60)]
    public int SessionIdleMinutes { get; set; } = 30;

    /// <summary>Days a saved journey can be resumed after its last change.</summary>
    [Range(1, 365)]
    public int JourneyRetentionDays { get; set; } = 30;

    /// <summary>Hours a quote stays buyable when POL gives no validity end.</summary>
    [Range(1, 24 * 30)]
    public int QuoteFallbackValidityHours { get; set; } = 24;

    /// <summary>
    /// When true an anonymous caller (no linked party) must pass the bot-protection hook (<c>IBotProtection</c>) on journey and quote starts.
    /// With no real verifier registered this fails closed.
    /// </summary>
    public bool BotProtectionRequired { get; set; }

    /// <summary>
    /// Party that anonymous quotes are created under (POL needs a policyholder). Unset: anonymous callers can start and save journeys but must
    /// sign in to get a price.
    /// </summary>
    public Guid? AnonymousPolicyholderPartyId { get; set; }

    /// <summary>Wrong co-view codes one agent may enter within the code validity (10 minutes) before every further attempt is refused.</summary>
    [Range(1, 1000)]
    public int CoViewMaxFailedPerAgent { get; set; } = 5;

    /// <summary>Wrong co-view codes entered by all agents of a legal entity within the code validity before co-view start is refused for everyone (guessing across agents).</summary>
    [Range(1, 100000)]
    public int CoViewMaxFailedPerEntity { get; set; } = 50;

    /// <summary>The configured zone.</summary>
    public TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
}
