namespace DTIOneLink.Models
{
    // The comments panel shared by Task Details, the main-task page and Edit.
    // ReturnTo says which of those pages a new comment comes back to
    // ("main" or "edit"); empty means the task details page. Embedded: the
    // page already provides the box and heading around it.
    public sealed record TaskCommentsPanel(
        int TaskId, IReadOnlyList<TaskComment> Comments, string? ReturnTo = null, string? Draft = null,
        bool Embedded = false);

    // One line of a task's history. Dot picks the marker colour.
    public sealed record TaskHistoryEntry(
        DateTime When, string User, string? Details, string Dot, TaskSubmission? Submission);
}
