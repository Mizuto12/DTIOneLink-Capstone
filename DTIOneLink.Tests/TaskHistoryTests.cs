using DTIOneLink.Models;
using DTIOneLink.Services;

namespace DTIOneLink.Tests;

// The history list on Task Details, the main-task page and Edit.
public class TaskHistoryTests
{
    private static readonly DateTime Created = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private static TaskActivity Entry(int taskId, string type, int day, string details = "x") => new()
    {
        TaskId = taskId, ActivityType = type, Details = details, OccurredAt = Created.AddDays(day)
    };

    [Fact]
    public void WithoutACreationEntry_AddsOneFromTheTaskItself_NewestFirst_InPhilippineTime()
    {
        var list = TaskHistory.Build(new TaskItem { Id = 5 },
            new[] { Entry(5, TaskActivityType.ProofSubmitted, 2), Entry(5, TaskActivityType.Validated, 3, "Submission approved.") },
            Created, "Sam");

        Assert.Equal(new[] { "approved", "submitted", "default" }, list.Select(e => e.Dot));
        Assert.Equal("Created this task.", list[^1].Details);
        Assert.Equal("Sam", list[^1].User);
        Assert.Equal(new DateTime(2026, 10, 1, 8, 0, 0), list[^1].When);
    }

    [Fact]
    public void WithItsOwnCreationEntry_DoesNotRepeatIt()
    {
        var list = TaskHistory.Build(new TaskItem { Id = 5 }, new[] { Entry(5, TaskActivityType.Created, 0) }, Created, "Sam");

        Assert.Single(list);
    }

    [Fact]
    public void ASubtasksCreationEntry_DoesNotReplaceTheMainTasksOwn()
    {
        var list = TaskHistory.Build(new TaskItem { Id = 5 }, new[] { Entry(9, TaskActivityType.Created, 1) }, Created, "Sam");

        Assert.Equal(2, list.Count);
        Assert.Contains(list, e => e.Details == "Created this task.");
    }

    [Fact]
    public void AReturnedDecision_IsMarkedReturned()
    {
        var list = TaskHistory.Build(new TaskItem { Id = 5 }, new[] { Entry(5, TaskActivityType.Validated, 1, "Returned for correction.") }, Created, "Sam");

        Assert.Equal("returned", list[0].Dot);
    }
}
