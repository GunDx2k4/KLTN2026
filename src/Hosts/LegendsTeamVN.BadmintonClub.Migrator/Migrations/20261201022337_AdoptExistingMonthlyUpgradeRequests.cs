using Microsoft.EntityFrameworkCore.Migrations;

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations;

public partial class AdoptExistingMonthlyUpgradeRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$
        BEGIN
            IF to_regclass('monthly_membership_upgrade') IS NULL THEN
                RETURN;
            END IF;

            WITH latest AS (
                SELECT DISTINCT ON (m.id_member)
                    m.id_member, u.id, u.created_at, u.updated_at, u.created_by = u.user_id AS from_member,
                    CASE WHEN m.member_type = 'DAILY' THEN 1 ELSE 2 END AS decision
                FROM group_member m
                JOIN monthly_membership_upgrade u ON u.group_member_id = m.id_member
                    AND u.group_id = m.id_group AND u.user_id = m.id_user
                WHERE NOT m."IsDeleted" AND m.status = 'ACTIVE' AND m.monthly_upgrade_request_id IS NULL
                    AND (
                        (m.member_type = 'DAILY' AND u.status IN ('PendingReview', 'Approved')
                            AND (u.created_by = u.user_id OR u.fee_confirmed_at IS NOT NULL))
                        OR
                        (m.member_type = 'MONTHLY' AND u.status IN ('PendingPayment', 'BenefitsActive')
                            AND m.monthly_membership_since <= u.updated_at)
                    )
                ORDER BY m.id_member, u.updated_at DESC, u.id DESC
            )
            UPDATE group_member m
            SET monthly_upgrade_request_id = latest.id,
                monthly_upgrade_status = latest.decision,
                monthly_upgrade_requested_by_member = latest.from_member,
                monthly_upgrade_requested_at = latest.created_at,
                monthly_upgrade_decided_at = CASE WHEN latest.decision = 2 THEN latest.updated_at ELSE NULL END
            FROM latest
            WHERE latest.id_member = m.id_member;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
