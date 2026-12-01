using DTIOneLink.Security;
using DTIOneLink.Services;
using Microsoft.Data.Sqlite;

namespace DTIOneLink.Tests;

// Office policy (2026-12-01): an Admin's Records view is limited to their
// division (plus records they logged); SuperAdmin stays office-wide;
// Employees see only their own. RecordsController and Reports use raw SQL, so
// these run the real SQL condition against an in-memory SQLite table.
public class RecordScopeTests
{
    // 1 CPD logged by the Admin (user 1)   2 CPD logged by a colleague
    // 3 BDD logged by a BDD user           4 no division recorded
    // 5 empty division                     6 FAU logged by user 4
    // 7 BDD logged by the Admin (before a division change)
    // 8 CPD with no recorded creator
    private static int[] Visible(string role, int userId, string? department)
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using (var setup = conn.CreateCommand())
        {
            setup.CommandText = @"
CREATE TABLE Records (RecordId int, CreatedByUserId int NULL, OwningDepartment text NULL);
INSERT INTO Records VALUES (1,1,'CPD'),(2,2,'CPD'),(3,5,'BDD'),(4,5,NULL),(5,5,''),(6,4,'FAU'),(7,1,'BDD'),(8,NULL,'CPD');";
            setup.ExecuteNonQuery();
        }

        using var query = conn.CreateCommand();
        query.CommandText = "SELECT r.RecordId FROM Records r WHERE " + RecordScope.VisibilityClause(
            RolePermissions.Has(role, Permissions.ApproveRecords),
            RolePermissions.Has(role, Permissions.ManageRecords)) + " ORDER BY r.RecordId";
        query.Parameters.AddWithValue("@UserId", userId);
        query.Parameters.AddWithValue("@Department", (object?)department ?? DBNull.Value);

        var ids = new List<int>();
        using var reader = query.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetInt32(0));
        return ids.ToArray();
    }

    [Fact]
    public void Admin_SeesOwnDivisionAndOwnRecords_Only()
    {
        Assert.Equal(new[] { 1, 2, 7, 8 }, Visible("Admin", 1, "CPD"));
    }

    [Fact]
    public void AdminOfAnotherDivision_DoesNotSeeCpdRecords()
    {
        Assert.Equal(new[] { 6 }, Visible("Admin", 4, "FAU"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AdminWithoutADivision_SeesOnlyOwnRecords(string? department)
    {
        Assert.Equal(new[] { 1, 7 }, Visible("Admin", 1, department));
    }

    [Fact]
    public void SuperAdmin_SeesEveryRecord()
    {
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Visible("SuperAdmin", 99, "OPD"));
    }

    [Fact]
    public void Employee_SeesOnlyRecordsTheyLogged()
    {
        Assert.Equal(new[] { 2 }, Visible("Employee", 2, "CPD"));
    }

    [Theory]
    [InlineData(true, "CPD", "CPD", true)]
    [InlineData(true, " cpd ", "CPD", true)]
    [InlineData(true, "CPD", "BDD", false)]
    [InlineData(true, "CPD", null, false)]
    [InlineData(true, null, null, false)]
    [InlineData(true, "", "", false)]
    [InlineData(false, "CPD", "CPD", false)]
    public void ManagerOverride_AppliesOnlyInsideTheManagersDivision(bool canManage, string? mine, string? records, bool expected)
    {
        Assert.Equal(expected, RecordScope.ManagesDivisionOf(canManage, mine, records));
    }

    [Fact]
    public void WriteAccess_OtherDivision_IsCreatorOnly_EvenForAnAdmin()
    {
        var managesBdd = RecordScope.ManagesDivisionOf(true, "CPD", "BDD");

        Assert.False(RecordAttachmentAccess.CanManage(5, 1, managesBdd));
        Assert.True(RecordAttachmentAccess.CanManage(1, 1, managesBdd));
        Assert.True(RecordAttachmentAccess.CanManage(2, 1, RecordScope.ManagesDivisionOf(true, "CPD", "CPD")));
    }
}
