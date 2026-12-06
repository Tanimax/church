using ChurchAttendance.Application.Abstractions;
using ChurchAttendance.Application.Errors;
using ChurchAttendance.Domain;
using ChurchAttendance.SharedKernel;
using ChurchAttendance.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace ChurchAttendance.Application.CheckIn;

// The Sainte Cène of a Sunday that has passed, corrected from the yearly report: a member who
// took it but wasn't checked in, or one checked in by mistake. Uses IAppDbContextFactory
// because its caller is a Blazor Server component on a long-lived circuit.
public class SainteCeneCorrectionService(IAppDbContextFactory dbFactory, ChurchClock clock)
{
    // A correction is shown as taken at the time of the service, not when it was typed.
    public static readonly TimeOnly ServiceTime = new(11, 0);

    // The month's Sundays that have passed, and the one to suggest: the Sunday the Sainte
    // Cène was given that month, i.e. the one most members were checked in for.
    public async Task<SainteCeneMonth> GetMonthAsync(int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        var sundays = Enumerable.Range(0, DateTime.DaysInMonth(year, month))
            .Select(first.AddDays)
            .Where(d => d.DayOfWeek == DayOfWeek.Sunday && d <= clock.Today)
            .ToList();

        await using var db = await dbFactory.CreateDbContextAsync();
        var last = first.AddMonths(1).AddDays(-1);
        var given = await db.Attendances
            .Where(a => a.Type == AttendanceType.SainteCene && a.ServiceSession!.Date >= first && a.ServiceSession.Date <= last)
            .GroupBy(a => a.ServiceSession!.Date)
            .Select(g => new { Date = g.Key, Count = g.Count() })
            .OrderByDescending(g => g.Count).ThenBy(g => g.Date)
            .FirstOrDefaultAsync();

        return new SainteCeneMonth(sundays, given?.Date);
    }

    // The Sundays of that month the member is recorded as having taken it.
    public async Task<List<DateOnly>> GetMemberSundaysAsync(int memberId, int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Attendances
            .Where(a => a.MemberId == memberId && a.Type == AttendanceType.SainteCene
                && a.ServiceSession!.Date >= first && a.ServiceSession.Date <= last)
            .Select(a => a.ServiceSession!.Date)
            .OrderBy(d => d)
            .ToListAsync();
    }

    // Records the member's Sainte Cène that Sunday, and their presence at the service as a
    // scan would (CheckInService), marked with who corrected it.
    public async Task<Result> AddAsync(int memberId, DateOnly sunday, string correctedBy)
    {
        var dateCheck = CheckSunday(sunday);
        if (!dateCheck.IsSuccess)
        {
            return dateCheck;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var member = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId);
        if (member is null)
        {
            return SainteCeneErrors.MemberNotFound;
        }
        if (!member.IsActive || !member.IsBaptized)
        {
            return SainteCeneErrors.MemberNotEligible;
        }

        var session = await GetOrCreateSessionAsync(db, sunday);
        var attendances = await db.Attendances
            .Where(a => a.MemberId == memberId && a.ServiceSessionId == session.Id)
            .Select(a => a.Type)
            .ToListAsync();
        if (attendances.Contains(AttendanceType.SainteCene))
        {
            return SainteCeneErrors.AlreadyRecorded;
        }

        var at = clock.ToUtc(sunday.ToDateTime(ServiceTime));
        var by = $"Correction ({correctedBy})";
        db.Attendances.Add(new Attendance { MemberId = memberId, ServiceSessionId = session.Id, Type = AttendanceType.SainteCene, CheckedInAt = at, CheckedInBy = by });
        if (!attendances.Contains(AttendanceType.Culte))
        {
            db.Attendances.Add(new Attendance { MemberId = memberId, ServiceSessionId = session.Id, Type = AttendanceType.Culte, CheckedInAt = at, CheckedInBy = by });
        }

        try
        {
            await db.SaveChangesAsync();
        }
        catch (ConflictException)
        {
            // Someone else recorded it in the meantime (unique member + service + type).
            return SainteCeneErrors.AlreadyRecorded;
        }
        return Result.Success();
    }

    // Removes the member's Sainte Cène that Sunday. Their presence at the service stays: being
    // checked in for the Sainte Cène by mistake doesn't mean they weren't at church.
    public async Task<Result> RemoveAsync(int memberId, DateOnly sunday)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var attendance = await db.Attendances.SingleOrDefaultAsync(a =>
            a.MemberId == memberId && a.Type == AttendanceType.SainteCene && a.ServiceSession!.Date == sunday);
        if (attendance is null)
        {
            return SainteCeneErrors.NotRecorded;
        }
        db.Attendances.Remove(attendance);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    private Result CheckSunday(DateOnly sunday)
    {
        if (sunday.DayOfWeek != DayOfWeek.Sunday)
        {
            return SainteCeneErrors.NotASunday;
        }
        return sunday > clock.Today ? SainteCeneErrors.InTheFuture : Result.Success();
    }

    // A Sunday nobody was checked in for has no service session yet.
    private static async Task<ServiceSession> GetOrCreateSessionAsync(IAppDbContext db, DateOnly sunday)
    {
        var session = await db.ServiceSessions.SingleOrDefaultAsync(s => s.Date == sunday);
        if (session is not null)
        {
            return session;
        }

        session = new ServiceSession { Date = sunday, Label = "Culte du dimanche" };
        db.ServiceSessions.Add(session);
        try
        {
            await db.SaveChangesAsync();
            return session;
        }
        catch (ConflictException)
        {
            // Created meanwhile (a scan that Sunday, another correction): use that one.
            db.ServiceSessions.Remove(session);
            return await db.ServiceSessions.SingleAsync(s => s.Date == sunday);
        }
    }
}

// A month of the yearly report as the correction offers it.
public sealed record SainteCeneMonth(IReadOnlyList<DateOnly> PastSundays, DateOnly? SainteCeneSunday)
{
    // The Sunday to preselect: the month's Sainte Cène if it was given, else the first one.
    public DateOnly? Suggested
    {
        get
        {
            if (SainteCeneSunday is { } given && PastSundays.Contains(given))
            {
                return given;
            }
            return PastSundays.Count > 0 ? PastSundays[0] : null;
        }
    }
}
