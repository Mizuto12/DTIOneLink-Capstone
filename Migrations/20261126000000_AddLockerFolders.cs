using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using DTIOneLink.Data;

#nullable disable

namespace DTIOneLink.Migrations
{
    // Real backend for the "Digital Locker" personal-folder feature (the
    // prototype's version was client-side only, localStorage, no server
    // data model). Folders are a per-user organizational layer on top of
    // existing RecordAttachments — they never replace or bypass the real
    // Records access/visibility rules, and deleting a folder only unfiles
    // its attachments (RecordAttachmentAccess.CanManage still governs who
    // may attach/remove a file in the first place).
    // Raw SQL, same as every other Records-adjacent table (Records itself
    // is not part of the EF model — see AddRecordAttachments).
    [DbContext(typeof(AppDbContext))]
    [Migration("20261126000000_AddLockerFolders")]
    /// <inheritdoc />
    public partial class AddLockerFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID(N'dbo.LockerFolderAssignments', N'U') IS NOT NULL
    DROP TABLE dbo.LockerFolderAssignments;
IF OBJECT_ID(N'dbo.LockerFolders', N'U') IS NOT NULL
    DROP TABLE dbo.LockerFolders;");
        }
    }
}
