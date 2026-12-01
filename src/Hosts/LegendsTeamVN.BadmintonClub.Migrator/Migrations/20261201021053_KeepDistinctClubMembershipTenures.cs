using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LegendsTeamVN.BadmintonClub.Migrator.Migrations
{
    /// <inheritdoc />
    public partial class KeepDistinctClubMembershipTenures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_group_member_id_group_id_user",
                table: "group_member");

            migrationBuilder.CreateIndex(
                name: "IX_group_member_id_group_id_user",
                table: "group_member",
                columns: new[] { "id_group", "id_user" },
                unique: true,
                filter: "NOT \"IsDeleted\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_group_member_id_group_id_user",
                table: "group_member");

            migrationBuilder.CreateIndex(
                name: "IX_group_member_id_group_id_user",
                table: "group_member",
                columns: new[] { "id_group", "id_user" },
                unique: true);
        }
    }
}
