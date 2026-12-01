using DTIOneLink.Models;
using DTIOneLink.Services;
using DTIOneLink.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;

namespace DTIOneLink.Tests;

// Focused integration test for the one part of RecurringTaskService that
// was actually wrong (see TaskWorkflowTests' IsDueForRecurrence tests for
// the underlying rule) — which Main Tasks it selects as "due for their
// next occurrence" — run against a real (in-memory) AppDbContext rather
// than the pure predicate alone, so the EF query itself is exercised too.
// Deliberately does not stand up the full BackgroundService/
// IServiceScopeFactory machinery for this — GetDueTaskIdsAsync was split
// out specifically so that wasn't necessary.
public class RecurringTaskServiceTests
{
    private static TaskItem RecurringMainTask(DateTime dueDate, string recurrence = TaskRecurrence.Daily) => new()
    {
        TaskName = "Repeating Task",
        Description = "desc",
        DueDate = dueDate,
        Priority = "medium",
        TaskLevel = TaskLevels.Main,
        TaskType = TaskTypes.DirectAdmin,
        OwningDepartment = "BDD",
        Recurrence = recurrence,
    };

    [Fact]
    public async Task GetDueTaskIdsAsync_DueEarlierTodayAtASpecificTime_IsSelected()
    {
        using var db = InMemoryDbContextFactory.Create();
        var now = TimeZoneHelper.PhilippineNow;
        var task = RecurringMainTask(now.AddHours(-1));
        db.TaskItems.Add(task);
        await db.SaveChangesAsync();

        var dueIds = await RecurringTaskService.GetDueTaskIdsAsync(db, now);

        Assert.Contains(task.Id, dueIds);
    }

    [Fact]
    public async Task GetDueTaskIdsAsync_DueLaterTodayAtASpecificTime_IsNotSelected()
    {
        // The exact regression this fix targets: before it, a task due
        // later today (e.g. 3 PM) wasn't selected until a full day after
        // it was actually due, because the query compared against
        // PhilippineToday (midnight) instead of PhilippineNow.
        using var db = InMemoryDbContextFactory.Create();
        var now = TimeZoneHelper.PhilippineNow;
        var task = RecurringMainTask(now.AddHours(1));
        db.TaskItems.Add(task);
        await db.SaveChangesAsync();

        var dueIds = await RecurringTaskService.GetDueTaskIdsAsync(db, now);

        Assert.DoesNotContain(task.Id, dueIds);
    }

    [Fact]
    public async Task GetDueTaskIdsAsync_MidnightDueToday_IsNotSelectedUntilTheDayEnds()
    {
        // The other half of the regression: a midnight due-time means "by
        // the end of that day" (EffectiveDueMoment), so it must NOT be
        // selected the instant that calendar day begins — before this fix,
        // the raw-date comparison selected it a full day early.
        using var db = InMemoryDbContextFactory.Create();
        var now = TimeZoneHelper.PhilippineNow;
        var task = RecurringMainTask(TimeZoneHelper.PhilippineToday);
        db.TaskItems.Add(task);
        await db.SaveChangesAsync();

        var dueIds = await RecurringTaskService.GetDueTaskIdsAsync(db, now);

        Assert.DoesNotContain(task.Id, dueIds);
    }

    [Fact]
    public async Task GetDueTaskIdsAsync_NonRecurringTask_NeverSelected()
    {
        using var db = InMemoryDbContextFactory.Create();
        var now = TimeZoneHelper.PhilippineNow;
        var task = RecurringMainTask(now.AddDays(-5), recurrence: null!);
        db.TaskItems.Add(task);
        await db.SaveChangesAsync();

        var dueIds = await RecurringTaskService.GetDueTaskIdsAsync(db, now);

        Assert.DoesNotContain(task.Id, dueIds);
    }

    [Fact]
    public async Task GetDueTaskIdsAsync_SubtaskLevel_NeverSelected()
    {
        // Only Main Tasks repeat — a Subtask-level row with a stray
        // Recurrence value (shouldn't normally happen, but the query's
        // TaskLevel guard is what actually prevents it) must not surface.
        using var db = InMemoryDbContextFactory.Create();
        var now = TimeZoneHelper.PhilippineNow;
        var task = RecurringMainTask(now.AddDays(-1));
        task.TaskLevel = TaskLevels.Subtask;
        db.TaskItems.Add(task);
        await db.SaveChangesAsync();

        var dueIds = await RecurringTaskService.GetDueTaskIdsAsync(db, now);

        Assert.DoesNotContain(task.Id, dueIds);
    }

    [Fact]
    public async Task GetDueTaskIdsAsync_AfterRecurrenceIsCleared_NoLongerSelected()
    {
        // Mirrors exactly what RepeatAsync does to prevent generating more
        // than one copy per due occurrence: it nulls Recurrence on the
        // previous task before creating the next copy. This confirms that
        // alone is sufficient to drop it from the due set on a later check.
        using var db = InMemoryDbContextFactory.Create();
        var now = TimeZoneHelper.PhilippineNow;
        var task = RecurringMainTask(now.AddHours(-1));
        db.TaskItems.Add(task);
        await db.SaveChangesAsync();

        Assert.Contains(task.Id, await RecurringTaskService.GetDueTaskIdsAsync(db, now));

        task.Recurrence = null;
        await db.SaveChangesAsync();

        Assert.DoesNotContain(task.Id, await RecurringTaskService.GetDueTaskIdsAsync(db, now));
    }
}
