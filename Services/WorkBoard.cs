using DTIOneLink.Data;
using DTIOneLink.Models;
using Microsoft.EntityFrameworkCore;

namespace DTIOneLink.Services
{
    // The SuperAdmin Dashboard's Task Ledger shows work items: one card per
    // person's part of a task, in the column of that person's own status. This
    // is the one definition of what is on that board. The dashboard builds its
    // cards from it, and Task Management's "stage" filter (a column's "View in
    // Task Management" link) lists exactly the tasks behind a column.
    public static class WorkBoard
    {
        // The task fields the board and the deadlines calendar need.
        public record BoardTask(
            int Id, string TaskName, DateTime DueDate, DateTime CreatedAt, DateTime? ReviewDueDate,
            string? OwningDepartment, int? ParentTaskId, string Status, string? Priority);

        // Finished work stays on the board this long after approval (the same
        // 8 weeks as the Completion Trend).
        public const int CompletedWindowDays = 56;

        // Cards shown in a column before the link to the full list. Passed to
        // superadmin-dashboard.js by the page.
        public const int CardsPerColumn = 3;

        // The board's columns, in the order work moves.
        public static readonly string[] Stages =
        {
            TaskWorkflow.Pending, TaskWorkflow.InProgress, TaskWorkflow.ForReview,
            TaskWorkflow.ReturnedForCorrection, TaskWorkflow.Completed,
        };

        // Every unfinished work item, plus finished ones approved recently.
        public static IQueryable<TaskAssignment> LiveItems(AppDbContext db, DateTime completedCutoff) =>
            db.TaskAssignments.Where(a =>
                a.Status.Trim().ToLower() != TaskWorkflow.Completed ||
                db.TaskSubmissions.Any(s =>
                    s.TaskAssignmentId == a.Id && s.Decision == "approved" &&
                    s.DecidedAt != null && s.DecidedAt >= completedCutoff));

        // Every card on the board, newest tasks first, plus the tasks it read
        // (the dashboard builds its calendar from the same rows).
        public static async Task<(List<DashboardAssignmentSummary> Items, Dictionary<int, BoardTask> Tasks)> LoadAsync(
            AppDbContext db, DateTime completedCutoff)
        {
            // Work items, tasks and people are read one table at a time and
            // put together here. Joining or sorting them in SQL Server makes it
            // reserve a large block of memory first (these tables hold
            // unlimited-length text), and a small SQL Server such as Express
            // can then wait ~25 seconds before the page loads.
            //
            // Count TaskAssignment rows. TaskItem.AssigneeId is only the
            // legacy/primary assignee and undercounts Whole Office work.
            var assignments = await LiveItems(db, completedCutoff)
                .AsNoTracking()
                .Select(a => new { a.TaskId, a.UserId, a.Status, a.Progress })
                .ToListAsync();
            var tasksById = await db.TaskItems
                .AsNoTracking()
                .Select(t => new BoardTask(
                    t.Id, t.TaskName, t.DueDate, t.CreatedAt, t.ReviewDueDate,
                    t.OwningDepartment, t.ParentTaskId, t.Status, t.Priority))
                .ToDictionaryAsync(t => t.Id);
            var usersById = await db.Users
                .AsNoTracking()
                .Select(u => new { u.Id, u.FullName, u.Department })
                .ToDictionaryAsync(u => u.Id);

            var workItems = assignments
                .Where(a => tasksById.ContainsKey(a.TaskId) && usersById.ContainsKey(a.UserId))
                .Select(a => (Part: a, Task: tasksById[a.TaskId], User: usersById[a.UserId]))
                .OrderByDescending(x => x.Task.CreatedAt) // newest tasks first
                .Select(x =>
                {
                    var status = TaskWorkflow.Normalize(x.Part.Status);
                    var parent = x.Task.ParentTaskId is int parentId ? tasksById.GetValueOrDefault(parentId) : null;
                    return new DashboardAssignmentSummary
                    {
                        TaskId = x.Task.Id,
                        // The task's own division, else its Main Task's, else the assignee's.
                        Division = x.Task.OwningDepartment ?? parent?.OwningDepartment ?? x.User.Department ?? string.Empty,
                        TaskName = x.Task.TaskName, AssigneeName = x.User.FullName,
                        DueDate = x.Task.DueDate, Progress = x.Part.Progress,
                        Status = status, CreatedAt = x.Task.CreatedAt,
                        IsOverdue = TaskWorkflow.IsOverdue(status, x.Task.DueDate),
                        IsAtRisk = TaskWorkflow.DelayRisk(status, x.Part.Progress, x.Task.CreatedAt, x.Task.DueDate, x.Task.ReviewDueDate) is { AtRisk: true },
                    };
                }).ToList();

            return (workItems, tasksById);
        }

        // One column of the board, optionally for one division. A work item's
        // division is its task's own, else its Main Task's, else the
        // assignee's.
        public static IQueryable<TaskAssignment> InColumn(this IQueryable<TaskAssignment> items, string stage, string? division)
        {
            items = items.Where(a => a.Status.Trim().ToLower() == stage);
            return string.IsNullOrEmpty(division)
                ? items
                : items.Where(a => (a.Task!.OwningDepartment ??
                    (a.Task.ParentTask != null ? a.Task.ParentTask.OwningDepartment : null) ??
                    a.User!.Department) == division);
        }
    }
}
