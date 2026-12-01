using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DTIOneLink.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskSubmissionResult : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nullable, no default — every existing submission simply has
            // no Result until someone submits a new one with it filled in.
            // Nothing to backfill: unlike TaskItem.Weight (where a default
            // of anything other than the old behavior would have silently
            // changed every existing task's calculated progress), a missing
            // Result here has no downstream calculation depending on it —
            // it's purely informational.
            migrationBuilder.AddColumn<string>(
                name: "Result",
                table: "TaskSubmissions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Result",
                table: "TaskSubmissions");
        }
    }
}
