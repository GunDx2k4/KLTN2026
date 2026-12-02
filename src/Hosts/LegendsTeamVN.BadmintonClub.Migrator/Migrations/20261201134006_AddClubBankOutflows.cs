using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations
{
    /// <inheritdoc />
    public partial class AddClubBankOutflows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_group_ledger_uc18_source",
                table: "group_ledger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_group_ledger_uc19_request",
                table: "group_ledger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_transaction_uc18",
                table: "bank_transaction");

            migrationBuilder.AddColumn<DateTime>(
                name: "OutflowEnabledAt",
                table: "club_sepay_connection",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "club_bank_outflow",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    LedgerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Code = table.Column<string>(type: "character varying(22)", maxLength: 22, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    RecipientBank = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    RecipientAccount = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: false),
                    RecipientName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ReportedReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Category = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_club_bank_outflow", x => x.Id);
                    table.ForeignKey(
                        name: "FK_club_bank_outflow_club_group_GroupId",
                        column: x => x.GroupId,
                        principalTable: "club_group",
                        principalColumn: "id_group",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_club_bank_outflow_group_bank_account_BankAccountId",
                        column: x => x.BankAccountId,
                        principalTable: "group_bank_account",
                        principalColumn: "id_bank_account",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_club_bank_outflow_group_ledger_LedgerId",
                        column: x => x.LedgerId,
                        principalTable: "group_ledger",
                        principalColumn: "id_ledger",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_group_ledger_uc18_source",
                table: "group_ledger",
                sql: "(fee_id IS NULL AND bank_transaction_id IS NULL) OR (fee_id IS NOT NULL AND id_session IS NOT NULL AND amount > 0 AND transaction_type = 'INFLOW' AND category = 'SESSION_FEE') OR (fee_id IS NULL AND bank_transaction_id IS NOT NULL AND amount > 0 AND transaction_type = 'OUTFLOW' AND advance_id IS NULL AND category IN ('COURT_RENT','SHUTTLE_EXPENSE','OTHER'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_group_ledger_uc19_request",
                table: "group_ledger",
                sql: "request_id IS NULL OR (amount > 0 AND fee_id IS NULL AND ((monthly_contribution_id IS NOT NULL AND bank_transaction_id IS NULL AND transaction_type = 'INFLOW' AND category = 'MONTHLY_FUND') OR (monthly_contribution_id IS NULL AND transaction_type = 'OUTFLOW' AND category IN ('COURT_RENT','SHUTTLE_EXPENSE','OTHER'))))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_transaction_uc18",
                table: "bank_transaction",
                sql: "provider_transaction_id IS NULL OR (provider_transaction_id > 0 AND bank_account_id IS NOT NULL AND gateway IS NOT NULL AND sub_account IS NOT NULL AND transfer_type IS NOT NULL AND transfer_type IN ('in', 'out') AND amount_received > 0 AND amount_received = trunc(amount_received) AND (reconciliation_status <> 'MATCHED' OR (reconciled_at IS NOT NULL AND ((transfer_type = 'in' AND id_fee IS NOT NULL) OR (transfer_type = 'out' AND id_fee IS NULL AND advance_id IS NULL)))) AND ((reconciled_by IS NULL AND reconciliation_note IS NULL) OR (reconciled_by IS NOT NULL AND reconciliation_note IS NOT NULL AND length(btrim(reconciliation_note)) > 0)))");

            migrationBuilder.CreateIndex(
                name: "IX_club_bank_outflow_BankAccountId",
                table: "club_bank_outflow",
                column: "BankAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_club_bank_outflow_GroupId_Code",
                table: "club_bank_outflow",
                columns: new[] { "GroupId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_club_bank_outflow_GroupId_RequestId",
                table: "club_bank_outflow",
                columns: new[] { "GroupId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_club_bank_outflow_LedgerId",
                table: "club_bank_outflow",
                column: "LedgerId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "club_bank_outflow");

            migrationBuilder.DropCheckConstraint(
                name: "ck_group_ledger_uc18_source",
                table: "group_ledger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_group_ledger_uc19_request",
                table: "group_ledger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_transaction_uc18",
                table: "bank_transaction");

            migrationBuilder.DropColumn(
                name: "OutflowEnabledAt",
                table: "club_sepay_connection");

            migrationBuilder.AddCheckConstraint(
                name: "ck_group_ledger_uc18_source",
                table: "group_ledger",
                sql: "(fee_id IS NULL AND bank_transaction_id IS NULL) OR (fee_id IS NOT NULL AND id_session IS NOT NULL AND amount > 0 AND transaction_type = 'INFLOW' AND category = 'SESSION_FEE')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_group_ledger_uc19_request",
                table: "group_ledger",
                sql: "request_id IS NULL OR (amount > 0 AND fee_id IS NULL AND bank_transaction_id IS NULL AND ((monthly_contribution_id IS NOT NULL AND transaction_type = 'INFLOW' AND category = 'MONTHLY_FUND') OR (monthly_contribution_id IS NULL AND transaction_type = 'OUTFLOW' AND category IN ('COURT_RENT','SHUTTLE_EXPENSE','OTHER'))))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_transaction_uc18",
                table: "bank_transaction",
                sql: "provider_transaction_id IS NULL OR (provider_transaction_id > 0 AND bank_account_id IS NOT NULL AND gateway IS NOT NULL AND sub_account IS NOT NULL AND transfer_type IS NOT NULL AND transfer_type IN ('in', 'out') AND amount_received > 0 AND amount_received = trunc(amount_received) AND (reconciliation_status <> 'MATCHED' OR (id_fee IS NOT NULL AND reconciled_at IS NOT NULL)) AND ((reconciled_by IS NULL AND reconciliation_note IS NULL) OR (reconciled_by IS NOT NULL AND reconciliation_note IS NOT NULL AND length(btrim(reconciliation_note)) > 0)))");
        }
    }
}
