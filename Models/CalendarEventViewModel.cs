namespace DTIOneLink.Models
{
    // One row on the Task Calendar — always built from a real TaskItem's
    // real DueDate (DTIOneLink.Models.TaskItem.DueDate), never a fabricated
    // or estimated date. Records are deliberately never represented here:
    // RecordEntry has no real DateTime retention/disposal field (only a
    // free-text RetentionPeriod string), so there is nothing honest to show
    // for it yet — see the P16.2 report for the documented limitation.
    public class CalendarEventViewModel
    {
        public int TaskId { get; set; }
        public string TaskName { get; set; } = string.Empty;
        public DateTime DueDate { get; set; }
        public string Priority { get; set; } = "medium";

        // Already the same two values every other Task Management view
        // shows (TaskWorkflow.DisplayStatus/DisplayLabel) — never recomputed
        // with new logic here.
        public string DisplayStatus { get; set; } = "pending";
        public string DisplayLabel { get; set; } = "Pending";

        public string AssigneeDisplay { get; set; } = "Unassigned";

        // Null = this event is shown but isn't clickable (matches the same
        // "no edit-icon shown" rule _TaskList.cshtml already applies to a
        // subtask of an OPD-issued task an Admin isn't allowed to open
        // directly). Never a fabricated or best-guess URL.
        public string? DetailsUrl { get; set; }

        public bool IsMain { get; set; }
    }
}
