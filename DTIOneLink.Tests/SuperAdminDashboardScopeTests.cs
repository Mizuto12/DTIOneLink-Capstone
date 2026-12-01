using DTIOneLink.Controllers;
using DTIOneLink.Data;
using DTIOneLink.Models;
using DTIOneLink.Services;
using DTIOneLink.Tests.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace DTIOneLink.Tests;

// The SuperAdmin Dashboard's Overdue tile and deadlines calendar are per TASK
// and must match Task Management, office-wide. Its other counts are per
// assignment. Every assertion compares task ids.
public class SuperAdminDashboardScopeTests
{
    private sealed record Fixture(AppDbContext Db, TaskItem Shared, TaskItem Unassigned, TaskItem DueEarlierToday,
        TaskItem NotDue, TaskItem Done, TaskItem OtherDivision);

    private static Fixture Seed()
    {
        var db = InMemoryDbContextFactory.Create();
        var people = Enumerable.Range(1, 3).Select(i => new User
        {
            Username = "p" + i, FullName = "Person " + i, Role = "Employee", Department = "CPD", IsActive = true,
        }).ToList();
        db.Users.AddRange(people);
        db.SaveChanges();

        var today = TimeZoneHelper.PhilippineToday;
        TaskItem Add(string name, string department, DateTime due, string status, params string[] assignmentStatuses)
        {
            var task = new TaskItem { TaskName = name, Description = "d", OwningDepartment = department, DueDate = due, Status = status };
            db.TaskItems.Add(task);
            db.SaveChanges();
            for (var i = 0; i < assignmentStatuses.Length; i++)
            {
                db.TaskAssignments.Add(new TaskAssignment { TaskId = task.Id, UserId = people[i].Id, Status = assignmentStatuses[i] });
            }
            db.SaveChanges();
            return task;
        }

        // Late, three people; the first has already finished.
        var shared = Add("shared", "CPD", today.AddDays(-3), TaskWorkflow.InProgress,
            TaskWorkflow.Completed, TaskWorkflow.Pending, TaskWorkflow.InProgress);
        var unassigned = Add("unassigned", "BDD", today.AddDays(-2), TaskWorkflow.Pending);
        var earlier = Add("earlier today", "FAU", TimeZoneHelper.PhilippineNow.AddSeconds(-1), TaskWorkflow.Pending, TaskWorkflow.Pending);
        var notDue = Add("not due", "OPD", today.AddDays(5), TaskWorkflow.Pending, TaskWorkflow.Pending);
        var done = Add("done long ago", "CPD", today.AddDays(-200), TaskWorkflow.Completed);
        var other = Add("no division", null!, today.AddDays(-1), TaskWorkflow.Pending, TaskWorkflow.Pending);
        return new Fixture(db, shared, unassigned, earlier, notDue, done, other);
    }

    private static T Prepare<T>(T controller) where T : Controller
    {
        var http = new DefaultHttpContext();
        http.Features.Set<ISessionFeature>(new FakeSessionFeature());
        http.Session.SetString("UserRole", "SuperAdmin");
        http.Session.SetString("UserDepartment", "OPD");
        http.Session.SetInt32("UserId", 999);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, new FakeTempDataProvider());
        controller.Url = new FakeUrlHelper();
        return controller;
    }

    private static async Task<SuperAdminDashboardViewModel> Dashboard(AppDbContext db)
    {
        var view = Assert.IsType<ViewResult>(await Prepare(new DashboardController(db)).SuperAdminDashboard());
        return Assert.IsType<SuperAdminDashboardViewModel>(view.Model);
    }

    private static TasksController Tasks(AppDbContext db)
    {
        var notifications = new NotificationService(db, new ConfigurationBuilder().Build(), NullLogger<NotificationService>.Instance);
        var assignments = new TaskAssignmentService(db);
        return Prepare(new TasksController(db, notifications, assignments,
            new OpdTaskService(db, assignments, notifications), NullLogger<TasksController>.Instance));
    }

    private static int[] Sorted(IEnumerable<int> ids) => ids.Order().ToArray();

    private static int[] Expected(Fixture f) =>
        Sorted(new[] { f.Shared.Id, f.Unassigned.Id, f.DueEarlierToday.Id, f.OtherDivision.Id });

    [Fact]
    public async Task OverdueTile_HoldsTheSameTaskIds_AsTaskManagement()
    {
        var f = Seed();
        var dashboard = await Dashboard(f.Db);

        var ids = new List<int>();
        for (var page = 1; ; page++)
        {
            var view = Assert.IsType<ViewResult>(await Tasks(f.Db).Index(null, "overdue", null, null, null, null, null, page));
            var model = Assert.IsType<TaskIndexViewModel>(view.Model);
            ids.AddRange(model.Tasks.Select(t => t.Id));
            if (page >= model.TotalPages) break;
        }

        Assert.Equal(Expected(f), Sorted(dashboard.OverdueTaskIds));
        Assert.Equal(Expected(f), Sorted(ids));
        Assert.Equal(4, dashboard.OverdueTaskCount);
    }

    [Fact]
    public async Task DeadlinesCalendar_UsesEachTasksOwnStatus_AndKeepsUnassignedTasks()
    {
        var f = Seed();
        var calendar = (await Dashboard(f.Db)).CalendarTasks;

        Assert.Equal(Expected(f), Sorted(calendar.Where(t => TaskWorkflow.IsOverdue(t.Status, t.DueDate)).Select(t => t.Id)));
        // Office-wide: everything except the task completed long ago.
        Assert.Equal(Sorted(f.Db.TaskItems.Select(t => t.Id).Where(id => id != f.Done.Id)), Sorted(calendar.Select(t => t.Id)));
        Assert.Single(calendar, t => t.Id == f.Shared.Id);
    }

    [Fact]
    public async Task PerPersonCounts_AreUnchanged()
    {
        var f = Seed();
        var dashboard = await Dashboard(f.Db);

        // One entry per late person: two on the shared task, one each on the
        // others that have people. The unassigned task has none.
        Assert.Equal(4, dashboard.OverdueCount);
        Assert.DoesNotContain(dashboard.OverdueItems, i => i.TaskId == f.Unassigned.Id);
        Assert.DoesNotContain(dashboard.OverdueTaskIds, id => id == f.NotDue.Id);
    }
}
