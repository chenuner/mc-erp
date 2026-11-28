using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MC.Erp.Migrations
{
    /// <inheritdoc />
    public partial class AddUserSecurityStamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SecurityStamp",
                table: "identity_users",
                type: "text",
                nullable: false,
                defaultValue: "");

            // 既有帳號補上實際版本值，否則所有在用的 token 一律對不上而被踢下線
            migrationBuilder.Sql("""
                UPDATE identity_users
                SET "SecurityStamp" = md5("Id"::text || random()::text)
                WHERE "SecurityStamp" = '';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SecurityStamp",
                table: "identity_users");
        }
    }
}
