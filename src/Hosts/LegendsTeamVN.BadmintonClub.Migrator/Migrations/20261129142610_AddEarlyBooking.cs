using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations
{
    /// <inheritdoc />
    public partial class AddEarlyBooking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "early_booking_enabled",
                table: "badminton_session",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "early_booking_version",
                table: "badminton_session",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "public_booking_notified_at",
                table: "badminton_session",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "public_booking_open_at",
                table: "badminton_session",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "early_booking_enabled",
                table: "badminton_session");

            migrationBuilder.DropColumn(
                name: "early_booking_version",
                table: "badminton_session");

            migrationBuilder.DropColumn(
                name: "public_booking_notified_at",
                table: "badminton_session");

            migrationBuilder.DropColumn(
                name: "public_booking_open_at",
                table: "badminton_session");
        }
    }
}
