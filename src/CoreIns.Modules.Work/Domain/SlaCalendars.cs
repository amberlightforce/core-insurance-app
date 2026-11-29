using System.Globalization;
using CoreIns.Modules.Work.Jobs;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Work.Domain;

/// <summary>
/// The business calendar of a legal entity: its time zone comes from the legal-entity directory (the MKT registry's <c>timezone</c>), the opening hours from
/// <see cref="WorkOptions"/>, the holidays from the jurisdiction's source (Greece only). <c>Work:SlaCalendarMode = Wall</c> turns business time off
/// and reproduces the former wall-clock minutes (day bounds still use the entity's zone).
/// </summary>
internal sealed class SlaCalendars(ILegalEntityDirectory legalEntities, IOptions<WorkOptions> options)
{
    /// <summary>The calendar of <paramref name="legalEntity"/> in <paramref name="jurisdiction"/> (null: no holidays).</summary>
    public BusinessCalendar For(LegalEntityCode legalEntity, Jurisdiction? jurisdiction)
    {
        var zone = legalEntities.TimeZoneOf(legalEntity);
        var settings = options.Value;
        if (string.Equals(settings.SlaCalendarMode, WorkOptions.WallMode, StringComparison.OrdinalIgnoreCase))
        {
            return new BusinessCalendar(zone, TimeOnly.MinValue, new TimeOnly(23, 0), wallClock: true);
        }

        IHolidaySource holidays = string.Equals(jurisdiction?.Value, "GR", StringComparison.Ordinal) && settings.ApplyUnverifiedHolidays ? GreekHolidays.Instance : NoHolidays.Instance;
        return new BusinessCalendar(zone, Time(settings.BusinessDayStart), Time(settings.BusinessDayEnd), holidays);
    }

    private static TimeOnly Time(string text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw new InvalidOperationException($"Work business day time '{text}' is not HH:mm.");
}
