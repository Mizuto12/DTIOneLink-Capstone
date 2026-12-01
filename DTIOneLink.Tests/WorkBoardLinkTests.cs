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

// A SuperAdmin Dashboard board column's "View in Task Management" link must
// list exactly the tasks behind that column's cards, for every column and
// division. Assertions compare task ids.
public class WorkBoardLinkTests
{
    private const string Cpd = "Consumer Protection Division";
    private const string Bdd = "Business Development Division";

    private static AppDbContext Seed()
    {
        var db = InMemoryDbContextFactory.Create();
        var people = new[] { Cpd, Cpd, Bdd }.Select((d, i) => new User
        {
            Username = "p" + i, FullName = "Person " + i, Role = "Employee", Department = d, IsActive = true,
        }).ToList();
        db.Users.AddRange(people);
        db.SaveChanges();

        var today = TimeZoneHelper.PhilippineToday;
        TaskItem Add(string name, string? department, int dueInDays, string taskStatus, params (int Person, string Status)[] parts)
        {
            var task = new TaskItem { TaskName = name, Description = "d", OwningDepartment = department, DueDate = today.AddDays(dueInDays), Status = taskStatus };
            db.TaskItems.Add(task);
            db.SaveChanges();
            foreach (var (person, status) in parts)
            {
                db.TaskAssignments.Add(new TaskAssignment { TaskId = task.Id, UserId = people[person].Id, Status = status });
            }
            db.SaveChanges();
            return task;
        }

        // Overdue and not started: on the board's To Do column, but not in
        // Task Management's own To Do filter.
        Add("overdue to do", Cpd, -3, TaskWorkflow.Pending, (0, TaskWorkflow.Pending));
        // One task, parts in two different columns.
        Add("shared", Cpd, 5, TaskWorkflow.InProgress, (0, TaskWorkflow.Pending), (1, TaskWorkflow.InProgress));
        // No owning division: each part belongs to its assignee's division.
        Add("legacy", null, 5, TaskWorkflow.InProgress, (0, TaskWorkflow.InProgress), (2, TaskWorkflow.Pending));
        Add("bdd review", Bdd, 5, TaskWorkflow.ForReview, (2, TaskWorkflow.ForReview));
        Add("nobody assigned", Cpd, -1, TaskWorkflow.Pending);

        var recent = Add("done recently", Cpd, -2, TaskWorkflow.Completed, (0, TaskWorkflow.Completed));
        var old = Add("done long ago", Cpd, -200, TaskWorkflow.Completed, (0, TaskWorkflow.Completed));
        foreach (var (task, daysAgo) in new[] { (recent, 3), (old, 90) })
        {
            var assignment = db.TaskAssignments.Single(a => a.TaskId == task.Id);
            db.TaskSubmissions.Add(new TaskSubmission
            {
                TaskId = task.Id, TaskAssignmentId = assignment.Id, Decision = "approved",
                DecidedAt = DateTime.UtcNow.AddDays(-daysAgo), ProofFileName = "x", ProofStoredFileName = "x",
            });
        }
        db.SaveChanges();
        return db;
    }

    private static T Prepare<T>(T controller, string role) where T : Controller
    {
        var http = new DefaultHttpContext();
        http.Features.Set<ISessionFeature>(new FakeSessionFeature());
        http.Session.SetString("UserRole", role);
        http.Session.SetString("UserDepartment", Cpd);
        http.Session.SetInt32("UserId", 999);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, new FakeTempDataProvider());
        controller.Url = new FakeUrlHelper();
        return controller;
    }

    private static TasksController Tasks(AppDbContext db, string role)
    {
        var notifications = new NotificationService(db, new ConfigurationBuilder().Build(), NullLogger<NotificationService>.Instance);
        var assignments = new TaskAssignmentService(db);
        return Prepare(new TasksController(db, notifications, assignments,
            new OpdTaskService(db, assignments, notifications), NullLogger<TasksController>.Instance), role);
    }

    private static async Task<(int[] Ids, TaskIndexViewModel Model)> List(AppDbContext db, string? stage, string? division, string role = "SuperAdmin")
    {
        var ids = new List<int>();
        for (var page = 1; ; page++)
        {
            var view = Assert.IsType<ViewResult>(await Tasks(db, role).Index(null, null, null, division, null, null, null, page, stage));
            var model = Assert.IsType<TaskIndexViewModel>(view.Model);
            ids.AddRange(model.Tasks.Select(t => t.Id));
            if (page >= model.TotalPages) return (ids.Order().ToArray(), model);
        }
    }

    private static async Task<SuperAdminDashboardViewModel> Dashboard(AppDbContext db)
    {
        var view = Assert.IsType<ViewResult>(await Prepare(new DashboardController(db), "SuperAdmin").SuperAdminDashboard());
        return Assert.IsType<SuperAdminDashboardViewModel>(view.Model);
    }

    [Fact]
    public async Task EveryColumnAndDivision_ListsExactlyTheTasksBehindItsCards()
    {
        var db = Seed();
        var board = (await Dashboard(db)).WorkItems;
        var compared = 0;

        foreach (var stage in WorkBoard.Stages)
        {
            foreach (var division in new[] { null, Cpd, Bdd })
            {
                var expected = board.Where(i => i.Status == stage && (division == null || i.Division == division))
                    .Select(i => i.TaskId).Distinct().Order().ToArray();
                var (ids, model) = await List(db, stage, division);

                Assert.Equal(expected, ids);
                // The "All Tasks" tile shows the same number the link promised.
                Assert.Equal(expected.Length, model.StatusCounts["all"]);
                compared += expected.Length;
            }
        }
        Assert.True(compared > 5);
    }

    [Fact]
    public async Task ColumnLink_IncludesOverdueWork_AndSplitDivisionParts()
    {
        var db = Seed();
        int Id(string name) => db.TaskItems.Single(t => t.TaskName == name).Id;

        var toDo = (await List(db, TaskWorkflow.Pending, null)).Ids;
        Assert.Equal(new[] { Id("overdue to do"), Id("shared"), Id("legacy") }.Order(), toDo);
        // The legacy task's To Do part is the BDD person's, its In Progress part the CPD person's.
        Assert.Contains(Id("legacy"), (await List(db, TaskWorkflow.Pending, Bdd)).Ids);
        Assert.DoesNotContain(Id("legacy"), (await List(db, TaskWorkflow.Pending, Cpd)).Ids);
        Assert.Equal(new[] { Id("done recently") }, (await List(db, TaskWorkflow.Completed, null)).Ids);
    }

    [Fact]
    public async Task StageFilter_SurvivesPaging_AndIsIgnoredWhenUnknownOrNotOfficeWide()
    {
        var db = Seed();

        var filtered = (await List(db, TaskWorkflow.Pending, null)).Model;
        Assert.Equal(TaskWorkflow.Pending, filtered.Stage);
        Assert.Equal(TaskWorkflow.Pending, filtered.RouteValues(page: 2)["stage"]);
        Assert.True(filtered.HasActiveFilters);

        Assert.Null((await List(db, "nonsense", null)).Model.Stage);
        var admin = (await List(db, TaskWorkflow.Pending, null, "Admin")).Model;
        Assert.Null(admin.Stage);
    }

    [Fact]
    public async Task BoardCounts_AreComplete_BeyondTheOldFiveHundredLimit()
    {
        var db = InMemoryDbContextFactory.Create();
        var user = new User { Username = "u", FullName = "U", Role = "Employee", Department = Cpd, IsActive = true };
        db.Users.Add(user);
        db.SaveChanges();
        var tasks = Enumerable.Range(1, 650).Select(i => new TaskItem
        {
            TaskName = "t" + i, Description = "d", OwningDepartment = Cpd, DueDate = TimeZoneHelper.PhilippineToday.AddDays(5),
        }).ToList();
        db.TaskItems.AddRange(tasks);
        db.SaveChanges();
        db.TaskAssignments.AddRange(tasks.Select(t => new TaskAssignment { TaskId = t.Id, UserId = user.Id, Status = TaskWorkflow.Pending }));
        db.SaveChanges();

        var board = await Dashboard(db);

        Assert.Equal(650, board.TotalTasks);
        Assert.Equal(650, board.TodoCount);
        // The list's first page carries the total (no need to walk 130 pages).
        var firstPage = Assert.IsType<ViewResult>(await Tasks(db, "SuperAdmin")
            .Index(null, null, null, null, null, null, null, 1, TaskWorkflow.Pending));
        Assert.Equal(650, Assert.IsType<TaskIndexViewModel>(firstPage.Model).TotalCount);
    }
}
