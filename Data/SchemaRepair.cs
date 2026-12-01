using Microsoft.EntityFrameworkCore;

namespace DTIOneLink.Data
{
    // Fallback for when the startup migration fails on the hosted database
    // (e.g. its migration history doesn't match its tables). Adds whatever the
    // AddTaskAssignmentReassignedFrom and AddAccountSecurityAndEmail
    // migrations would have, matching them exactly. Every step checks first,
    // so it is safe to run on a database that already has some or all of it.
    public static class SchemaRepair
    {
        public static async Task EnsureLatestSchemaAsync(AppDbContext db)
        {
            // AddTaskAssignmentReassignedFrom
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.TaskAssignments', N'ReassignedFromUserId') IS NULL
    ALTER TABLE dbo.TaskAssignments ADD ReassignedFromUserId int NULL;");

            await db.Database.ExecuteSqlRawAsync(@"
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskAssignments_ReassignedFromUserId'
               AND object_id = OBJECT_ID(N'dbo.TaskAssignments'))
    CREATE INDEX IX_TaskAssignments_ReassignedFromUserId ON dbo.TaskAssignments (ReassignedFromUserId);
IF OBJECT_ID(N'dbo.FK_TaskAssignments_Users_ReassignedFromUserId', N'F') IS NULL
    ALTER TABLE dbo.TaskAssignments ADD CONSTRAINT FK_TaskAssignments_Users_ReassignedFromUserId
        FOREIGN KEY (ReassignedFromUserId) REFERENCES dbo.Users (Id);");

            // AddAccountSecurityAndEmail
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.Users', N'EmailConfirmed') IS NULL
    ALTER TABLE dbo.Users ADD EmailConfirmed bit NOT NULL CONSTRAINT DF_Users_EmailConfirmed DEFAULT CAST(0 AS bit);
IF COL_LENGTH(N'dbo.Users', N'FailedLoginCount') IS NULL
    ALTER TABLE dbo.Users ADD FailedLoginCount int NOT NULL CONSTRAINT DF_Users_FailedLoginCount DEFAULT 0;
IF COL_LENGTH(N'dbo.Users', N'LockoutEndUtc') IS NULL
    ALTER TABLE dbo.Users ADD LockoutEndUtc datetime2 NULL;
IF COL_LENGTH(N'dbo.Users', N'MustChangePassword') IS NULL
    ALTER TABLE dbo.Users ADD MustChangePassword bit NOT NULL CONSTRAINT DF_Users_MustChangePassword DEFAULT CAST(0 AS bit);
IF COL_LENGTH(N'dbo.Users', N'SecurityStamp') IS NULL
    ALTER TABLE dbo.Users ADD SecurityStamp nvarchar(64) NOT NULL CONSTRAINT DF_Users_SecurityStamp DEFAULT N'';");

            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.EmailOutbox', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.EmailOutbox (
        Id               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_EmailOutbox PRIMARY KEY,
        ToEmail          nvarchar(256) NOT NULL,
        ToName           nvarchar(200) NOT NULL,
        Subject          nvarchar(200) NOT NULL,
        TextBody         nvarchar(max) NOT NULL,
        HtmlBody         nvarchar(max) NOT NULL,
        CreatedAtUtc     datetime2     NOT NULL,
        NextAttemptAtUtc datetime2     NOT NULL,
        Attempts         int           NOT NULL,
        SentAtUtc        datetime2     NULL,
        LastError        nvarchar(500) NULL
    );
    CREATE INDEX IX_EmailOutbox_SentAtUtc_NextAttemptAtUtc ON dbo.EmailOutbox (SentAtUtc, NextAttemptAtUtc);
END

IF OBJECT_ID(N'dbo.OneTimeCodes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OneTimeCodes (
        Id             int IDENTITY(1,1) NOT NULL CONSTRAINT PK_OneTimeCodes PRIMARY KEY,
        UserId         int          NOT NULL,
        Purpose        int          NOT NULL,
        CodeHash       nvarchar(64) NOT NULL,
        CreatedAtUtc   datetime2    NOT NULL,
        ExpiresAtUtc   datetime2    NOT NULL,
        FailedAttempts int          NOT NULL,
        ConsumedAtUtc  datetime2    NULL,
        CONSTRAINT FK_OneTimeCodes_Users_UserId
            FOREIGN KEY (UserId) REFERENCES dbo.Users (Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_OneTimeCodes_UserId_Purpose_CreatedAtUtc ON dbo.OneTimeCodes (UserId, Purpose, CreatedAtUtc);
END");

            // AddUserLastLogin
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.Users', N'LastLoginAtUtc') IS NULL
    ALTER TABLE dbo.Users ADD LastLoginAtUtc datetime2 NULL;
IF COL_LENGTH(N'dbo.Users', N'LastLogoutAtUtc') IS NULL
    ALTER TABLE dbo.Users ADD LastLogoutAtUtc datetime2 NULL;
IF COL_LENGTH(N'dbo.Users', N'LastSeenAtUtc') IS NULL
    ALTER TABLE dbo.Users ADD LastSeenAtUtc datetime2 NULL;");

            // AddTimeLogs
            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.TimeLogs', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TimeLogs (
        Id         int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TimeLogs PRIMARY KEY,
        UserId     int       NOT NULL,
        TimeInUtc  datetime2 NOT NULL,
        TimeOutUtc datetime2 NULL,
        CONSTRAINT FK_TimeLogs_Users_UserId
            FOREIGN KEY (UserId) REFERENCES dbo.Users (Id)
    );
    CREATE INDEX IX_TimeLogs_UserId_TimeInUtc ON dbo.TimeLogs (UserId, TimeInUtc);
END");

            // RelaxRecordsChoiceConstraints — also missing from this file
            // (found during the 2026-10-28 audit). The original CHECK
            // constraints only allowed the old dropdown values
            // (Physical/Digital etc.); the Records form has long since
            // moved to DTI's actual masterlist choices. On a database still
            // holding the old constraints, every record save with a
            // current-era choice fails with SQL error 547. Only touches a
            // constraint that still has the old wording, so it's a no-op
            // once the real migration (or this patch) has already run.
            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.Records', N'U') IS NOT NULL
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Records_Medium' AND definition LIKE N'%Digital%')
    BEGIN
        ALTER TABLE dbo.Records DROP CONSTRAINT CK_Records_Medium;
        ALTER TABLE dbo.Records WITH CHECK ADD CONSTRAINT CK_Records_Medium
            CHECK (LEN(LTRIM(RTRIM(Medium))) > 0);
    END
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Records_Filing' AND definition LIKE N'%Alphabetical%')
    BEGIN
        ALTER TABLE dbo.Records DROP CONSTRAINT CK_Records_Filing;
        ALTER TABLE dbo.Records WITH CHECK ADD CONSTRAINT CK_Records_Filing
            CHECK (LEN(LTRIM(RTRIM(FilingSystem))) > 0);
    END
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Records_Access' AND definition LIKE N'%Confidential%')
    BEGIN
        ALTER TABLE dbo.Records DROP CONSTRAINT CK_Records_Access;
        ALTER TABLE dbo.Records WITH CHECK ADD CONSTRAINT CK_Records_Access
            CHECK (LEN(LTRIM(RTRIM(AccessControl))) > 0);
    END
END");

            // AddRecordMasterlists
            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.RecordMasterlists', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RecordMasterlists (
        MasterlistId       int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecordMasterlists PRIMARY KEY,
        CreatedByUserId    int            NOT NULL,
        OwningDepartment   nvarchar(50)   NULL,
        CreatedAt          datetime2      NOT NULL CONSTRAINT DF_RecordMasterlists_CreatedAt DEFAULT SYSUTCDATETIME(),
        RecordCount        int            NOT NULL,
        FileName           nvarchar(200)  NOT NULL,
        FileContent        varbinary(max) NOT NULL,
        PreparedByName     nvarchar(100)  NOT NULL CONSTRAINT DF_RecordMasterlists_PreparedByName DEFAULT N'',
        PreparedByPosition nvarchar(100)  NOT NULL CONSTRAINT DF_RecordMasterlists_PreparedByPosition DEFAULT N'',
        ReviewedByName     nvarchar(100)  NOT NULL CONSTRAINT DF_RecordMasterlists_ReviewedByName DEFAULT N'',
        ReviewedByPosition nvarchar(100)  NOT NULL CONSTRAINT DF_RecordMasterlists_ReviewedByPosition DEFAULT N'',
        NotedByName        nvarchar(100)  NOT NULL CONSTRAINT DF_RecordMasterlists_NotedByName DEFAULT N'',
        NotedByPosition    nvarchar(100)  NOT NULL CONSTRAINT DF_RecordMasterlists_NotedByPosition DEFAULT N'',
        CONSTRAINT FK_RecordMasterlists_Users_CreatedByUserId
            FOREIGN KEY (CreatedByUserId) REFERENCES dbo.Users (Id) ON DELETE NO ACTION
    );
    CREATE INDEX IX_RecordMasterlists_CreatedByUserId ON dbo.RecordMasterlists (CreatedByUserId);
END

IF COL_LENGTH(N'dbo.Records', N'MasterlistId') IS NULL
    ALTER TABLE dbo.Records ADD MasterlistId int NULL;");

            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.FK_Records_RecordMasterlists_MasterlistId', N'F') IS NULL
    ALTER TABLE dbo.Records WITH CHECK ADD CONSTRAINT FK_Records_RecordMasterlists_MasterlistId
        FOREIGN KEY (MasterlistId) REFERENCES dbo.RecordMasterlists (MasterlistId) ON DELETE NO ACTION;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Records_MasterlistId' AND object_id = OBJECT_ID(N'dbo.Records'))
    CREATE INDEX IX_Records_MasterlistId ON dbo.Records (MasterlistId);");

            // AddUserRememberMeToken
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.Users', N'RememberTokenHash') IS NULL
    ALTER TABLE dbo.Users ADD RememberTokenHash nvarchar(64) NULL;
IF COL_LENGTH(N'dbo.Users', N'RememberTokenExpiresUtc') IS NULL
    ALTER TABLE dbo.Users ADD RememberTokenExpiresUtc datetime2 NULL;");

            // AddUserAccountActivation — grandfather existing accounts the
            // same way the EF migration does, so a deploy that hits this
            // fallback path doesn't lock everyone out.
            //
            // The ADD and the UPDATE that references the new column must be
            // separate batches (separate ExecuteSqlRawAsync calls): SQL
            // Server binds column references for an entire batch — even
            // inside an IF block that isn't taken — before executing any of
            // it, against the schema as it stood before the batch started.
            // Combined in one batch (as this used to be), the UPDATE's
            // reference to ActivatedAtUtc fails with "Invalid column name"
            // on the very run that's adding it, which is exactly the run
            // that needs it to succeed.
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.Users', N'ActivatedAtUtc') IS NULL
    ALTER TABLE dbo.Users ADD ActivatedAtUtc datetime2 NULL;");
            await db.Database.ExecuteSqlRawAsync(@"
UPDATE dbo.Users SET ActivatedAtUtc = CreatedAt WHERE ActivatedAtUtc IS NULL;");

            // RenameRecordStatusValues — also missing from this file (found
            // during the 2026-10-28 audit). RecordsController's current
            // code only ever writes/filters on the new vocabulary
            // ('Retention'/'Disposal'); on a database that never ran this
            // rename, any row still holding the old literal values
            // ('Active'/'ForDisposal') doesn't error, it just silently
            // stops matching every status filter and becomes invisible.
            // The UPDATE only touches rows still holding an old value, so
            // it's a no-op once they've been renamed.
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.Records', N'RecordStatus') IS NOT NULL
    UPDATE dbo.Records
    SET RecordStatus = CASE RecordStatus
        WHEN N'Active'      THEN N'Retention'
        WHEN N'ForDisposal' THEN N'Disposal'
        ELSE RecordStatus
    END
    WHERE RecordStatus IN (N'Active', N'ForDisposal');");
            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.DF_Records_RecordStatus', N'D') IS NOT NULL
    ALTER TABLE dbo.Records DROP CONSTRAINT DF_Records_RecordStatus;");
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.Records', N'RecordStatus') IS NOT NULL
   AND OBJECT_ID(N'dbo.DF_Records_RecordStatus', N'D') IS NULL
    ALTER TABLE dbo.Records ADD CONSTRAINT DF_Records_RecordStatus
        DEFAULT N'Retention' FOR RecordStatus;");

            // AddRecordAttachments
            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.RecordAttachments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RecordAttachments (
        Id               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecordAttachments PRIMARY KEY,
        RecordId         int            NOT NULL,
        FileName         nvarchar(260)  NOT NULL,
        StoredFileName   nvarchar(100)  NOT NULL,
        ContentType      nvarchar(100)  NULL,
        FileSizeBytes    bigint         NOT NULL,
        UploadedByUserId int            NULL,
        UploadedAt       datetime2      NOT NULL CONSTRAINT DF_RecordAttachments_UploadedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_RecordAttachments_Records_RecordId
            FOREIGN KEY (RecordId) REFERENCES dbo.Records (RecordId) ON DELETE CASCADE,
        CONSTRAINT FK_RecordAttachments_Users_UploadedByUserId
            FOREIGN KEY (UploadedByUserId) REFERENCES dbo.Users (Id) ON DELETE NO ACTION
    );
    CREATE INDEX IX_RecordAttachments_RecordId ON dbo.RecordAttachments (RecordId);
END");

            // AddRecordDispositionEvents
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.Records', N'RecordStatus') IS NOT NULL
    ALTER TABLE dbo.Records ALTER COLUMN RecordStatus nvarchar(30) NOT NULL;

IF OBJECT_ID(N'dbo.RecordDispositionEvents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RecordDispositionEvents (
        Id                 int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecordDispositionEvents PRIMARY KEY,
        RecordId           int           NOT NULL,
        EventType          nvarchar(30)  NOT NULL,
        OccurredAt         datetime2     NOT NULL CONSTRAINT DF_RecordDispositionEvents_OccurredAt DEFAULT SYSUTCDATETIME(),
        ActorUserId        int           NOT NULL,
        AuthorityReference nvarchar(200) NULL,
        Notes              nvarchar(1000) NULL,
        AttachmentId       int           NULL,
        CONSTRAINT FK_RecordDispositionEvents_Records_RecordId
            FOREIGN KEY (RecordId) REFERENCES dbo.Records (RecordId) ON DELETE CASCADE,
        CONSTRAINT FK_RecordDispositionEvents_Users_ActorUserId
            FOREIGN KEY (ActorUserId) REFERENCES dbo.Users (Id) ON DELETE NO ACTION
    );
    CREATE INDEX IX_RecordDispositionEvents_RecordId ON dbo.RecordDispositionEvents (RecordId, OccurredAt);
END");

            // AddTaskRecurrence — this one was missing from this file
            // entirely (found during the 2026-10-28 full-system audit): on
            // a database whose migration history doesn't include it, every
            // query against TaskItems (EF includes every mapped scalar
            // property in its generated SQL) fails with "Invalid column
            // name 'Recurrence'" — the same failure class as the
            // ActivatedAtUtc incident, but on the app's primary entity.
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.TaskItems', N'Recurrence') IS NULL
    ALTER TABLE dbo.TaskItems ADD Recurrence nvarchar(20) NULL;");

            // AddLockerFolders — matches the migration of the same name exactly.
            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.LockerFolders', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LockerFolders (
        Id        int IDENTITY(1,1) NOT NULL CONSTRAINT PK_LockerFolders PRIMARY KEY,
        UserId    int           NOT NULL,
        Name      nvarchar(100) NOT NULL,
        CreatedAt datetime2     NOT NULL CONSTRAINT DF_LockerFolders_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_LockerFolders_Users_UserId
            FOREIGN KEY (UserId) REFERENCES dbo.Users (Id) ON DELETE NO ACTION
    );
    CREATE UNIQUE INDEX IX_LockerFolders_UserId_Name ON dbo.LockerFolders (UserId, Name);
END

IF OBJECT_ID(N'dbo.LockerFolderAssignments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LockerFolderAssignments (
        Id           int IDENTITY(1,1) NOT NULL CONSTRAINT PK_LockerFolderAssignments PRIMARY KEY,
        UserId       int NOT NULL,
        AttachmentId int NOT NULL,
        FolderId     int NOT NULL,
        CONSTRAINT FK_LockerFolderAssignments_Users_UserId
            FOREIGN KEY (UserId) REFERENCES dbo.Users (Id) ON DELETE NO ACTION,
        CONSTRAINT FK_LockerFolderAssignments_RecordAttachments_AttachmentId
            FOREIGN KEY (AttachmentId) REFERENCES dbo.RecordAttachments (Id) ON DELETE CASCADE,
        CONSTRAINT FK_LockerFolderAssignments_LockerFolders_FolderId
            FOREIGN KEY (FolderId) REFERENCES dbo.LockerFolders (Id) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX IX_LockerFolderAssignments_UserId_AttachmentId ON dbo.LockerFolderAssignments (UserId, AttachmentId);
END");

            // AddLockerFolderUpdatedAt
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.LockerFolders', N'UpdatedAt') IS NULL
    ALTER TABLE dbo.LockerFolders ADD UpdatedAt datetime2 NULL;");

            // AddTaskReviewDueDate
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.TaskItems', N'ReviewDueDate') IS NULL
    ALTER TABLE dbo.TaskItems ADD ReviewDueDate datetime2 NULL;");

            // AddTaskChecklistAndRequiresReview — default TRUE, not the bit
            // default of 0: every task that already exists keeps requiring
            // review exactly as it does today.
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.TaskItems', N'RequiresReview') IS NULL
    ALTER TABLE dbo.TaskItems ADD RequiresReview bit NOT NULL DEFAULT 1;

IF OBJECT_ID(N'dbo.TaskChecklistItems', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskChecklistItems (
        Id               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskChecklistItems PRIMARY KEY,
        TaskAssignmentId int           NOT NULL,
        Label            nvarchar(200) NOT NULL,
        Weight           int           NOT NULL,
        IsDone           bit           NOT NULL,
        DoneAt           datetime2     NULL,
        CONSTRAINT FK_TaskChecklistItems_TaskAssignments_TaskAssignmentId
            FOREIGN KEY (TaskAssignmentId) REFERENCES dbo.TaskAssignments (Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_TaskChecklistItems_TaskAssignmentId ON dbo.TaskChecklistItems (TaskAssignmentId);
END");

            // AddTaskAssignmentAndSubmissionRowVersion — optimistic-
            // concurrency tokens closing a double-submission/double-review
            // race (found during the 2026-10-28 audit): two requests
            // racing on the same TaskAssignment/TaskSubmission (a Review
            // decision landing mid-SubmitProof, two reviewers, two tabs)
            // could otherwise both pass their own status checks and both
            // save, one silently clobbering the other. A plain stamped
            // varbinary column (not a native ROWVERSION — see
            // TaskAssignment.RowVersion's comment for why), so existing
            // rows just get an empty default, same as the migration.
            await db.Database.ExecuteSqlRawAsync(@"
IF COL_LENGTH(N'dbo.TaskAssignments', N'RowVersion') IS NULL
    ALTER TABLE dbo.TaskAssignments ADD RowVersion varbinary(max) NOT NULL DEFAULT 0x;
IF COL_LENGTH(N'dbo.TaskSubmissions', N'RowVersion') IS NULL
    ALTER TABLE dbo.TaskSubmissions ADD RowVersion varbinary(max) NOT NULL DEFAULT 0x;");

            // AddUsersEmailUniqueIndex — closes a duplicate-account race in
            // UserManagementController.Create (found during the 2026-10-28
            // audit): nothing stopped two near-simultaneous Create calls for
            // the same email both passing the pre-check and both inserting.
            // Narrows Email to nvarchar(450) first (required to index it —
            // SQL Server can't index a MAX column); safe here since nothing
            // in the app ever writes an email anywhere near that long.
            // Deliberately placed LAST in this file: unlike every patch
            // above, this one can genuinely fail on a database that already
            // has duplicate emails (confirmed none exist in production as
            // of 2026-10-29, but SchemaRepair runs on every failed-migration
            // boot, and a thrown exception here must never block the other,
            // more critical patches above it from applying first.
            await db.Database.ExecuteSqlRawAsync(@"
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Users_Email' AND object_id = OBJECT_ID(N'dbo.Users'))
BEGIN
    DECLARE @df sysname;
    SELECT @df = d.name FROM sys.default_constraints d
        JOIN sys.columns c ON d.parent_column_id = c.column_id AND d.parent_object_id = c.object_id
        WHERE d.parent_object_id = OBJECT_ID(N'dbo.Users') AND c.name = N'Email';
    IF @df IS NOT NULL EXEC('ALTER TABLE dbo.Users DROP CONSTRAINT [' + @df + ']');

    ALTER TABLE dbo.Users ALTER COLUMN Email nvarchar(450) NOT NULL;
    CREATE UNIQUE INDEX IX_Users_Email ON dbo.Users (Email);
END");
        }
    }
}
