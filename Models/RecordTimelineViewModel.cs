namespace DTIOneLink.Models
{
    public class RecordDispositionEventViewModel
    {
        public string EventType { get; set; } = string.Empty;
        public DateTime OccurredAt { get; set; }
        public string? AuthorityReference { get; set; }
        public string? Notes { get; set; }
        public string? ActorName { get; set; }
    }

    public record RecordDetailAttachment(int Id, string FileName, long SizeBytes, DateTime UploadedAt, string? UploadedByName);

    public class RecordTimelineViewModel
    {
        public int RecordId { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string CurrentStatus { get; set; } = string.Empty;
        public List<RecordDispositionEventViewModel> Events { get; set; } = new();

        // Record Details.
        public string Medium { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public string PeriodCovered { get; set; } = string.Empty;
        public string FilingSystem { get; set; } = string.Empty;
        public string AccessControl { get; set; } = string.Empty;
        public string RetentionPeriod { get; set; } = string.Empty;
        public DateTime? RetentionDueDate { get; set; }
        public string? RetentionState { get; set; }
        public string? OwningDepartment { get; set; }
        public string? LoggedByName { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public List<RecordDetailAttachment> Attachments { get; set; } = new();

        // What this viewer may do, decided by the same rules the actions enforce.
        public bool CanEdit { get; set; }
        public bool CanDispose { get; set; }
        public bool CanApprove { get; set; }

        // The row in the list's own shape, to fill the edit form.
        public object? ClientRow { get; set; }
    }
}
