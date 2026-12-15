using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace My.DAL.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPotentialNextActionLostReasonSourceAndStageChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LostReason",
                table: "Potentials",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NextAction",
                table: "Potentials",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextActionDue",
                table: "Potentials",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "Potentials",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PotentialStageChanges",
                columns: table => new
                {
                    PotentialStageChangeId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PotentialId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    FromStageName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    ToStageName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ChangedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ChangedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PotentialStageChanges", x => x.PotentialStageChangeId);
                    table.ForeignKey(
                        name: "FK_PotentialStageChanges_Potentials_PotentialId",
                        column: x => x.PotentialId,
                        principalTable: "Potentials",
                        principalColumn: "PotentialId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PotentialStageChanges_PotentialId",
                table: "PotentialStageChanges",
                column: "PotentialId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PotentialStageChanges");

            migrationBuilder.DropColumn(
                name: "LostReason",
                table: "Potentials");

            migrationBuilder.DropColumn(
                name: "NextAction",
                table: "Potentials");

            migrationBuilder.DropColumn(
                name: "NextActionDue",
                table: "Potentials");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "Potentials");
        }
    }
}
