using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using ChurchAttendance.Application.Abstractions;
using ChurchAttendance.Application.CheckIn;
using ChurchAttendance.Features.Reports;
using ChurchAttendance.SharedKernel;
using ChurchAttendance.Startup;
using ChurchAttendance.Tests.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ChurchAttendance.Tests.Components;

// Admin and Secrétariat correct the yearly Sainte Cène report by clicking a month's cell, on a
// clock frozen on Saturday 24 October 2026 (October's Sundays 4, 11 and 18 have passed).
public sealed class SainteCeneReportComponentTests : IDisposable
{
    private readonly CustomWebApplicationFactory _factory = new(new FixedTimeProvider(FixedTimeProvider.SaturdayEveningInMontreal));
    private readonly IServiceScope _scope;
    private readonly BunitContext _bunit = new();
    private readonly BunitAuthorizationContext _auth;

    public SainteCeneReportComponentTests()
    {
        _scope = _factory.Services.CreateScope();
        var services = _scope.ServiceProvider;
        _bunit.Services.AddSingleton(services.GetRequiredService<IAppDbContextFactory>());
        _bunit.Services.AddSingleton(services.GetRequiredService<ChurchClock>());
        _bunit.Services.AddSingleton(services.GetRequiredService<SainteCeneCorrectionService>());
        _auth = _bunit.AddAuthorization();
        _auth.SetAuthorized("secretaire");
        _auth.SetPolicies(AuthorizationPolicies.RecordSainteCene);
        // Last: it builds the renderer, after which no service can be added.
        _bunit.SetRendererInfo(new RendererInfo("Server", isInteractive: true));
    }

    public void Dispose()
    {
        _bunit.Dispose();
        _scope.Dispose();
        _factory.Dispose();
    }

    private async Task<int> SeedAsync(params DateOnly[] sainteCene)
    {
        await using var db = _factory.CreateDbContext();
        var marie = new Member { FirstName = "Marie Gezena", LastName = "Jean", IsBaptized = true, Token = "t-marie", CreatedAt = DateTime.UtcNow };
        db.Members.Add(marie);
        // Others took it on Sunday 11 October: the Sunday to suggest for October.
        var other = new Member { FirstName = "Ruth", LastName = "Désir", IsBaptized = true, Token = "t-ruth", CreatedAt = DateTime.UtcNow };
        db.Members.Add(other);
        var sessions = new Dictionary<DateOnly, ServiceSession>();
        ServiceSession Session(DateOnly d) => sessions.TryGetValue(d, out var s) ? s : sessions[d] = new ServiceSession { Date = d, Label = "Culte du dimanche" };
        db.Attendances.Add(new Attendance { Member = other, ServiceSession = Session(new DateOnly(2026, 10, 11)), Type = AttendanceType.SainteCene, CheckedInAt = DateTime.UtcNow });
        foreach (var date in sainteCene)
        {
            db.Attendances.Add(new Attendance { Member = marie, ServiceSession = Session(date), Type = AttendanceType.SainteCene, CheckedInAt = DateTime.UtcNow });
        }
        await db.SaveChangesAsync();
        return marie.Id;
    }

    private async Task<IRenderedComponent<SainteCeneReport>> RenderAsync()
    {
        var page = _bunit.Render<SainteCeneReport>();
        await page.WaitForAssertionAsync(() => Assert.Empty(page.FindAll("em:contains('Chargement')")));
        return page;
    }

    private static IElement MarieRow(IRenderedComponent<SainteCeneReport> page) =>
        page.FindAll("tbody tr").Single(r => r.QuerySelector("td")!.TextContent == "Marie Gezena Jean");

    private static IElement Cell(IRenderedComponent<SainteCeneReport> page, int month) =>
        MarieRow(page).QuerySelectorAll("td")[month];

    private static string Total(IRenderedComponent<SainteCeneReport> page) =>
        MarieRow(page).QuerySelectorAll("td")[^1].TextContent;

    private async Task<List<(DateOnly Date, AttendanceType Type, string? By)>> MarieAttendancesAsync(int marie)
    {
        await using var db = _factory.CreateDbContext();
        return (await db.Attendances.Where(a => a.MemberId == marie).Include(a => a.ServiceSession).ToListAsync())
            .Select(a => (a.ServiceSession!.Date, a.Type, a.CheckedInBy)).OrderBy(a => a.Type).ToList();
    }

    [Fact]
    public async Task EmptyCell_AddsTheSainteCene_OnTheSundayItWasGiven()
    {
        var marie = await SeedAsync();
        var page = await RenderAsync();

        await Cell(page, 10).QuerySelector("button")!.ClickAsync(new MouseEventArgs());

        await page.WaitForAssertionAsync(() => Assert.Contains("Ajouter la Sainte Cène", page.Find(".modal-title").TextContent));
        Assert.Contains("octobre 2026", page.Find(".modal-body").TextContent);
        Assert.Equal(["dimanche 4 octobre 2026", "dimanche 11 octobre 2026", "dimanche 18 octobre 2026"],
            page.FindAll("#sunday option").Select(o => o.TextContent));
        Assert.Equal("2026-10-11", page.Find("#sunday").GetAttribute("value"));

        await page.Find(".modal-footer .btn-primary").ClickAsync(new MouseEventArgs());

        await page.WaitForAssertionAsync(() => Assert.Empty(page.FindAll(".modal-content")));
        Assert.Equal("✓", Cell(page, 10).TextContent.Trim());
        Assert.Equal("1", Total(page));
        var sunday = new DateOnly(2026, 10, 11);
        Assert.Equal([(sunday, AttendanceType.Culte, "Correction (secretaire)"), (sunday, AttendanceType.SainteCene, "Correction (secretaire)")],
            await MarieAttendancesAsync(marie));
    }

    [Fact]
    public async Task AnotherSundayCanBeChosen()
    {
        var marie = await SeedAsync();
        var page = await RenderAsync();
        await Cell(page, 10).QuerySelector("button")!.ClickAsync(new MouseEventArgs());
        await page.WaitForAssertionAsync(() => Assert.NotEmpty(page.FindAll("#sunday")));

        await page.Find("#sunday").ChangeAsync("2026-10-18");
        await page.Find(".modal-footer .btn-primary").ClickAsync(new MouseEventArgs());

        await page.WaitForAssertionAsync(() => Assert.Empty(page.FindAll(".modal-content")));
        Assert.Contains((new DateOnly(2026, 10, 18), AttendanceType.SainteCene, "Correction (secretaire)"), await MarieAttendancesAsync(marie));
    }

    [Fact]
    public async Task Tick_RemovesThatSainteCene()
    {
        var marie = await SeedAsync(new DateOnly(2026, 3, 1), new DateOnly(2026, 10, 4));
        var page = await RenderAsync();
        Assert.Equal("2", Total(page));

        await Cell(page, 10).QuerySelector("button")!.ClickAsync(new MouseEventArgs());

        await page.WaitForAssertionAsync(() => Assert.Contains("Retirer la Sainte Cène", page.Find(".modal-title").TextContent));
        Assert.Contains("dimanche 4 octobre 2026", page.Find(".modal-body").TextContent);
        await page.Find(".modal-footer .btn-danger").ClickAsync(new MouseEventArgs());

        await page.WaitForAssertionAsync(() => Assert.Empty(page.FindAll(".modal-content")));
        Assert.Equal("", Cell(page, 10).TextContent.Trim());
        Assert.Equal("1", Total(page));
        Assert.Equal([(new DateOnly(2026, 3, 1), AttendanceType.SainteCene, null)], await MarieAttendancesAsync(marie));
    }

    [Fact]
    public async Task MonthsStillToCome_CannotBeCorrected()
    {
        await SeedAsync();
        var page = await RenderAsync();

        Assert.NotNull(Cell(page, 10).QuerySelector("button"));
        Assert.Null(Cell(page, 11).QuerySelector("button"));
        Assert.Null(Cell(page, 12).QuerySelector("button"));
    }

    [Fact]
    public async Task WithoutTheRole_TheReportIsReadOnly()
    {
        await SeedAsync(new DateOnly(2026, 10, 4));
        _auth.SetPolicies();
        var page = await RenderAsync();

        Assert.Empty(page.FindAll("button.sc-cell"));
        Assert.Equal("✓", Cell(page, 10).TextContent.Trim());
    }

    [Fact]
    public async Task RoleWithdrawnWhileTheWindowIsOpen_IsRefused_AndNothingIsSaved()
    {
        var marie = await SeedAsync();
        var page = await RenderAsync();
        await Cell(page, 10).QuerySelector("button")!.ClickAsync(new MouseEventArgs());
        await page.WaitForAssertionAsync(() => Assert.NotEmpty(page.FindAll(".modal-content")));

        _auth.SetPolicies();
        await page.Find(".modal-footer .btn-primary").ClickAsync(new MouseEventArgs());

        await page.WaitForAssertionAsync(() => Assert.Contains("Accès refusé", page.Find(".modal-body").TextContent));
        Assert.Empty(await MarieAttendancesAsync(marie));
    }
}
