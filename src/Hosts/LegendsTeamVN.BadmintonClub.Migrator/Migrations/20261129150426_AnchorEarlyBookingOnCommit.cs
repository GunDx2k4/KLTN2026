using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations
{
    /// <inheritdoc />
    public partial class AnchorEarlyBookingOnCommit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "initial_early_booking_minutes",
                table: "badminton_session",
                type: "integer",
                nullable: true);
            migrationBuilder.Sql("""
                CREATE FUNCTION anchor_early_booking_on_commit() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    deadline timestamptz;
                    opening timestamptz;
                BEGIN
                    IF NEW.early_booking_enabled AND NEW.initial_early_booking_minutes IS NOT NULL THEN
                        SELECT deadline_booking INTO deadline FROM badminton_session
                        WHERE id_session = NEW.id_session AND early_booking_enabled
                          AND early_booking_version = NEW.early_booking_version FOR UPDATE;
                        IF FOUND THEN
                            opening := clock_timestamp() + make_interval(mins => NEW.initial_early_booking_minutes);
                            IF opening >= deadline THEN
                                RAISE EXCEPTION 'Giờ mở đăng ký chung phải trước hạn đăng ký.' USING ERRCODE = '23514';
                            END IF;
                            UPDATE badminton_session SET public_booking_open_at = opening WHERE id_session = NEW.id_session;
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $$;
                CREATE CONSTRAINT TRIGGER trg_anchor_early_booking_on_commit
                AFTER INSERT ON badminton_session DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION anchor_early_booking_on_commit();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_anchor_early_booking_on_commit ON badminton_session; DROP FUNCTION IF EXISTS anchor_early_booking_on_commit();");
            migrationBuilder.DropColumn(
                name: "initial_early_booking_minutes",
                table: "badminton_session");
        }
    }
}
