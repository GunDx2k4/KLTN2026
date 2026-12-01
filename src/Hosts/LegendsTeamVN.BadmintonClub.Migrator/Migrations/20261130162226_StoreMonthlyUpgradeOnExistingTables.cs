using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations
{
    /// <inheritdoc />
    public partial class StoreMonthlyUpgradeOnExistingTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "monthly_upgrade_decided_at",
                table: "group_member",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "monthly_upgrade_decided_by",
                table: "group_member",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "monthly_upgrade_rejection_reason",
                table: "group_member",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "monthly_upgrade_request_id",
                table: "group_member",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "monthly_upgrade_requested_at",
                table: "group_member",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "monthly_upgrade_requested_by_member",
                table: "group_member",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "monthly_upgrade_status",
                table: "group_member",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "monthly_upgrade_minimum_reputation",
                table: "club_group",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "monthly_upgrade_minimum_sessions",
                table: "club_group",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_group_member_id_group_monthly_upgrade_status_monthly_upgrad~",
                table: "group_member",
                columns: new[] { "id_group", "monthly_upgrade_status", "monthly_upgrade_requested_at", "id_member" },
                filter: "monthly_upgrade_status = 1 AND NOT \"IsDeleted\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_group_member_id_group_monthly_upgrade_status_monthly_upgrad~",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_decided_at",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_decided_by",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_rejection_reason",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_request_id",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_requested_at",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_requested_by_member",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_status",
                table: "group_member");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_minimum_reputation",
                table: "club_group");

            migrationBuilder.DropColumn(
                name: "monthly_upgrade_minimum_sessions",
                table: "club_group");
        }
    }
}
