using DTIOneLink.Controllers;
using DTIOneLink.Models;
using DTIOneLink.Services;
using DTIOneLink.Services.Email;
using DTIOneLink.Tests.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace DTIOneLink.Tests;

// Regression tests for the privilege-escalation fix: Create() must refuse to
// grant Admin/SuperAdmin to anyone unless the caller is already a
// SuperAdmin. Before the fix, any Admin could post Role=SuperAdmin and
// create an office-wide account for themselves (see ChangeStanding, which
// already had the equivalent guard that Create was missing).
public class UserManagementControllerTests
{
    // Deliberately unreachable: proves the guard rejects the request before
    // ever touching the database. If the guard regressed and let the call
    // through, the test would fail with a connection error instead of the
    // expected redirect+message, not pass by accident.
    private const string UnreachableConnectionString =
        "Server=127.0.0.1,1;Database=unreachable;Connect Timeout=1;TrustServerCertificate=True;";

    private static UserManagementController BuildController(string? callerRole, string? callerDepartment = null, int? callerId = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = UnreachableConnectionString
            })
            .Build();

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set<ISessionFeature>(new FakeSessionFeature());
        if (callerRole != null)
        {
            httpContext.Session.SetString("UserRole", callerRole);
        }
        if (callerDepartment != null)
        {
            httpContext.Session.SetString("UserDepartment", callerDepartment);
        }
        if (callerId != null)
        {
            httpContext.Session.SetInt32("UserId", callerId.Value);
        }

        // Never actually invoked — every test here is rejected by a
        // before-the-database guard, the same reason UnreachableConnectionString
        // is safe above.
        var codes = new OneTimeCodeService(InMemoryDbContextFactory.Create(), new OneTimeCodeHasher(),
            new OtpEmailQueue(), NullLogger<OneTimeCodeService>.Instance);

        var controller = new UserManagementController(new DatabaseHelper(config), codes, NullLogger<UserManagementController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(httpContext, new FakeTempDataProvider()),
        };
        return controller;
    }

    private static UserItem ValidNewUser(string role) => new()
    {
        FullName = "Test User",
        Email = "test.user@dti.gov.ph",
        Department = UserManagementController.Divisions[0],
        Role = role,
    };

    [Theory]
    [InlineData("Admin")]
    [InlineData("admin")] // case-insensitive caller-role check
    [InlineData("Employee")]
    [InlineData(null)] // no session role at all
    public async Task Create_NonSuperAdminRequestingSuperAdmin_IsRejectedBeforeTouchingTheDatabase(string? callerRole)
    {
        var controller = BuildController(callerRole);

        var result = await controller.Create(ValidNewUser("SuperAdmin"));

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("Only the OPD can create Admin or SuperAdmin accounts.", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task Create_AdminRequestingAdminRole_IsAlsoRejected()
    {
        // The bug wasn't SuperAdmin-only: an Admin could also just as easily
        // have granted *another* Admin account they didn't own.
        var controller = BuildController("Admin");

        var result = await controller.Create(ValidNewUser("Admin"));

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("Only the OPD can create Admin or SuperAdmin accounts.", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task Create_AdminRequestingEmployeeRole_PassesTheGuard()
    {
        // Admins creating plain Employee accounts is the one case that must
        // keep working - this is the controller's everyday job. Department
        // must match the new employee's (Admins only add within their own
        // division - see the division guard added alongside this test).
        var controller = BuildController("Admin", UserManagementController.Divisions[0]);

        // No real DB is reachable, so a successful pass through the guard
        // shows up as a DB connection failure, not as the "Only the OPD..."
        // rejection - i.e. the method got past authorization and started
        // doing real work.
        await Assert.ThrowsAsync<SqlException>(() => controller.Create(ValidNewUser("Employee")));
        Assert.False(controller.TempData.ContainsKey("ErrorMessage")
            && Equals(controller.TempData["ErrorMessage"], "Only the OPD can create Admin or SuperAdmin accounts."));
    }

    [Fact]
    public async Task Create_SuperAdminRequestingSuperAdminRole_PassesTheGuard()
    {
        var controller = BuildController("SuperAdmin");

        await Assert.ThrowsAsync<SqlException>(() => controller.Create(ValidNewUser("SuperAdmin")));
    }

    [Fact]
    public async Task Create_AdminRequestingDifferentDivision_IsRejectedBeforeTouchingTheDatabase()
    {
        // An Admin only manages their own division - posting any other
        // division's name (even for a plain Employee) must be refused, not
        // silently honored.
        var controller = BuildController("Admin", UserManagementController.Divisions[0]);
        var newUser = ValidNewUser("Employee");
        newUser.Department = UserManagementController.Divisions[1];

        var result = await controller.Create(newUser);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("You can only add employees to your own division.", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task Create_SuperAdminRequestingAnyDivision_PassesTheGuard()
    {
        // SuperAdmin (the OPD) is office-wide and must not be restricted to
        // one division the way a plain Admin is.
        var controller = BuildController("SuperAdmin", UserManagementController.Divisions[0]);
        var newUser = ValidNewUser("Employee");
        newUser.Department = UserManagementController.Divisions[1];

        await Assert.ThrowsAsync<SqlException>(() => controller.Create(newUser));
    }

    // Validation-audit coverage (2026-10-30): FullName previously only
    // required [Required] + non-empty-after-whitespace-collapse, so a value
    // like "..." or "---" passed every check (panelist revision U1).
    [Theory]
    [InlineData("...")]
    [InlineData("---")]
    [InlineData("   .   ")]
    [InlineData("!!!")]
    public async Task Create_FullNameIsSymbolsOnly_IsRejectedBeforeTouchingTheDatabase(string fullName)
    {
        var controller = BuildController("SuperAdmin");
        var newUser = ValidNewUser("Employee");
        newUser.FullName = fullName;

        var result = await controller.Create(newUser);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("Full name can't be made up of only symbols or punctuation.", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task Create_FullNameHasARealLetter_PassesTheGuard()
    {
        var controller = BuildController("SuperAdmin");
        var newUser = ValidNewUser("Employee");
        newUser.FullName = "A."; // minimal real content (initial + period) must still work

        await Assert.ThrowsAsync<SqlException>(() => controller.Create(newUser));
    }

    // Validation-audit coverage (2026-10-30): the Create form's own JS
    // forces/disables Division to OPD once Role=SuperAdmin is picked, but
    // nothing previously re-checked that server-side — a direct POST could
    // create a SuperAdmin account in a non-OPD division.
    [Fact]
    public async Task Create_SuperAdminRoleWithNonOpdDivision_IsRejectedBeforeTouchingTheDatabase()
    {
        var controller = BuildController("SuperAdmin");
        var newUser = ValidNewUser("SuperAdmin");
        newUser.Department = UserManagementController.Divisions[1]; // not OPD

        var result = await controller.Create(newUser);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("A Super Admin account must belong to the Office of the Provincial Director.", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task Create_SuperAdminRoleWithOpdDivision_PassesTheGuard()
    {
        var controller = BuildController("SuperAdmin");
        var newUser = ValidNewUser("SuperAdmin");
        newUser.Department = UserManagementController.Divisions[0]; // OPD

        await Assert.ThrowsAsync<SqlException>(() => controller.Create(newUser));
    }

    // Same OPD-division invariant, re-checked on ChangeStanding (promoting
    // an existing account to SuperAdmin), not just Create.
    [Fact]
    public async Task ChangeStanding_SuperAdminRoleWithNonOpdDivision_IsRejectedBeforeTouchingTheDatabase()
    {
        var controller = BuildController("SuperAdmin");

        var result = await controller.ChangeStanding(1, "SuperAdmin", UserManagementController.Divisions[1]);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("A Super Admin account must belong to the Office of the Provincial Director.", controller.TempData["DirectoryError"]);
    }

    [Fact]
    public async Task ChangeStanding_SuperAdminRoleWithOpdDivision_PassesTheGuard()
    {
        var controller = BuildController("SuperAdmin");

        await Assert.ThrowsAsync<SqlException>(() => controller.ChangeStanding(1, "SuperAdmin", UserManagementController.Divisions[0]));
    }

    // ── P14.3 (2026-11-28) ──────────────────────────────────────────────
    // Investigated a reported "ChangeStanding returns HTTP 200 but the
    // division change doesn't persist" defect. Root cause, confirmed live
    // against the real database (not just these unit tests): there was no
    // persistence bug. The specific QA account used for manual testing
    // still had open task assignments, so CountOpenWorkAsync correctly
    // blocked the change (same rule as SetActive) and ChangeStanding
    // redirected with TempData["DirectoryError"] set — a 302, then a 200
    // once the browser followed the redirect, which is why it *looked*
    // like a silent failure. A live test against a clean synthetic account
    // (no open work) changed role AND department in both directions and
    // every change persisted correctly in dbo.Users. These tests lock in
    // the three guards that make that distinction possible, so a future
    // regression here reads as "guard rejected it" rather than "mystery
    // 200 that doesn't save."
    [Theory]
    [InlineData("Admin")]
    [InlineData("Employee")]
    [InlineData(null)] // no session role at all
    public async Task ChangeStanding_CallerIsNotSuperAdmin_Returns403BeforeTouchingTheDatabase(string? callerRole)
    {
        var controller = BuildController(callerRole);

        var result = await controller.ChangeStanding(1, "Employee", UserManagementController.Divisions[0]);

        var status = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, status.StatusCode);
    }

    [Fact]
    public async Task ChangeStanding_InvalidDivisionValue_IsRejectedBeforeTouchingTheDatabase()
    {
        var controller = BuildController("SuperAdmin");

        var result = await controller.ChangeStanding(1, "Employee", "Not A Real Division");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("Please choose a valid role and division.", controller.TempData["DirectoryError"]);
    }

    [Fact]
    public async Task ChangeStanding_InvalidRoleValue_IsRejectedBeforeTouchingTheDatabase()
    {
        var controller = BuildController("SuperAdmin");

        var result = await controller.ChangeStanding(1, "SuperDuperAdmin", UserManagementController.Divisions[0]);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("Please choose a valid role and division.", controller.TempData["DirectoryError"]);
    }

    [Fact]
    public async Task ChangeStanding_ActorTargetsOwnAccount_IsRejectedBeforeTouchingTheDatabase()
    {
        // Prevents the OPD from locking themselves out by accident.
        var controller = BuildController("SuperAdmin", callerId: 7);

        var result = await controller.ChangeStanding(7, "Admin", UserManagementController.Divisions[1]);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(UserManagementController.Index), redirect.ActionName);
        Assert.Equal("You can't change your own role or division.", controller.TempData["DirectoryError"]);
    }

    [Fact]
    public async Task ChangeStanding_ValidRoleAndDepartmentChange_PassesEveryGuardAndReachesTheDatabase()
    {
        // A same-role, different-division request (the exact shape of the
        // live-verified division move) must get all the way through to the
        // open-work lookup / UPDATE — never short-circuited by an earlier
        // guard misfiring on an otherwise-valid request.
        var controller = BuildController("SuperAdmin", callerId: 7);

        await Assert.ThrowsAsync<SqlException>(
            () => controller.ChangeStanding(1, "Employee", UserManagementController.Divisions[2]));
    }
}
