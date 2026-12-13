using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace PayOps.BankFile.Data;

/// <summary>
/// SAST business-day calendar. Payment cutoffs and daily sequence resets run in SAST;
/// rejection refund action dates skip Sundays and South African public holidays (matching legacy GetNextPaymentDate).
/// </summary>
public sealed class BusinessCalendar(IOptions<BankFileOptions> options, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeZoneInfo _timeZone = ResolveTimeZone(options.Value.TimeZone);

    public DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public DateTime BusinessNow => TimeZoneInfo.ConvertTimeFromUtc(UtcNow, _timeZone);

    public DateOnly BusinessToday => DateOnly.FromDateTime(BusinessNow);

    public DateOnly ToBusinessDate(DateTime utcDateTime)
    {
        var utc = utcDateTime.Kind == DateTimeKind.Utc
            ? utcDateTime
            : DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, _timeZone));
    }

    public static DateOnly NextBusinessDay(DateOnly date, IReadOnlySet<DateOnly> publicHolidays)
    {
        var candidate = date;
        while (candidate.DayOfWeek == DayOfWeek.Sunday || publicHolidays.Contains(candidate))
            candidate = candidate.AddDays(1);
        return candidate;
    }

    public async Task<HashSet<DateOnly>> LoadHolidaysAsync(BankFileDbContext db, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var dates = await db.PublicHolidays
            .AsNoTracking()
            .Where(h => h.HolidayDate >= from && h.HolidayDate <= to)
            .Select(h => h.HolidayDate)
            .ToListAsync(ct);
        return dates.ToHashSet();
    }

    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("South Africa Standard Time");
        }
    }
}
