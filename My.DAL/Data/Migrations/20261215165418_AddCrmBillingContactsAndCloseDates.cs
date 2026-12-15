using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace My.DAL.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmBillingContactsAndCloseDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DepartmentId",
                table: "Potentials",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BillingProfiles",
                columns: table => new
                {
                    BillingProfileId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PotentialId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    PoNumber = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    InvoicingMethod = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    BillableContactName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    BillableContactEmail = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    BillableContactPhone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    ReadinessOverride = table.Column<bool>(type: "bit", nullable: false),
                    OverrideReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    OverriddenByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    OverriddenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingProfiles", x => x.BillingProfileId);
                });

            migrationBuilder.CreateTable(
                name: "PotentialContacts",
                columns: table => new
                {
                    PotentialId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ContactId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PotentialContacts", x => new { x.PotentialId, x.ContactId });
                    table.ForeignKey(
                        name: "FK_PotentialContacts_Potentials_PotentialId",
                        column: x => x.PotentialId,
                        principalTable: "Potentials",
                        principalColumn: "PotentialId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "BillingDocuments",
                columns: table => new
                {
                    BillingDocumentId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    BillingProfileId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    IsSigned = table.Column<bool>(type: "bit", nullable: false),
                    OriginalFileName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    MimeType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SizeBytes = table.Column<int>(type: "int", nullable: false),
                    DriveFileId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    UploadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UploadedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingDocuments", x => x.BillingDocumentId);
                    table.ForeignKey(
                        name: "FK_BillingDocuments_BillingProfiles_BillingProfileId",
                        column: x => x.BillingProfileId,
                        principalTable: "BillingProfiles",
                        principalColumn: "BillingProfileId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "BillingScheduleItems",
                columns: table => new
                {
                    BillingScheduleItemId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    BillingProfileId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ExpectedDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpectedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Milestone = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingScheduleItems", x => x.BillingScheduleItemId);
                    table.ForeignKey(
                        name: "FK_BillingScheduleItems_BillingProfiles_BillingProfileId",
                        column: x => x.BillingProfileId,
                        principalTable: "BillingProfiles",
                        principalColumn: "BillingProfileId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingDocuments_BillingProfileId",
                table: "BillingDocuments",
                column: "BillingProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingProfiles_PotentialId",
                table: "BillingProfiles",
                column: "PotentialId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingScheduleItems_BillingProfileId",
                table: "BillingScheduleItems",
                column: "BillingProfileId");

            // Potentials created before the Expected Revenue column existed have NULL there, so the
            // dashboard, report and form showed blank or zero. Fill every non-manual row with
            // Amount x Probability / 100 (ROUND on decimal rounds half away from zero, like the app).
            migrationBuilder.Sql(@"
UPDATE Potentials
SET ExpectedRevenue = ROUND(ISNULL(Amount, 0) * Probability / 100.0, 2)
WHERE ExpectedRevenueIsManual = 0
  AND ExpectedRevenue IS NULL;");

            // New "Billable" outcome, placed right after Closed Won. Skipped when a Billable stage exists.
            migrationBuilder.Sql(@"
IF NOT EXISTS (SELECT 1 FROM CrmStages WHERE Outcome = 'Billable')
BEGIN
    DECLARE @wonOrder int = (SELECT TOP 1 SortOrder FROM CrmStages WHERE Outcome = 'Closed Won' ORDER BY SortOrder DESC);
    IF @wonOrder IS NOT NULL
    BEGIN
        UPDATE CrmStages SET SortOrder = SortOrder + 1 WHERE SortOrder > @wonOrder;
        INSERT INTO CrmStages (CrmStageId, Name, DefaultProbability, Outcome, SortOrder, StaleDaysOverride, ColorHex)
        VALUES ('11150000-0000-4000-8000-000000000008', 'Billable', 100, 'Billable', @wonOrder + 1, NULL, NULL);
    END
END");
            // Existing Closed Won potentials stay in Closed Won. None has billing details yet, so none is ready;
            // each moves to Billable when its billing readiness is complete.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The expected-revenue backfill is data only: the previous NULLs are not recoverable and are recomputed anyway.
            migrationBuilder.Sql(@"
DECLARE @billable nvarchar(450) = (SELECT TOP 1 CrmStageId FROM CrmStages WHERE CrmStageId = '11150000-0000-4000-8000-000000000008');
DECLARE @won nvarchar(450) = (SELECT TOP 1 CrmStageId FROM CrmStages WHERE Outcome = 'Closed Won' ORDER BY SortOrder);
IF @billable IS NOT NULL AND @won IS NOT NULL
BEGIN
    UPDATE Potentials SET CrmStageId = @won WHERE CrmStageId = @billable;
    DECLARE @order int = (SELECT SortOrder FROM CrmStages WHERE CrmStageId = @billable);
    DELETE FROM CrmStages WHERE CrmStageId = @billable;
    UPDATE CrmStages SET SortOrder = SortOrder - 1 WHERE SortOrder > @order;
END");

            migrationBuilder.DropTable(
                name: "BillingDocuments");

            migrationBuilder.DropTable(
                name: "BillingScheduleItems");

            migrationBuilder.DropTable(
                name: "PotentialContacts");

            migrationBuilder.DropTable(
                name: "BillingProfiles");

            migrationBuilder.DropColumn(
                name: "DepartmentId",
                table: "Potentials");
        }
    }
}
