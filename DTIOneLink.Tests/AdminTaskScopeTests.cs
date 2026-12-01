using DTIOneLink.Controllers;
using DTIOneLink.Data;
using DTIOneLink.Models;
using DTIOneLink.Services;
using DTIOneLink.Tests.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;

namespace DTIOneLink.Tests;

// The Admin Dashboard, Task Management's list and the full task calendar must
// show a division Admin the same tasks (Services/TaskScope.cs). Every
// assertion compares task ids, not just counts. Viewer: a CPD Admin.
public class AdminTaskScopeTests
{
    private sealed class Fixture
    {
        public AppDbContext Db = null!;
        public User Admin = null!, CpdEmployee = null!, BddEmployee = null!;
        public TaskItem OwnDivision = null!, AssignedElsewhere = null!, Responsible = null!, Unrelated = null!,
            AssignedNotOverdue = null!, PrivateOther = null!, Directive = null!, UnderDirective = null!, DueEarlierToday = null!;

        // Every task the Admin may see, and the overdue ones among them.
        public int[] Visible => Ids(OwnDivision, AssignedElsewhere, Responsible, AssignedNotOverdue, Directive, UnderDirective, DueEarlierToday);
        public int[] Overdue => Ids(OwnDivision, AssignedElsewhere, Responsible, UnderDirective, DueEarlierToday);
    }

    private static int[] Ids(params TaskItem[] tasks) => tasks.Select(t => t.Id).Order().ToArray();

    private static Fixture Seed()
    {
        var f = new Fixture { Db = InMemoryDbContextFactory.Create() };
        User NewUser(string name, string role, string department) =>
            new() { Username = name, FullName = name, Role = role, Department = department, IsActive = true };
        f.Admin = NewUser("cpd.admin", "Admin", "CPD");
        f.CpdEmployee = NewUser("cpd.emp", "Employee", "CPD");
        f.BddEmployee = NewUser("bdd.emp", "Employee", "BDD");
        f.Db.Users.AddRange(f.Admin, f.CpdEmployee, f.BddEmployee);
        f.Db.SaveChanges();

        var today = TimeZoneHelper.PhilippineToday;
        TaskItem Add(string name, string department, DateTime due, User? assignee = null,
            int? responsible = null, TaskItem? parent = null, string level = TaskLevels.Subtask)
        {
            var task = new TaskItem
            {
                TaskName = name, Description = "d", OwningDepartment = department, DueDate = due, TaskLevel = level,
                ResponsibleAdminUserId = responsible, ParentTaskId = parent?.Id, Status = TaskWorkflow.Pending,
            };
            f.Db.TaskItems.Add(task);
            f.Db.SaveChanges();
            if (assignee != null)
            {
                f.Db.TaskAssignments.Add(new TaskAssignment { TaskId = task.Id, UserId = assignee.Id });
                f.Db.SaveChanges();
            }
            return task;
        }

        f.OwnDivision = Add("own division", "CPD", today.AddDays(-3), f.CpdEmployee);
        f.AssignedElsewhere = Add("assigned elsewhere", "OPD", today.AddDays(-3), f.Admin);
        f.Responsible = Add("responsible elsewhere", "BDD", today.AddDays(-3), f.BddEmployee, responsible: f.Admin.Id);
        f.Unrelated = Add("unrelated", "BDD", today.AddDays(-3), f.BddEmployee);
        f.AssignedNotOverdue = Add("assigned not overdue", "BDD", today.AddDays(5), f.Admin);
        f.PrivateOther = Add("private other", "OPD", today.AddDays(-3), f.BddEmployee);
        f.Directive = Add("directive", "BDD", today.AddDays(20), responsible: f.Admin.Id, level: TaskLevels.Main);
        f.UnderDirective = Add("under directive", "BDD", today.AddDays(-2), f.BddEmployee, parent: f.Directive);
        // Due a moment ago: already overdue, although its date is still today.
        f.DueEarlierToday = Add("due earlier today", "CPD", TimeZoneHelper.PhilippineNow.AddSeconds(-1), f.CpdEmployee);
        return f;
    }

    private static T Prepare<T>(T controller, string role, string department, int userId) where T : Controller
    {
        var http = new DefaultHttpContext();
        http.Features.Set<ISessionFeature>(new FakeSessionFeature());
        http.Session.SetString("UserRole", role);
        http.Session.SetString("UserDepartment", department);
        http.Session.SetInt32("UserId", userId);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, new FakeTempDataProvider());
        controller.Url = new FakeUrlHelper();
        return controller;
    }

    private static TasksController Tasks(AppDbContext db, User viewer)
    {
        var config = new ConfigurationBuilder().Build();
        var notifications = new NotificationService(db, config, NullLogger<NotificationService>.Instance);
        var assignments = new TaskAssignmentService(db);
        return Prepare(new TasksController(db, notifications, assignments,
            new OpdTaskService(db, assignments, notifications), NullLogger<TasksController>.Instance),
            viewer.Role, viewer.Department, viewer.Id);
    }

    private static async Task<(int[] Ids, TaskIndexViewModel First, HashSet<int> ViewOnly)> List(AppDbContext db, User viewer, string? status)
    {
        var ids = new List<int>();
        var viewOnly = new HashSet<int>();
        TaskIndexViewModel? first = null;
        for (var page = 1; ; page++)
        {
            var result = Assert.IsType<ViewResult>(await Tasks(db, viewer).Index(null, status, null, null, null, null, null, page));
            var model = Assert.IsType<TaskIndexViewModel>(result.Model);
            first ??= model;
            ids.AddRange(model.Tasks.Select(t => t.Id));
            viewOnly.UnionWith(model.ViewOnlyTaskIds);
            if (page >= model.TotalPages) break;
        }
        return (ids.Order().ToArray(), first!, viewOnly);
    }

    private static async Task<List<CalendarEventViewModel>> Calendar(AppDbContext db, User viewer)
    {
        var events = new List<CalendarEventViewModel>();
        var today = TimeZoneHelper.PhilippineToday;
        for (var offset = -1; offset <= 1; offset++)
        {
            var month = today.AddMonths(offset);
            var result = Assert.IsType<ViewResult>(await Tasks(db, viewer).Calendar(month.Year, month.Month));
            events.AddRange(Assert.IsType<CalendarMonthViewModel>(result.Model).Events);
        }
        return events;
    }

    private static async Task<List<TaskItem>> Dashboard(AppDbContext db, User viewer)
    {
        var controller = Prepare(new DashboardController(db), viewer.Role, viewer.Department, viewer.Id);
        var result = Assert.IsType<ViewResult>(await controller.AdminDashboard());
        return Assert.IsAssignableFrom<IEnumerable<TaskItem>>(result.Model).ToList();
    }

    // The rule the dashboard view applies to each task (tile, board, calendar).
    private static int[] OverdueOnDashboard(IEnumerable<TaskItem> tasks) =>
        tasks.Where(t => TaskWorkflow.IsOverdue(t.Status, t.DueDate)).Select(t => t.Id).Order().ToArray();

    [Fact]
    public async Task DashboardListAndCalendar_ShowTheSameTasks()
    {
        var f = Seed();

        Assert.Equal(f.Visible, (await Dashboard(f.Db, f.Admin)).Select(t => t.Id).Order().ToArray());
        Assert.Equal(f.Visible, (await List(f.Db, f.Admin, null)).Ids);
        Assert.Equal(f.Visible, (await Calendar(f.Db, f.Admin)).Select(e => e.TaskId).Order().ToArray());
    }

    [Fact]
    public async Task OverdueTileListAndCalendar_ContainTheSameTaskIds()
    {
        var f = Seed();

        var dashboard = OverdueOnDashboard(await Dashboard(f.Db, f.Admin));
        var list = await List(f.Db, f.Admin, "overdue");
        var calendar = (await Calendar(f.Db, f.Admin)).Where(e => e.DisplayStatus == "overdue").Select(e => e.TaskId).Order().ToArray();

        Assert.Equal(f.Overdue, dashboard);
        Assert.Equal(f.Overdue, list.Ids);
        Assert.Equal(f.Overdue, calendar);
        Assert.Equal(f.Overdue.Length, list.First.StatusCounts["overdue"]);
    }

    [Theory]
    [InlineData("assigned")]
    [InlineData("responsible")]
    [InlineData("under directive")]
    public async Task CrossDivisionTask_AssignedOrResponsible_IsOverdueEverywhere(string which)
    {
        var f = Seed();
        var task = which == "assigned" ? f.AssignedElsewhere : which == "responsible" ? f.Responsible : f.UnderDirective;

        Assert.Contains(task.Id, OverdueOnDashboard(await Dashboard(f.Db, f.Admin)));
        Assert.Contains(task.Id, (await List(f.Db, f.Admin, "overdue")).Ids);
        Assert.Contains(await Calendar(f.Db, f.Admin), e => e.TaskId == task.Id && e.DisplayStatus == "overdue");
    }

    [Fact]
    public async Task UnrelatedCrossDivisionTasks_AreHiddenEverywhere()
    {
        var f = Seed();
        var hidden = new[] { f.Unrelated.Id, f.PrivateOther.Id };

        Assert.Empty((await Dashboard(f.Db, f.Admin)).Select(t => t.Id).Intersect(hidden));
        Assert.Empty((await List(f.Db, f.Admin, null)).Ids.Intersect(hidden));
        Assert.Empty((await List(f.Db, f.Admin, "overdue")).Ids.Intersect(hidden));
        Assert.Empty((await Calendar(f.Db, f.Admin)).Select(e => e.TaskId).Intersect(hidden));
    }

    [Fact]
    public async Task AssignedNotOverdueTask_IsListedButNotOverdue()
    {
        var f = Seed();

        Assert.Contains(f.AssignedNotOverdue.Id, (await List(f.Db, f.Admin, null)).Ids);
        Assert.Contains(f.AssignedNotOverdue.Id, (await List(f.Db, f.Admin, "pending")).Ids);
        Assert.DoesNotContain(f.AssignedNotOverdue.Id, (await List(f.Db, f.Admin, "overdue")).Ids);
        Assert.DoesNotContain(f.DueEarlierToday.Id, (await List(f.Db, f.Admin, "pending")).Ids);
    }

    [Fact]
    public async Task PersonallyAssignedOnlyTasks_OpenReadOnly_AndStillCannotBeEdited()
    {
        var f = Seed();
        var assignedOnly = Ids(f.AssignedElsewhere, f.AssignedNotOverdue);

        var list = await List(f.Db, f.Admin, null);
        Assert.Equal(assignedOnly, list.ViewOnly.Order().ToArray());

        var events = await Calendar(f.Db, f.Admin);
        Assert.All(events.Where(e => assignedOnly.Contains(e.TaskId)), e => Assert.Equal("/Dashboard/Details", e.DetailsUrl));

        // Visibility must not have widened what the Admin can change.
        foreach (var id in assignedOnly)
        {
            Assert.IsType<NotFoundResult>(await Tasks(f.Db, f.Admin).Edit(id));
        }
    }

    [Fact]
    public async Task Employee_StillSeesOnlyOwnAssignments_AndSuperAdminSeesAll()
    {
        var f = Seed();

        var employee = await Dashboard(f.Db, f.CpdEmployee);
        Assert.Equal(Ids(f.OwnDivision, f.DueEarlierToday), employee.Select(t => t.Id).Order().ToArray());

        var office = new User { Id = 999, Role = "SuperAdmin", Department = "OPD" };
        Assert.Equal(f.Db.TaskItems.Count(), (await List(f.Db, office, null)).Ids.Length);
    }

    [Fact]
    public void ManagerWithoutUserId_NeverMatchesTasksWithNoResponsibleAdmin()
    {
        var rule = TaskScope.VisibleToDivisionManager("CPD", null).Compile();

        Assert.False(rule(new TaskItem { OwningDepartment = "BDD", ResponsibleAdminUserId = null }));
    }

    [Theory]
    [InlineData(-1, 0, 0, true)]   // yesterday, no time
    [InlineData(0, 0, 0, false)]   // today, no time: due by end of day
    [InlineData(0, 9, 0, true)]    // today, time passed
    [InlineData(0, 17, 0, false)]  // today, time not reached
    [InlineData(1, 0, 0, false)]   // tomorrow
    public void OverdueQueryRule_FollowsTheDueMomentRule(int day, int hour, int minute, bool expected)
    {
        var now = new DateTime(2026, 6, 15, 12, 0, 0);
        var task = new TaskItem { Status = TaskWorkflow.Pending, DueDate = now.Date.AddDays(day).AddHours(hour).AddMinutes(minute) };

        Assert.Equal(expected, TaskScope.Overdue(now).Compile()(task));
        // Same answer as TaskWorkflow's definition at that moment.
        Assert.Equal(expected, TaskWorkflow.EffectiveDueMoment(task.DueDate) <= now);
        Assert.Equal(!expected, TaskScope.NotPastDue(now).Compile()(task));

        task.Status = TaskWorkflow.Completed;
        Assert.False(TaskScope.Overdue(now).Compile()(task));
    }
}
