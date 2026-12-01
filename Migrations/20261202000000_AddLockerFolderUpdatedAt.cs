using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using DTIOneLink.Data;

#nullable disable

namespace DTIOneLink.Migrations
{
    // "Date modified" for Digital Locker folders: set when a folder is renamed
    // or a file enters or leaves it. Nullable, with no data rewritten: a
    // folder never changed since it was made shows its CreatedAt.
    // Raw SQL, like AddLockerFolders (these tables are not in the EF model).
    [DbContext(typeof(AppDbContext))]
    [Migration("20261202000000_AddLockerFolderUpdatedAt")]
    /// <inheritdoc />
    public partial class AddLockerFolderUpdatedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH(N'dbo.LockerFolders', N'UpdatedAt') IS NULL
    ALTER TABLE dbo.LockerFolders ADD UpdatedAt datetime2 NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH(N'dbo.LockerFolders', N'UpdatedAt') IS NOT NULL
    ALTER TABLE dbo.LockerFolders DROP COLUMN UpdatedAt;");
        }
    }
}
