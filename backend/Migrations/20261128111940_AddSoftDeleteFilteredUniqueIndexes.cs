using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MC.Erp.Migrations
{
    /// <inheritdoc />
    public partial class AddSoftDeleteFilteredUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_identity_users_Username",
                table: "identity_users");

            migrationBuilder.DropIndex(
                name: "IX_identity_roles_Name",
                table: "identity_roles");

            migrationBuilder.CreateIndex(
                name: "IX_identity_users_Username",
                table: "identity_users",
                column: "Username",
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_identity_roles_Name",
                table: "identity_roles",
                column: "Name",
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_identity_users_Username",
                table: "identity_users");

            migrationBuilder.DropIndex(
                name: "IX_identity_roles_Name",
                table: "identity_roles");

            migrationBuilder.CreateIndex(
                name: "IX_identity_users_Username",
                table: "identity_users",
                column: "Username",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_roles_Name",
                table: "identity_roles",
                column: "Name",
                unique: true);
        }
    }
}
