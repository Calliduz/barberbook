using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BarberBook.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddV1AlignmentBranchesRolesCategoriesAndManifest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "branch_id",
                table: "users",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "branch_id",
                table: "stock_movements",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "category",
                table: "services",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "Hair");

            migrationBuilder.AddColumn<int>(
                name: "branch_id",
                table: "purchases",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "branch_id",
                table: "product_sales",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "discount_amount",
                table: "product_sales",
                type: "numeric(10,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "is_voided",
                table: "product_sales",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "payment_method",
                table: "product_sales",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "Cash");

            migrationBuilder.AddColumn<string>(
                name: "void_reason",
                table: "product_sales",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "branch_id",
                table: "equipment",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "discount_amount",
                table: "appointments",
                type: "numeric(10,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "payment_method",
                table: "appointments",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "Cash");

            migrationBuilder.CreateTable(
                name: "daily_cash_counts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    date = table.Column<LocalDate>(type: "date", nullable: false),
                    branch_id = table.Column<int>(type: "integer", nullable: true),
                    expected_cash = table.Column<decimal>(type: "numeric(10,2)", nullable: false),
                    actual_cash_counted = table.Column<decimal>(type: "numeric(10,2)", nullable: false),
                    variance = table.Column<decimal>(type: "numeric(10,2)", nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    recorded_by_id = table.Column<int>(type: "integer", nullable: true),
                    recorded_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_cash_counts", x => x.id);
                    table.ForeignKey(
                        name: "FK_daily_cash_counts_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_daily_cash_counts_users_recorded_by_id",
                        column: x => x.recorded_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_users_branch_id",
                table: "users",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_stock_movements_branch_id",
                table: "stock_movements",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_stock_movements_product_id_branch_id",
                table: "stock_movements",
                columns: new[] { "product_id", "branch_id" });

            migrationBuilder.CreateIndex(
                name: "IX_services_category",
                table: "services",
                column: "category");

            migrationBuilder.CreateIndex(
                name: "IX_purchases_branch_id",
                table: "purchases",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_product_sales_branch_id",
                table: "product_sales",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_equipment_branch_id",
                table: "equipment",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_daily_cash_counts_branch_id",
                table: "daily_cash_counts",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_daily_cash_counts_date_branch_id",
                table: "daily_cash_counts",
                columns: new[] { "date", "branch_id" });

            migrationBuilder.CreateIndex(
                name: "IX_daily_cash_counts_recorded_by_id",
                table: "daily_cash_counts",
                column: "recorded_by_id");

            migrationBuilder.AddForeignKey(
                name: "FK_equipment_branches_branch_id",
                table: "equipment",
                column: "branch_id",
                principalTable: "branches",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_product_sales_branches_branch_id",
                table: "product_sales",
                column: "branch_id",
                principalTable: "branches",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_purchases_branches_branch_id",
                table: "purchases",
                column: "branch_id",
                principalTable: "branches",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_stock_movements_branches_branch_id",
                table: "stock_movements",
                column: "branch_id",
                principalTable: "branches",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_users_branches_branch_id",
                table: "users",
                column: "branch_id",
                principalTable: "branches",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_equipment_branches_branch_id",
                table: "equipment");

            migrationBuilder.DropForeignKey(
                name: "FK_product_sales_branches_branch_id",
                table: "product_sales");

            migrationBuilder.DropForeignKey(
                name: "FK_purchases_branches_branch_id",
                table: "purchases");

            migrationBuilder.DropForeignKey(
                name: "FK_stock_movements_branches_branch_id",
                table: "stock_movements");

            migrationBuilder.DropForeignKey(
                name: "FK_users_branches_branch_id",
                table: "users");

            migrationBuilder.DropTable(
                name: "daily_cash_counts");

            migrationBuilder.DropIndex(
                name: "IX_users_branch_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "IX_stock_movements_branch_id",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "IX_stock_movements_product_id_branch_id",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "IX_services_category",
                table: "services");

            migrationBuilder.DropIndex(
                name: "IX_purchases_branch_id",
                table: "purchases");

            migrationBuilder.DropIndex(
                name: "IX_product_sales_branch_id",
                table: "product_sales");

            migrationBuilder.DropIndex(
                name: "IX_equipment_branch_id",
                table: "equipment");

            migrationBuilder.DropColumn(
                name: "branch_id",
                table: "users");

            migrationBuilder.DropColumn(
                name: "branch_id",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "category",
                table: "services");

            migrationBuilder.DropColumn(
                name: "branch_id",
                table: "purchases");

            migrationBuilder.DropColumn(
                name: "branch_id",
                table: "product_sales");

            migrationBuilder.DropColumn(
                name: "discount_amount",
                table: "product_sales");

            migrationBuilder.DropColumn(
                name: "is_voided",
                table: "product_sales");

            migrationBuilder.DropColumn(
                name: "payment_method",
                table: "product_sales");

            migrationBuilder.DropColumn(
                name: "void_reason",
                table: "product_sales");

            migrationBuilder.DropColumn(
                name: "branch_id",
                table: "equipment");

            migrationBuilder.DropColumn(
                name: "discount_amount",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "payment_method",
                table: "appointments");
        }
    }
}
