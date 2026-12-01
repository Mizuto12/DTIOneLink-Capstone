namespace DTIOneLink.Services
{
    // Who may upload/delete an attachment on a record, and (same rule,
    // shared) who may edit or dispose of the record itself: the record's
    // own creator, OR a records manager/approver (Admin's ManageRecords,
    // SuperAdmin's ApproveRecords) — additive, not exclusive. Restored
    // 2026-11-05: commit fd46666 (2026-10-31) dropped the manager override
    // entirely while fixing an unrelated, narrower bug (see
    // RecordsController.VisibilityClause's own comment for the full
    // history), which left disposal — "the account person who logged the
    // record keeps it and decides when it's due for disposal" (OPD,
    // 2026-10-23) — unable to ALSO be handled by the records officer who
    // the ManageRecords permission exists for; that Oct-23 decision only
    // ever argued for giving the creator a say, never for taking the
    // manager's away. Extracted into its own class so it's unit-testable
    // without a live SQL Server connection, the same reason
    // RecordDisposalWorkflow exists separately from RecordsController
    // instead of staying inline as private methods.
    //
    // 2026-12-01 office policy: an Admin's manager override applies only to
    // records in their own division. Callers pass
    // RecordScope.ManagesDivisionOf(...) as userCanManage.
    public static class RecordAttachmentAccess
    {
        public static bool CanManage(int? recordCreatedByUserId, int userId, bool userCanManage) =>
            userCanManage || recordCreatedByUserId == userId;
    }
}
