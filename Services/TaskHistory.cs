using DTIOneLink.Models;

namespace DTIOneLink.Services
{
    // A task's history as the pages show it: newest first, Philippine time.
    // Tasks created before the activity log recorded creation get a
    // "Created this task." line from the task's own date and creator.
    public static class TaskHistory
    {
        public static List<TaskHistoryEntry> Build(
            TaskItem task, IEnumerable<TaskActivity>? activities, DateTime createdAtUtc, string creatorName)
        {
            var list = (activities ?? Enumerable.Empty<TaskActivity>()).ToList();
            var entries = list.Select(a => new TaskHistoryEntry(
                TimeZoneHelper.ToPhilippineTime(a.OccurredAt),
                a.PerformedBy?.FullName ?? "Unknown",
                a.Details,
                a.ActivityType switch
                {
                    TaskActivityType.Validated => (a.Details ?? "").StartsWith("Submission approved") ? "approved" : "returned",
                    TaskActivityType.ProofSubmitted => "submitted",
                    TaskActivityType.StatusChanged => "status",
                    _ => "default"
                },
                a.RelatedSubmission)).ToList();

            if (!list.Any(a => a.TaskId == task.Id && a.ActivityType == TaskActivityType.Created))
            {
                entries.Add(new TaskHistoryEntry(
                    TimeZoneHelper.ToPhilippineTime(createdAtUtc), creatorName, "Created this task.", "default", null));
            }

            return entries.OrderByDescending(e => e.When).ToList();
        }
    }
}
