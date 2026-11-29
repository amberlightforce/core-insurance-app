using CoreIns.Modules.Work.Persistence;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Work.Domain;

/// <summary>The explained priority score of an open activity (REQ-WRK-091): each factor's points and their sum, 0 to 100.</summary>
internal sealed record PriorityScore(int Total, int PriorityPoints, int AgePoints, int SlaRiskPoints, int AmountPoints)
{
    private const int HighPriorityPoints = 30;
    private const int MaxAgePoints = 20;
    private const int HoursPerAgePoint = 3;
    private const int MaxSlaRiskPoints = 40;

    /// <summary>
    /// Priority HIGH 30; age one point per three hours open, at most 20; SLA risk the share of the target window used (0 to 40, a breached target is 40);
    /// amount band HIGH 10, MEDIUM 5, anything else 0. Integer arithmetic only. Closed activities have no score.
    /// TODO(hardening): weights and amount band points from configuration.
    /// </summary>
    public static PriorityScore? Compute(ActivityRow row, Instant now)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.State != ActivityRow.Open)
        {
            return null;
        }

        var priority = row.Priority == "HIGH" ? HighPriorityPoints : 0;
        var ageHours = (now - row.CreatedAt).Ticks / TimeSpan.TicksPerHour;
        var age = (int)Math.Clamp(ageHours / HoursPerAgePoint, 0, MaxAgePoints);
        var risk = 0;
        if (row.BreachedAt is not null || (row.TargetAt is { } t && now >= t))
        {
            risk = MaxSlaRiskPoints;
        }
        else if (row.TargetAt is { } target && target > row.CreatedAt)
        {
            var used = (now - row.CreatedAt).Ticks * MaxSlaRiskPoints / (target - row.CreatedAt).Ticks;
            risk = (int)Math.Clamp(used, 0, MaxSlaRiskPoints);
        }

        var amount = row.AmountBand switch { "HIGH" => 10, "MEDIUM" => 5, _ => 0 };
        return new PriorityScore(priority + age + risk + amount, priority, age, risk, amount);
    }
}
