namespace CoreIns.Platform.Identity;

/// <summary>
/// Settings of external users, privileged access and agent delegation (BO-PLT-06), section <c>Platform:IdentityAccess</c>.
/// Everything that grants access is an explicit list and empty by default: nothing is elevatable and no agent client is
/// registered until the deployment says so (fail closed).
/// </summary>
public sealed class IdentityAccessOptions
{
    /// <summary>Configuration section.</summary>
    public const string Section = "Platform:IdentityAccess";

    /// <summary>Application roles that may be held through a time-boxed, approved elevation. Empty = no elevation is possible.</summary>
    public List<string> ElevatableRoles { get; } = [];

    /// <summary>Longest elevation a request may ask for, in minutes (hard ceiling 1440 by contract).</summary>
    public int MaxElevationMinutes { get; set; } = 480;

    /// <summary>How long an unanswered elevation request stays approvable, in minutes.</summary>
    public int RequestTtlMinutes { get; set; } = 1440;

    /// <summary>Entra application (client) ids registered as AI agents / service clients that may receive delegations. Empty = none.</summary>
    public List<string> AgentClients { get; } = [];

    /// <summary>Longest delegation a token exchange may issue, in seconds.</summary>
    public int MaxDelegationSeconds { get; set; } = 900;

    /// <summary>How long an invitation stays redeemable, in days.</summary>
    public int InvitationDays { get; set; } = 14;

    /// <summary>How long a recovery code stays redeemable, in minutes.</summary>
    public int RecoveryMinutes { get; set; } = 60;

    /// <summary>How often the worker expires elapsed elevations and stale requests, in seconds.</summary>
    public int SweepIntervalSeconds { get; set; } = 30;
}
