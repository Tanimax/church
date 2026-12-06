using ChurchAttendance.Application.CheckIn;
using ChurchAttendance.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ChurchAttendance.Tests.Services;

// Correcting the Sainte Cène of a past Sunday from the yearly report, on a clock frozen on
// Saturday 24 October 2026: October's Sundays 4, 11 and 18 have passed, the 25th not yet.
public sealed class SainteCeneCorrectionServiceTests : IDisposable
{
    private static readonly DateOnly October4 = new(2026, 10, 4);
    private static readonly DateOnly October18 = new(2026, 10, 18);

    private readonly CustomWebApplicationFactory _factory = new(new FixedTimeProvider(FixedTimeProvider.SaturdayEveningInMontreal));
    private readonly IServiceScope _scope;

    public SainteCeneCorrectionServiceTests() => _scope = _factory.Services.CreateScope();

    public void Dispose()
    {
        _scope.Dispose();
        _factory.Dispose();
    }

    private SainteCeneCorrectionService Service => _scope.ServiceProvider.GetRequiredService<SainteCeneCorrectionService>();

    private async Task<int> AddMemberAsync(string token, bool baptized = true, bool active = true)
    {
        await using var db = _factory.CreateDbContext();
        var member = new Member { FirstName = "Marie", LastName = token, IsBaptized = baptized, IsActive = active, Token = token, CreatedAt = DateTime.UtcNow };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member.Id;
    }

    private async Task CheckInAsync(int memberId, DateOnly sunday, AttendanceType type)
    {
        await using var db = _factory.CreateDbContext();
        var session = await db.ServiceSessions.SingleOrDefaultAsync(s => s.Date == sunday)
            ?? db.ServiceSessions.Add(new ServiceSession { Date = sunday, Label = "Culte du dimanche" }).Entity;
        db.Attendances.Add(new Attendance { MemberId = memberId, ServiceSession = session, Type = type, CheckedInAt = DateTime.UtcNow, CheckedInBy = "scan" });
        await db.SaveChangesAsync();
    }

    private async Task<List<Attendance>> AttendancesAsync(int memberId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Attendances.Include(a => a.ServiceSession).Where(a => a.MemberId == memberId).OrderBy(a => a.Type).ToListAsync();
    }

    [Fact]
    public async Task Add_OnASundayNobodyWasCheckedIn_RecordsTheSainteCeneAndTheService_AtElevenAsACorrection()
    {
        var marie = await AddMemberAsync("m1");

        var result = await Service.AddAsync(marie, October18, "secretaire");

        Assert.True(result.IsSuccess);
        var attendances = await AttendancesAsync(marie);
        Assert.Equal([AttendanceType.Culte, AttendanceType.SainteCene], attendances.Select(a => a.Type));
        Assert.All(attendances, a =>
        {
            Assert.Equal(October18, a.ServiceSession!.Date);
            Assert.Equal("Correction (secretaire)", a.CheckedInBy);
            // 11:00 in Montréal (EDT, UTC-4).
            Assert.Equal(new DateTime(2026, 10, 18, 15, 0, 0, DateTimeKind.Utc), a.CheckedInAt);
        });
    }

    [Fact]
    public async Task Add_WhenAlreadyAtTheService_KeepsThatPresence_AndUsesTheSameSession()
    {
        var marie = await AddMemberAsync("m1");
        await CheckInAsync(marie, October4, AttendanceType.Culte);

        Assert.True((await Service.AddAsync(marie, October4, "admin")).IsSuccess);

        var attendances = await AttendancesAsync(marie);
        Assert.Equal([("scan", AttendanceType.Culte), ("Correction (admin)", AttendanceType.SainteCene)],
            attendances.Select(a => (a.CheckedInBy, a.Type)));
        Assert.Single(attendances.Select(a => a.ServiceSessionId).Distinct());
    }

    [Fact]
    public async Task Add_Twice_IsRefused_AsAlreadyRecorded()
    {
        var marie = await AddMemberAsync("m1");
        await CheckInAsync(marie, October4, AttendanceType.SainteCene);

        Assert.Equal(SainteCeneErrors.AlreadyRecorded, (await Service.AddAsync(marie, October4, "admin")).Error);
    }

    [Theory]
    [InlineData("2026-10-17", "sainte_cene.not_a_sunday")]
    [InlineData("2026-10-25", "sainte_cene.in_the_future")]
    public async Task Add_OnAWrongDate_IsRefused_AndNothingIsSaved(string date, string code)
    {
        var marie = await AddMemberAsync("m1");

        var result = await Service.AddAsync(marie, DateOnly.Parse(date), "admin");

        Assert.Equal(code, result.Error?.Code);
        Assert.Empty(await AttendancesAsync(marie));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Add_ForAMemberNotActiveAndBaptized_IsRefused(bool baptized, bool active)
    {
        var member = await AddMemberAsync("m1", baptized, active);

        Assert.Equal(SainteCeneErrors.MemberNotEligible, (await Service.AddAsync(member, October4, "admin")).Error);
        Assert.Empty(await AttendancesAsync(member));
    }

    [Fact]
    public async Task Add_ForAnUnknownMember_IsNotFound()
    {
        Assert.Equal(SainteCeneErrors.MemberNotFound, (await Service.AddAsync(999_999, October4, "admin")).Error);
    }

    [Fact]
    public async Task Remove_TakesOffTheSainteCene_ButKeepsThePresenceAtTheService()
    {
        var marie = await AddMemberAsync("m1");
        await CheckInAsync(marie, October4, AttendanceType.Culte);
        await CheckInAsync(marie, October4, AttendanceType.SainteCene);

        Assert.True((await Service.RemoveAsync(marie, October4)).IsSuccess);

        Assert.Equal([AttendanceType.Culte], (await AttendancesAsync(marie)).Select(a => a.Type));
        Assert.Equal(SainteCeneErrors.NotRecorded, (await Service.RemoveAsync(marie, October4)).Error);
    }

    [Fact]
    public async Task Month_ListsItsPastSundays_AndSuggestsTheOneTheSainteCeneWasGiven()
    {
        var (a, b, c) = (await AddMemberAsync("m1"), await AddMemberAsync("m2"), await AddMemberAsync("m3"));
        await CheckInAsync(a, new DateOnly(2026, 10, 11), AttendanceType.SainteCene);
        await CheckInAsync(b, new DateOnly(2026, 10, 11), AttendanceType.SainteCene);
        await CheckInAsync(c, October4, AttendanceType.SainteCene);

        var october = await Service.GetMonthAsync(2026, 10);

        // The 25th is still to come.
        Assert.Equal([October4, new DateOnly(2026, 10, 11), October18], october.PastSundays);
        Assert.Equal(new DateOnly(2026, 10, 11), october.Suggested);
        Assert.Equal([new DateOnly(2026, 10, 11)], await Service.GetMemberSundaysAsync(a, 2026, 10));
    }

    [Fact]
    public async Task Month_WithoutSainteCene_SuggestsItsFirstSunday_AndAFutureMonthHasNone()
    {
        Assert.Equal(new DateOnly(2026, 9, 6), (await Service.GetMonthAsync(2026, 9)).Suggested);

        var november = await Service.GetMonthAsync(2026, 11);
        Assert.Empty(november.PastSundays);
        Assert.Null(november.Suggested);
    }
}
