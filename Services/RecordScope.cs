namespace DTIOneLink.Services
{
    // Who sees which records, shared by RecordsController and the Records part
    // of Reports (office policy, 2026-12-01):
    //  - SuperAdmin (ApproveRecords): every record, office-wide.
    //  - Admin (ManageRecords): records of their own division, plus any they
    //    logged themselves. A record with no division recorded is visible only
    //    to its creator and SuperAdmin.
    //  - Everyone else: only the records they logged.
    public static class RecordScope
    {
        // SQL condition over a Records table aliased "r". The command must
        // supply @UserId, and @Department (DBNull when the user has none).
        // A NULL or empty @Department matches no record's division.
        public static string VisibilityClause(bool canApprove, bool canManage)
        {
            if (canApprove) return "1 = 1";

            return canManage
                ? @"
(
    (r.CreatedByUserId IS NOT NULL AND r.CreatedByUserId = @UserId)
    OR (r.OwningDepartment IS NOT NULL AND r.OwningDepartment <> '' AND r.OwningDepartment = @Department)
)"
                : @"
(
    r.CreatedByUserId IS NOT NULL
    AND r.CreatedByUserId = @UserId
)";
        }

        // Whether the records-manager override (edit, delete, disposal status,
        // attachments on someone else's record) applies to this record: only a
        // ManageRecords holder, and only inside their own division. The
        // record's creator is allowed separately (RecordAttachmentAccess).
        public static bool ManagesDivisionOf(bool canManage, string? userDepartment, string? recordDepartment) =>
            canManage
            && !string.IsNullOrWhiteSpace(userDepartment)
            && !string.IsNullOrWhiteSpace(recordDepartment)
            && string.Equals(userDepartment.Trim(), recordDepartment.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
