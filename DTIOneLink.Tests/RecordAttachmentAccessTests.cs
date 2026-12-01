using DTIOneLink.Services;

namespace DTIOneLink.Tests;

// RecordsController talks to SQL Server directly (no EF, decision 8), and
// the test suite's own CustomWebApplicationFactory deliberately points
// that connection at an unreachable address so a raw-SQL controller fails
// fast instead of silently hitting a real database — the same reason
// RecordsDispositionTests.cs tests RecordDisposalWorkflow directly instead
// of RecordsController. The scoping rule for edit/delete/disposal/
// attachment upload-and-delete (RecordAttachmentAccess.CanManage) is the
// part of this that's actually unit-testable without a live SQL Server:
// the record's own creator, OR a records manager/approver — additive, not
// exclusive. Same rule CanEditRow and CanDisposeRow already use (this is
// their shared implementation).
//
// Restored 2026-11-05: commit fd46666 (2026-10-31) dropped the manager
// override entirely (and rewrote this exact file to match) while fixing
// an unrelated, narrower bug — see RecordsController.VisibilityClause's
// own comment for the full history. These tests restore coverage for the
// override, not just the creator-only case.
//
// Read access (DownloadAttachment, FileBrowser) reuses VisibilityClause's
// own SQL fragment by direct call, not a re-implementation — so it cannot
// drift from the table view's own visibility by construction, and has no
// separate logic of its own to unit-test.
public class RecordAttachmentAccessTests
{
    [Fact]
    public void CanManage_RecordsOwnCreator_Allowed()
    {
        Assert.True(RecordAttachmentAccess.CanManage(recordCreatedByUserId: 1, userId: 1, userCanManage: false));
    }

    [Fact]
    public void CanManage_SomeoneElsesRecord_NonManager_Denied()
    {
        Assert.False(RecordAttachmentAccess.CanManage(recordCreatedByUserId: 999, userId: 1, userCanManage: false));
    }

    [Fact]
    public void CanManage_SomeoneElsesRecord_Manager_Allowed()
    {
        // A records manager (Admin, ManageRecords) or approver (SuperAdmin,
        // ApproveRecords) can manage a record someone else logged — the
        // entire point of those two permissions existing.
        Assert.True(RecordAttachmentAccess.CanManage(recordCreatedByUserId: 999, userId: 1, userCanManage: true));
    }

    [Fact]
    public void CanManage_LegacyRecordWithNoStoredOwner_NonManager_Denied()
    {
        // A record logged before CreatedByUserId existed has a null owner —
        // its own (non-existent) creator can never match, same as before.
        Assert.False(RecordAttachmentAccess.CanManage(recordCreatedByUserId: null, userId: 1, userCanManage: false));
    }

    [Fact]
    public void CanManage_LegacyRecordWithNoStoredOwner_Manager_Allowed()
    {
        // The manager override doesn't care who (if anyone) the owner is —
        // a manager can now also claim/fix a legacy orphaned record that
        // was previously untouchable by anyone.
        Assert.True(RecordAttachmentAccess.CanManage(recordCreatedByUserId: null, userId: 1, userCanManage: true));
    }
}
