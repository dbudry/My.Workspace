using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace My.DAL.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmFollowMentionsThreadingStageColorAndExpectedRevenue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CrmFollowPersonalDefault",
                table: "UserSettings",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CrmNotifyOnFollowedActivity",
                table: "UserSettings",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ExpectedRevenue",
                table: "Potentials",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ExpectedRevenueIsManual",
                table: "Potentials",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ColorHex",
                table: "CrmStages",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StaleDaysOverride",
                table: "CrmStages",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NeedsAttention",
                table: "CrmDiscussions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ParentCrmDiscussionId",
                table: "CrmDiscussions",
                type: "nvarchar(450)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CrmDiscussionMentions",
                columns: table => new
                {
                    CrmDiscussionId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ViewedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmDiscussionMentions", x => new { x.CrmDiscussionId, x.UserId });
                    table.ForeignKey(
                        name: "FK_CrmDiscussionMentions_CrmDiscussions_CrmDiscussionId",
                        column: x => x.CrmDiscussionId,
                        principalTable: "CrmDiscussions",
                        principalColumn: "CrmDiscussionId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CrmFollows",
                columns: table => new
                {
                    PotentialId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    IsFollowing = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmFollows", x => new { x.PotentialId, x.UserId });
                    table.ForeignKey(
                        name: "FK_CrmFollows_Potentials_PotentialId",
                        column: x => x.PotentialId,
                        principalTable: "Potentials",
                        principalColumn: "PotentialId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CrmDiscussions_ParentCrmDiscussionId",
                table: "CrmDiscussions",
                column: "ParentCrmDiscussionId");

            migrationBuilder.AddForeignKey(
                name: "FK_CrmDiscussions_CrmDiscussions_ParentCrmDiscussionId",
                table: "CrmDiscussions",
                column: "ParentCrmDiscussionId",
                principalTable: "CrmDiscussions",
                principalColumn: "CrmDiscussionId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CrmDiscussions_CrmDiscussions_ParentCrmDiscussionId",
                table: "CrmDiscussions");

            migrationBuilder.DropTable(
                name: "CrmDiscussionMentions");

            migrationBuilder.DropTable(
                name: "CrmFollows");

            migrationBuilder.DropIndex(
                name: "IX_CrmDiscussions_ParentCrmDiscussionId",
                table: "CrmDiscussions");

            migrationBuilder.DropColumn(
                name: "CrmFollowPersonalDefault",
                table: "UserSettings");

            migrationBuilder.DropColumn(
                name: "CrmNotifyOnFollowedActivity",
                table: "UserSettings");

            migrationBuilder.DropColumn(
                name: "ExpectedRevenue",
                table: "Potentials");

            migrationBuilder.DropColumn(
                name: "ExpectedRevenueIsManual",
                table: "Potentials");

            migrationBuilder.DropColumn(
                name: "ColorHex",
                table: "CrmStages");

            migrationBuilder.DropColumn(
                name: "StaleDaysOverride",
                table: "CrmStages");

            migrationBuilder.DropColumn(
                name: "NeedsAttention",
                table: "CrmDiscussions");

            migrationBuilder.DropColumn(
                name: "ParentCrmDiscussionId",
                table: "CrmDiscussions");
        }
    }
}
