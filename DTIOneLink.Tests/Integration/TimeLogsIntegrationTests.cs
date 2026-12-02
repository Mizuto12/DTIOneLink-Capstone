using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DTIOneLink.Tests.Integration;

// Real-HTTP, real-EF-database coverage for TimeLogsController - this one
// never touches raw ADO.NET, so unlike the UserManagement tests, this can
// exercise a genuine end-to-end success path, not just "the guard fired
// before the database".
public class TimeLogsIntegrationTests : IDisposable
{
    private readonly CustomWebApplicationFactory _factory = new();
    private readonly HttpClient _client;

    public TimeLogsIntegrationTests()
    {
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private async Task<int> SeedUserAndLogInAsync(string username)
    {
        int userId;
        using (var db = _factory.CreateDbContext())
        {
            var user = IntegrationTestHelpers.NewActiveUser("Employee", "Business Development Division", username: username);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            userId = user.Id;
        }

        var getResponse = await _client.GetAsync("/Account/Login");
        var token = await IntegrationTestHelpers.ExtractAntiforgeryTokenAsync(getResponse);
        var loginResponse = await _client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = username,
            ["Password"] = "Correct-Horse-1",
            ["__RequestVerificationToken"] = token,
        }));
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        return userId;
    }

    [Fact]
    public async Task TimeLogs_NewlySignedInUser_ShowsTheSignInItJustCreated()
    {
        // AccountController.SignIn() writes a TimeLog row with no
        // TimeOutUtc for every successful login - this proves that row
        // really lands in the database and really shows up on the page.
        await SeedUserAndLogInAsync("alice@dti.gov.ph");

        var page = await _client.GetAsync("/TimeLogs");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var body = await page.Content.ReadAsStringAsync();
        Assert.Contains("Still signed in", body);
        Assert.DoesNotContain("No time logs yet.", body);
    }

    [Fact]
    public async Task TimeLogs_OnlyShowsTheCallersOwnLogs_NeverAnotherUsers()
    {
        await SeedUserAndLogInAsync("alice@dti.gov.ph");

        // Bob's log gets a deliberately distinctive, unmistakable date far
        // from "today" - if it ever leaked into Alice's page, this date
        // string would be the tell.
        var bobsDistinctiveDate = new DateTime(2020, 1, 15, 3, 0, 0, DateTimeKind.Utc);
        using (var db = _factory.CreateDbContext())
        {
            db.Users.Add(IntegrationTestHelpers.NewActiveUser("Employee", "Business Development Division", username: "bob@dti.gov.ph"));
            await db.SaveChangesAsync();
            var bob = db.Users.First(u => u.Username == "bob@dti.gov.ph");
            db.TimeLogs.Add(new DTIOneLink.Models.TimeLog { UserId = bob.Id, TimeInUtc = bobsDistinctiveDate, TimeOutUtc = bobsDistinctiveDate.AddHours(8) });
            await db.SaveChangesAsync();
        }

        var page = await _client.GetAsync("/TimeLogs");
        var body = await page.Content.ReadAsStringAsync();

        // Confirm Bob's row genuinely exists (so a false pass can't be
        // explained by the seed silently failing), then confirm it's
        // nowhere on Alice's page.
        using (var db = _factory.CreateDbContext())
        {
            Assert.Contains(db.TimeLogs, t => t.TimeInUtc == bobsDistinctiveDate);
        }
        Assert.DoesNotContain("Jan 15, 2020", body);
    }

    [Fact]
    public async Task TimeLogs_NoLogsYet_ShowsTheEmptyState()
    {
        // A user who hasn't signed in via AccountController.SignIn at all
        // (can't happen through the real login flow, but TimeLogsController
        // itself must still handle zero rows cleanly) - verified by reading
        // the page immediately after seeding a user directly into the DB
        // and signing in through a stub session instead of full login.
        await SeedUserAndLogInAsync("carol@dti.gov.ph");

        using (var db = _factory.CreateDbContext())
        {
            // Remove the TimeLog row that the real login just created, to
            // reach the genuinely-empty case.
            var logs = db.TimeLogs.ToList();
            db.TimeLogs.RemoveRange(logs);
            await db.SaveChangesAsync();
        }

        var page = await _client.GetAsync("/TimeLogs");
        var body = await page.Content.ReadAsStringAsync();

        Assert.Contains("No time logs yet.", body);
    }

    // ---------- P35: summary, filters, views ----------

    private async Task<int> AddSessionsAsync(int userId, params (DateTime In, DateTime? Out)[] sessions)
    {
        using var db = _factory.CreateDbContext();
        foreach (var (timeIn, timeOut) in sessions)
        {
            db.TimeLogs.Add(new DTIOneLink.Models.TimeLog { UserId = userId, TimeInUtc = timeIn, TimeOutUtc = timeOut });
        }
        await db.SaveChangesAsync();
        return sessions.Length;
    }

    [Fact]
    public async Task TimeLogs_Summary_CountsOnlyTheCallersOwnSessionsAndDays()
    {
        var aliceId = await SeedUserAndLogInAsync("alice@dti.gov.ph"); // the login made 1 open session, today
        await AddSessionsAsync(aliceId,
            (new DateTime(2025, 3, 3, 0, 0, 0, DateTimeKind.Utc), new DateTime(2025, 3, 3, 8, 0, 0, DateTimeKind.Utc)),
            (new DateTime(2025, 3, 3, 9, 0, 0, DateTimeKind.Utc), new DateTime(2025, 3, 3, 9, 30, 0, DateTimeKind.Utc)));
        using (var db = _factory.CreateDbContext())
        {
            db.Users.Add(IntegrationTestHelpers.NewActiveUser("Employee", "Business Development Division", username: "bob@dti.gov.ph"));
            await db.SaveChangesAsync();
            var bob = db.Users.First(u => u.Username == "bob@dti.gov.ph");
            await AddSessionsAsync(bob.Id, (new DateTime(2024, 5, 5, 1, 0, 0, DateTimeKind.Utc), new DateTime(2024, 5, 5, 2, 0, 0, DateTimeKind.Utc)));
        }

        var body = await (await _client.GetAsync("/TimeLogs")).Content.ReadAsStringAsync();

        // 3 sessions on 2 days (Mar 3, 2025 holds two; today holds the login).
        Assert.Matches(@"<dt>Sessions</dt>\s*<dd>3</dd>", body);
        Assert.Matches(@"<dt>Days with sign-ins</dt>\s*<dd>2</dd>", body);
        Assert.DoesNotContain("May 5, 2024", body);
    }

    [Fact]
    public async Task TimeLogs_FromAfterTo_ExplainsAndListsNothing()
    {
        await SeedUserAndLogInAsync("alice@dti.gov.ph");

        var body = await (await _client.GetAsync("/TimeLogs?from=2026-11-15&to=2026-11-05")).Content.ReadAsStringAsync();

        Assert.Contains("The From date is after the To date", body);
        Assert.Contains("No time logs in this date range.", body);
        Assert.DoesNotContain("Still signed in", body);
    }

    [Fact]
    public async Task TimeLogs_UnreadableDate_SaysItWasNotUsed_AndStillShowsTheSessions()
    {
        await SeedUserAndLogInAsync("alice@dti.gov.ph");

        var body = await (await _client.GetAsync("/TimeLogs?from=not-a-date")).Content.ReadAsStringAsync();

        Assert.Contains("so it was not used", body);
        Assert.Contains("Still signed in", body);
    }

    [Fact]
    public async Task TimeLogs_ClearLink_DropsTheRange_ButKeepsTheView()
    {
        await SeedUserAndLogInAsync("alice@dti.gov.ph");

        var body = await (await _client.GetAsync("/TimeLogs?from=2020-01-01&to=2020-01-31&view=daily")).Content.ReadAsStringAsync();

        Assert.Contains("href=\"/TimeLogs?view=daily\">Clear the filter", body);
    }

    [Fact]
    public async Task TimeLogs_DailyView_ShowsTheSummaryTableInsteadOfTheSessionList()
    {
        await SeedUserAndLogInAsync("alice@dti.gov.ph");

        var daily = await (await _client.GetAsync("/TimeLogs?view=daily")).Content.ReadAsStringAsync();
        var sessions = await (await _client.GetAsync("/TimeLogs")).Content.ReadAsStringAsync();

        Assert.Contains("id=\"daily-summary\"", daily);
        Assert.DoesNotContain("data-session-id", daily);
        Assert.Contains("data-session-id", sessions);
        Assert.DoesNotContain("id=\"daily-summary\"", sessions);
    }

    [Fact]
    public async Task TimeLogs_PageBeyondTheEnd_ShowsTheLastPage_AndPagesAreWholeDays()
    {
        var aliceId = await SeedUserAndLogInAsync("alice@dti.gov.ph");
        // 10 more days of two sessions each: 11 days in all (with today), 7 to a page.
        var sessions = Enumerable.Range(1, 10).SelectMany(d => new[]
        {
            (new DateTime(2025, 1, 1, 1, 0, 0, DateTimeKind.Utc).AddDays(d), (DateTime?)new DateTime(2025, 1, 1, 2, 0, 0, DateTimeKind.Utc).AddDays(d)),
            (new DateTime(2025, 1, 1, 3, 0, 0, DateTimeKind.Utc).AddDays(d), (DateTime?)new DateTime(2025, 1, 1, 4, 0, 0, DateTimeKind.Utc).AddDays(d)),
        }).ToArray();
        await AddSessionsAsync(aliceId, sessions);

        var last = await (await _client.GetAsync("/TimeLogs?page=99")).Content.ReadAsStringAsync();
        var first = await (await _client.GetAsync("/TimeLogs")).Content.ReadAsStringAsync();

        Assert.Contains("Days 8–11 of 11", last);
        Assert.Contains("Days 1–7 of 11", first);
        // Every day heading belongs to one page only.
        var firstDays = Regex.Matches(first, "class=\"tl1-day__date\">([^<]+)<").Select(m => m.Groups[1].Value).ToList();
        var lastDays = Regex.Matches(last, "class=\"tl1-day__date\">([^<]+)<").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(7, firstDays.Count);
        Assert.Equal(4, lastDays.Count);
        Assert.Empty(firstDays.Intersect(lastDays));
    }
}
