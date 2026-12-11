using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MC.Erp.Migrations
{
    /// <inheritdoc />
    public partial class AddVariationOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "accounting_variation_orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteCategoryDictId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BeforeAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AfterAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BeforePhotoId = table.Column<Guid>(type: "uuid", nullable: true),
                    AfterPhotoId = table.Column<Guid>(type: "uuid", nullable: true),
                    Remark = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    LaborDays = table.Column<int>(type: "integer", nullable: true),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_accounting_variation_orders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_accounting_variation_orders_storage_files_AfterPhotoId",
                        column: x => x.AfterPhotoId,
                        principalTable: "storage_files",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_accounting_variation_orders_storage_files_BeforePhotoId",
                        column: x => x.BeforePhotoId,
                        principalTable: "storage_files",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_accounting_variation_orders_sys_dict_SiteCategoryDictId",
                        column: x => x.SiteCategoryDictId,
                        principalTable: "sys_dict",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_accounting_variation_orders_AfterPhotoId",
                table: "accounting_variation_orders",
                column: "AfterPhotoId");

            migrationBuilder.CreateIndex(
                name: "IX_accounting_variation_orders_BeforePhotoId",
                table: "accounting_variation_orders",
                column: "BeforePhotoId");

            migrationBuilder.CreateIndex(
                name: "IX_accounting_variation_orders_SiteCategoryDictId_EventAt",
                table: "accounting_variation_orders",
                columns: new[] { "SiteCategoryDictId", "EventAt" });

            migrationBuilder.Sql("""
                DO $$
                DECLARE constraint_name text;
                BEGIN
                    FOR constraint_name IN
                        SELECT conname FROM pg_constraint
                        WHERE conrelid = 'accounting_variation_orders'::regclass AND contype = 'f'
                    LOOP
                        EXECUTE format('ALTER TABLE accounting_variation_orders DROP CONSTRAINT %I', constraint_name);
                    END LOOP;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "accounting_variation_orders");
        }
    }
}
