using DTIOneLink.Security;
using DTIOneLink.Services;
using Microsoft.Data.Sqlite;

namespace DTIOneLink.Tests;

// What the dashboards' Records Overview counts (RecordOverviewCounts), applied
// to each role's visible records (RecordScope). The real SQL conditions run
// against an in-memory SQLite table, and every assertion compares record ids.
// The hourly job itself needs SQL Server and is verified separately.
public class RecordOverviewCountsTests
{
    private static readonly DateTime Today = new(2026, 6, 15);
    private static readonly DateTime SoonLimit = Today.AddMonths(RecordRetentionReminder.ReminderMonths);

    private sealed record Row(int Id, int? Owner, string? Department, string Status, DateTime? Due);

    private const string Retention = RecordDisposalWorkflow.Retention;
    private const string Disposal = RecordDisposalWorkflow.Disposal;

    // Users: 1 CPD Admin, 2 and 3 CPD employees, 4 FAU Admin, 5 BDD employee.
    private static readonly Row[] Records =
    {
        new(1, 2, "CPD", Retention, Today.AddDays(400)),
        new(2, 2, "CPD", Retention, Today.AddDays(90)),
        new(3, 2, "CPD", Retention, Today.AddDays(-10)),
        new(4, 3, "CPD", Retention, Today),                      // ends today
        new(5, 3, "CPD", Retention, SoonLimit),                  // exactly six months
        new(6, 3, "CPD", Retention, SoonLimit.AddDays(1)),       // one day beyond
        new(7, 2, "CPD", Disposal, Today.AddDays(-30)),
        new(8, 2, "CPD", Disposal, null),                        // flagged by hand
        new(9, 2, "CPD", RecordDisposalWorkflow.DisposalRequested, Today.AddDays(-60)),
        new(10, 2, "CPD", RecordDisposalWorkflow.AwaitingNapAuthority, Today.AddDays(-60)),
        new(11, 2, "CPD", RecordDisposalWorkflow.AuthorizedForDisposal, Today.AddDays(-60)),
        new(12, 2, "CPD", RecordDisposalWorkflow.Disposed, Today.AddDays(-100)),
        new(13, 2, "CPD", RecordDisposalWorkflow.Archived, Today.AddDays(-100)),
        new(14, 5, "BDD", Retention, Today.AddDays(-5)),
        new(15, 5, null, Retention, Today.AddDays(30)),          // no division
        new(16, 1, "BDD", Retention, Today.AddDays(45)),         // the CPD Admin's own, filed under BDD
        new(17, 4, "FAU", Retention, Today.AddDays(500)),
        new(18, 2, "CPD", Retention, null),
    };

    private static int[] Ids(string condition, string role, int userId, string? department, IEnumerable<Row>? rows = null)
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using (var create = conn.CreateCommand())
        {
            create.CommandText = "CREATE TABLE Records (RecordId int, CreatedByUserId int NULL, OwningDepartment text NULL, RecordStatus text, RetentionDueDate text NULL)";
            create.ExecuteNonQuery();
        }
        foreach (var row in rows ?? Records)
        {
            using var insert = conn.CreateCommand();
            insert.CommandText = "INSERT INTO Records VALUES ($id, $owner, $department, $status, $due)";
            insert.Parameters.AddWithValue("$id", row.Id);
            insert.Parameters.AddWithValue("$owner", (object?)row.Owner ?? DBNull.Value);
            insert.Parameters.AddWithValue("$department", (object?)row.Department ?? DBNull.Value);
            insert.Parameters.AddWithValue("$status", row.Status);
            insert.Parameters.AddWithValue("$due", (object?)row.Due?.ToString("yyyy-MM-dd") ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }

        using var query = conn.CreateCommand();
        var visible = RecordScope.VisibilityClause(
            RolePermissions.Has(role, Permissions.ApproveRecords),
            RolePermissions.Has(role, Permissions.ManageRecords));
        query.CommandText = $"SELECT r.RecordId FROM Records r WHERE {visible} AND {condition} ORDER BY r.RecordId";
        query.Parameters.AddWithValue("@UserId", userId);
        query.Parameters.AddWithValue("@Department", (object?)department ?? DBNull.Value);
        if (condition.Contains("@Today")) query.Parameters.AddWithValue("@Today", Today.ToString("yyyy-MM-dd"));
        if (condition.Contains("@SoonLimit")) query.Parameters.AddWithValue("@SoonLimit", SoonLimit.ToString("yyyy-MM-dd"));

        var ids = new List<int>();
        using var reader = query.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetInt32(0));
        return ids.ToArray();
    }

    private static (int[] Total, int[] DueSoon, int[] Review) Overview(string role, int userId, string? department, IEnumerable<Row>? rows = null) =>
        (Ids(RecordOverviewCounts.TotalCondition, role, userId, department, rows),
         Ids(RecordOverviewCounts.DueSoonCondition, role, userId, department, rows),
         Ids(RecordOverviewCounts.NeedsReviewCondition, role, userId, department, rows));

    [Fact]
    public void SuperAdmin_CountsOfficeWide_IncludingNoDivision()
    {
        var (total, soon, review) = Overview("SuperAdmin", 99, "OPD");

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 14, 15, 16, 17, 18 }, total);
        Assert.Equal(new[] { 2, 5, 15, 16 }, soon);
        Assert.Equal(new[] { 3, 4, 7, 8, 14 }, review);
    }

    [Fact]
    public void Admin_CountsOwnDivision_PlusOwnRecords_Only()
    {
        var (total, soon, review) = Overview("Admin", 1, "CPD");

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 16, 18 }, total);
        Assert.Equal(new[] { 2, 5, 16 }, soon);
        Assert.Equal(new[] { 3, 4, 7, 8 }, review);

        var fau = Overview("Admin", 4, "FAU");
        Assert.Equal(new[] { 17 }, fau.Total);
        Assert.Empty(fau.DueSoon);
        Assert.Empty(fau.Review);
    }

    [Fact]
    public void Employee_CountsOnlyRecordsTheyLogged()
    {
        var (total, soon, review) = Overview("Employee", 2, "CPD");

        Assert.Equal(new[] { 1, 2, 3, 7, 8, 9, 10, 11, 18 }, total);
        Assert.Equal(new[] { 2 }, soon);
        Assert.Equal(new[] { 3, 7, 8 }, review);
    }

    // Exactly what the hourly job does: Retention -> Disposal for every record
    // ending within the window (already ended included).
    [Fact]
    public void TheRetentionJobsStatusChange_ChangesNoNumber()
    {
        var afterJob = Records.Select(r =>
            r.Status == Retention && r.Due != null && r.Due <= SoonLimit ? r with { Status = Disposal } : r).ToArray();
        Assert.Equal(7, Records.Zip(afterJob).Count(pair => pair.First.Status != pair.Second.Status));

        foreach (var (role, user, department) in new[] { ("SuperAdmin", 99, "OPD"), ("Admin", 1, "CPD"), ("Admin", 4, "FAU"), ("Employee", 2, "CPD"), ("Employee", 3, "CPD") })
        {
            var before = Overview(role, user, department);
            var after = Overview(role, user, department, afterJob);
            Assert.Equal(before.Total, after.Total);
            Assert.Equal(before.DueSoon, after.DueSoon);
            Assert.Equal(before.Review, after.Review);
        }
    }

    [Theory]
    // status, days from today (null = no due date), in total, due soon, needs review
    [InlineData("Retention", 0, true, false, true)]
    [InlineData("Retention", 1, true, true, false)]
    [InlineData("Disposal", -1, true, false, true)]
    [InlineData("Disposal", 30, true, true, false)]
    [InlineData("Disposal", null, true, false, true)]
    [InlineData("Retention", null, true, false, false)]
    // Flagged by hand long before it ends: still active, not yet counted for review.
    [InlineData("Disposal", 700, true, false, false)]
    [InlineData("Disposal Requested", -1, true, false, false)]
    [InlineData("Disposal Requested", 30, true, false, false)]
    [InlineData("Awaiting NAP Authority", -1, true, false, false)]
    [InlineData("Authorized for Disposal", -1, true, false, false)]
    [InlineData("Disposed", -1, false, false, false)]
    [InlineData("Disposed", null, false, false, false)]
    [InlineData("Archived", -1, false, false, false)]
    [InlineData("Archived", 30, false, false, false)]
    [InlineData("Some Unknown Status", -1, false, false, false)]
    public void EachState_IsCountedAsDefined(string status, int? days, bool total, bool soon, bool review)
    {
        var rows = new[] { new Row(1, 2, "CPD", status, days is int d ? Today.AddDays(d) : null) };
        var result = Overview("SuperAdmin", 99, "OPD", rows);

        Assert.Equal(total, result.Total.Length == 1);
        Assert.Equal(soon, result.DueSoon.Length == 1);
        Assert.Equal(review, result.Review.Length == 1);
    }

    // A new workflow status must be given a place deliberately.
    [Fact]
    public void ActiveStatuses_AreEveryWorkflowStatusExceptDisposedAndArchived()
    {
        Assert.Equal(
            RecordDisposalWorkflow.AllStatuses.Except(new[] { RecordDisposalWorkflow.Disposed, RecordDisposalWorkflow.Archived }),
            RecordOverviewCounts.ActiveStatuses);
        Assert.All(RecordOverviewCounts.NotYetRequestedStatuses, s => Assert.Contains(s, RecordOverviewCounts.ActiveStatuses));
    }
}
