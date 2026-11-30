using AdRackHub.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdRackHub.Data.Migrations
{
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261130053000_AddDriverNoteIssues")]
    public class AddDriverNoteIssues : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DriverNoteIssues",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PublishedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CoveredThroughLogId = table.Column<int>(type: "int", nullable: false),
                    PublishedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverNoteIssues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DriverNoteIssueLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DriverNoteIssueId = table.Column<int>(type: "int", nullable: false),
                    ChangeLogId = table.Column<int>(type: "int", nullable: false),
                    Included = table.Column<bool>(type: "bit", nullable: false),
                    Routes = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    DateText = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Text = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverNoteIssueLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DriverNoteIssueLines_DriverNoteIssues_DriverNoteIssueId",
                        column: x => x.DriverNoteIssueId,
                        principalTable: "DriverNoteIssues",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DriverNoteIssues_PublishedAt",
                table: "DriverNoteIssues",
                column: "PublishedAt");

            migrationBuilder.CreateIndex(
                name: "IX_DriverNoteIssueLines_ChangeLogId",
                table: "DriverNoteIssueLines",
                column: "ChangeLogId");

            migrationBuilder.CreateIndex(
                name: "IX_DriverNoteIssueLines_DriverNoteIssueId",
                table: "DriverNoteIssueLines",
                column: "DriverNoteIssueId");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "DriverNoteIssueLines");
            migrationBuilder.DropTable(name: "DriverNoteIssues");
        }
    }
}
