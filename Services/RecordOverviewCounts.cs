namespace DTIOneLink.Services
{
    // What each number in a dashboard's Records Overview counts. All three
    // dashboards read them from RecordsController.Overview, which applies
    // these conditions to the records the viewer may see (RecordScope).
    //
    // They follow the lifecycle in RecordDisposalWorkflow and count by the
    // retention due date, not just the status label: the hourly job
    // (RecordRetentionReminder) moves a record from Retention to Disposal as
    // soon as its period ends within ReminderMonths, and that move alone must
    // not change any of these numbers.
    public static class RecordOverviewCounts
    {
        // "Total Records": every record still in the retention/disposal
        // lifecycle. Disposed (finished) and Archived (preserved instead) are
        // not counted.
        public static readonly string[] ActiveStatuses =
        {
            RecordDisposalWorkflow.Retention,
            RecordDisposalWorkflow.Disposal,
            RecordDisposalWorkflow.DisposalRequested,
            RecordDisposalWorkflow.AwaitingNapAuthority,
            RecordDisposalWorkflow.AuthorizedForDisposal,
        };

        // The states in which nobody has yet filed a disposal request, so the
        // retention date still calls for the office's attention. From Disposal
        // Requested onward the review has been acted on.
        public static readonly string[] NotYetRequestedStatuses =
        {
            RecordDisposalWorkflow.Retention,
            RecordDisposalWorkflow.Disposal,
        };

        // The conditions are SQL over a Records table aliased "r". Due Soon and
        // Needs Disposal Review use @Today (Philippine date) and @SoonLimit
        // (@Today plus RecordRetentionReminder.ReminderMonths). They never
        // overlap.
        public static readonly string TotalCondition = $"r.RecordStatus IN ({SqlList(ActiveStatuses)})";

        // Not yet ended, but ends within the reminder window.
        public static readonly string DueSoonCondition =
            $"(r.RecordStatus IN ({SqlList(NotYetRequestedStatuses)})" +
            " AND r.RetentionDueDate IS NOT NULL AND r.RetentionDueDate > @Today AND r.RetentionDueDate <= @SoonLimit)";

        // The retention period has ended (today counts as ended) and no
        // disposal request has been filed; or someone flagged a record with no
        // computable end date for disposal (Mark for Disposal), which the
        // hourly job never does on its own.
        public static readonly string NeedsReviewCondition =
            $"((r.RecordStatus IN ({SqlList(NotYetRequestedStatuses)})" +
            " AND r.RetentionDueDate IS NOT NULL AND r.RetentionDueDate <= @Today)" +
            $" OR (r.RecordStatus = '{RecordDisposalWorkflow.Disposal}' AND r.RetentionDueDate IS NULL))";

        // Fixed values from RecordDisposalWorkflow only; never user input.
        private static string SqlList(string[] values) => string.Join(", ", values.Select(v => $"'{v}'"));
    }
}
