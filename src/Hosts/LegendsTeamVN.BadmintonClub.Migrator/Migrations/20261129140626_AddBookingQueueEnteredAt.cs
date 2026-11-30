using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingQueueEnteredAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "queue_entered_at",
                table: "session_booking",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.Sql("""
                UPDATE session_booking SET queue_entered_at = booked_at WHERE status <> 'WAITING';
                WITH previous_queue AS (
                    SELECT id_booking, row_number() OVER (
                        PARTITION BY id_session ORDER BY queue_order, booked_at, id_booking) AS position
                    FROM session_booking WHERE status = 'WAITING'
                )
                UPDATE session_booking AS booking
                SET queue_entered_at = TIMESTAMPTZ '1970-01-01 00:00:00+00' + previous_queue.position * INTERVAL '1 microsecond'
                FROM previous_queue WHERE booking.id_booking = previous_queue.id_booking;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "queue_entered_at",
                table: "session_booking");
        }
    }
}
