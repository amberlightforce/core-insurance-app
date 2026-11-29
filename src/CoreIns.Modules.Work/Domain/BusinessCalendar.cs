using System.Collections.Concurrent;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Work.Domain;

/// <summary>A public holiday of a business calendar and how far its date is confirmed.</summary>
/// <param name="Date">Local date.</param>
/// <param name="Name">English name.</param>
/// <param name="LegalStatus"><see cref="BusinessCalendar.Unverified"/> until a market pack owner confirms the date.</param>
internal sealed record Holiday(DateOnly Date, string Name, string LegalStatus);

/// <summary>Where the holidays of a jurisdiction come from (the market pack, once it publishes them).</summary>
internal interface IHolidaySource
{
    /// <summary>The holidays of <paramref name="year"/> (local dates).</summary>
    IReadOnlyList<Holiday> ForYear(int year);
}

/// <summary>No holidays: only the weekly pattern applies (jurisdictions the slice has no holiday list for).</summary>
internal sealed class NoHolidays : IHolidaySource
{
    public static readonly NoHolidays Instance = new();

    public IReadOnlyList<Holiday> ForYear(int year) => [];
}

/// <summary>
/// Greek public holidays computed from the fixed dates and Orthodox Easter. They are NOT confirmed by any pack or legal source in the repository, so
/// every row is <see cref="BusinessCalendar.Unverified"/> (fail-closed status): nothing here is a legal deadline, the calendar only moves internal SLA targets.
/// TODO(hardening): replace by the market pack's holiday list (confirmed dates, regional and bank holidays, Labour Day moved from Easter Sunday/Monday).
/// </summary>
internal sealed class GreekHolidays : IHolidaySource
{
    public static readonly GreekHolidays Instance = new();

    /// <summary>Orthodox Easter Sunday (Gregorian date) of <paramref name="year"/>: Meeus Julian algorithm plus the 13-day offset valid 1900 to 2099.</summary>
    public static DateOnly OrthodoxEaster(int year)
    {
        var a = year % 4;
        var b = year % 7;
        var c = year % 19;
        var d = ((19 * c) + 15) % 30;
        var e = ((2 * a) + (4 * b) - d + 34) % 7;
        var month = (d + e + 114) / 31;
        var day = ((d + e + 114) % 31) + 1;
        return new DateOnly(year, month, day).AddDays(13);
    }

    public IReadOnlyList<Holiday> ForYear(int year)
    {
        var easter = OrthodoxEaster(year);
        var u = BusinessCalendar.Unverified;
        return
        [
            new(new DateOnly(year, 1, 1), "New Year's Day", u),
            new(new DateOnly(year, 1, 6), "Epiphany", u),
            new(easter.AddDays(-48), "Clean Monday", u),
            new(new DateOnly(year, 3, 25), "Independence Day", u),
            new(easter.AddDays(-2), "Good Friday", u),
            new(easter.AddDays(1), "Easter Monday", u),
            new(new DateOnly(year, 5, 1), "Labour Day", u),
            new(easter.AddDays(50), "Whit Monday (Holy Spirit)", u),
            new(new DateOnly(year, 8, 15), "Dormition of the Theotokos", u),
            new(new DateOnly(year, 10, 28), "Ochi Day", u),
            new(new DateOnly(year, 12, 25), "Christmas Day", u),
            new(new DateOnly(year, 12, 26), "Synaxis of the Theotokos", u),
        ];
    }
}

/// <summary>
/// The business calendar of one legal entity (BO-WRK-05): working weekdays with opening hours in the entity's time zone, minus public holidays.
/// Business time is the elapsed time inside the daily windows. Europe/Athens changes the clock at night, so a window is always its nominal length;
/// a zone that changes inside the window would count the real elapsed time.
/// </summary>
internal sealed class BusinessCalendar
{
    /// <summary>Legal status of holidays nobody confirmed (the fail-closed default).</summary>
    public const string Unverified = "UNVERIFIED";

    private const int MaxScanDays = 4000;

    private readonly IHolidaySource _holidays;
    private readonly ConcurrentDictionary<int, IReadOnlyDictionary<DateOnly, Holiday>> _years = new();

    public BusinessCalendar(
        TimeZoneInfo zone, TimeOnly opens, TimeOnly closes, IHolidaySource? holidays = null, IReadOnlySet<DayOfWeek>? workingDays = null, bool wallClock = false)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (closes <= opens)
        {
            throw new ArgumentException("The business day must close after it opens.", nameof(closes));
        }

        Zone = zone;
        Opens = opens;
        Closes = closes;
        WallClock = wallClock;
        _holidays = holidays ?? NoHolidays.Instance;
        WorkingDays = workingDays ?? new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
    }

    public TimeZoneInfo Zone { get; }

    public TimeOnly Opens { get; }

    public TimeOnly Closes { get; }

    public IReadOnlySet<DayOfWeek> WorkingDays { get; }

    /// <summary>True: minutes are plain elapsed minutes (the former behaviour; <c>Work:SlaCalendarMode = Wall</c>).</summary>
    public bool WallClock { get; }

    /// <summary>The local date of <paramref name="instant"/> in the calendar's zone.</summary>
    public DateOnly LocalDate(Instant instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(instant.ToUtcDateTime(), Zone));

    /// <summary>The holiday on <paramref name="date"/>, or null.</summary>
    public Holiday? HolidayOn(DateOnly date) =>
        _years.GetOrAdd(date.Year, y => _holidays.ForYear(y).GroupBy(h => h.Date).ToDictionary(g => g.Key, g => g.First())).GetValueOrDefault(date);

    /// <summary>True when <paramref name="date"/> is a working weekday and no holiday.</summary>
    public bool IsBusinessDay(DateOnly date) => WorkingDays.Contains(date.DayOfWeek) && HolidayOn(date) is null;

    /// <summary>The instants of local midnight starting and ending the local day of <paramref name="instant"/> (a DST day is 23 or 25 hours long).</summary>
    public (Instant Start, Instant End) LocalDayBounds(Instant instant)
    {
        var date = LocalDate(instant);
        return (ToInstant(date, TimeOnly.MinValue), ToInstant(date.AddDays(1), TimeOnly.MinValue));
    }

    /// <summary>
    /// The instant at which <paramref name="minutes"/> of business time have elapsed since <paramref name="start"/>. A start outside business hours
    /// begins counting at the next opening; a target that ends exactly at closing stays on that day.
    /// </summary>
    public Instant AddBusinessMinutes(Instant start, int minutes)
    {
        if (minutes <= 0)
        {
            return start;
        }

        var remaining = TimeSpan.FromMinutes(minutes);
        if (WallClock)
        {
            return start + remaining;
        }

        var date = LocalDate(start);
        for (var i = 0; i < MaxScanDays; i++, date = date.AddDays(1))
        {
            if (!IsBusinessDay(date))
            {
                continue;
            }

            var from = Instant.Max(start, ToInstant(date, Opens));
            var to = ToInstant(date, Closes);
            if (from >= to)
            {
                continue;
            }

            var available = to - from;
            if (remaining <= available)
            {
                return from + remaining;
            }

            remaining -= available;
        }

        throw new InvalidOperationException("The business calendar has no working day within the scan horizon.");
    }

    /// <summary>Business time elapsed between two instants (zero when <paramref name="to"/> is not after <paramref name="from"/>).</summary>
    public TimeSpan BusinessTimeBetween(Instant from, Instant to)
    {
        if (to <= from)
        {
            return TimeSpan.Zero;
        }

        if (WallClock)
        {
            return to - from;
        }

        var total = TimeSpan.Zero;
        var date = LocalDate(from);
        var last = LocalDate(to);
        for (var i = 0; i < MaxScanDays && date <= last; i++, date = date.AddDays(1))
        {
            if (!IsBusinessDay(date))
            {
                continue;
            }

            var a = Instant.Max(from, ToInstant(date, Opens));
            var b = Instant.Min(to, ToInstant(date, Closes));
            if (b > a)
            {
                total += b - a;
            }
        }

        return total;
    }

    /// <summary>A local date and time as an instant; a time inside a spring-forward gap moves one hour on, an ambiguous time takes its first (summer) occurrence.</summary>
    public Instant ToInstant(DateOnly date, TimeOnly time)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        if (Zone.IsInvalidTime(local))
        {
            local = local.AddTicks(TimeSpan.TicksPerHour);
        }

        var utc = Zone.IsAmbiguousTime(local)
            ? DateTime.SpecifyKind(local - Zone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc)
            : TimeZoneInfo.ConvertTimeToUtc(local, Zone);
        return Instant.FromUtcDateTime(utc);
    }
}
