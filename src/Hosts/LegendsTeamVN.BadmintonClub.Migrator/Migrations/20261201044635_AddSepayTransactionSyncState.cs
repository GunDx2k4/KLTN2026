using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations.BadmintonDb
{
    /// <inheritdoc />
    public partial class AddSepayTransactionSyncState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastSyncError",
                table: "club_sepay_connection",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncStatus",
                table: "club_sepay_connection",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSyncedAt",
                table: "club_sepay_connection",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastSyncedTransactionsCount",
                table: "club_sepay_connection",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastSyncError",
                table: "club_sepay_connection");

            migrationBuilder.DropColumn(
                name: "LastSyncStatus",
                table: "club_sepay_connection");

            migrationBuilder.DropColumn(
                name: "LastSyncedAt",
                table: "club_sepay_connection");

            migrationBuilder.DropColumn(
                name: "LastSyncedTransactionsCount",
                table: "club_sepay_connection");
        }
    }
}
