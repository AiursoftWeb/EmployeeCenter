using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class SupplierPrepayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FinanceAccounts_CompanyEntityId",
                table: "FinanceAccounts");

            migrationBuilder.AddColumn<bool>(
                name: "IsSupplierAdvanceAccount",
                table: "FinanceAccounts",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PurchaseContractPaymentMilestones",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PurchaseContractId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PurchaseOrderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Trigger = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DueDate = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    RequiresInvoiceBeforePayment = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseContractPaymentMilestones", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PurchaseContractPaymentMilestones_PurchaseContracts_Purchase~",
                        column: x => x.PurchaseContractId,
                        principalTable: "PurchaseContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseContractPaymentMilestones_PurchaseOrders_PurchaseOrd~",
                        column: x => x.PurchaseOrderId,
                        principalTable: "PurchaseOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SupplierPrepayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    MilestoneId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CompanyEntityId = table.Column<int>(type: "int", nullable: false),
                    SupplierId = table.Column<int>(type: "int", nullable: false),
                    Currency = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    OffsetAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RequestedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProjectApprovedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FinanceApprovedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ExecutedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RecipientBankNameSnapshot = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RecipientAccountNameSnapshot = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RecipientBankAccountSnapshot = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BankTransferReference = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PaymentVoucherPath = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AdvanceAccountId = table.Column<int>(type: "int", nullable: true),
                    LedgerTransactionId = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    PaidAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierPrepayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierPrepayments_FinanceAccounts_AdvanceAccountId",
                        column: x => x.AdvanceAccountId,
                        principalTable: "FinanceAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierPrepayments_PurchaseContractPaymentMilestones_Milest~",
                        column: x => x.MilestoneId,
                        principalTable: "PurchaseContractPaymentMilestones",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierPrepayments_Transactions_LedgerTransactionId",
                        column: x => x.LedgerTransactionId,
                        principalTable: "Transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SupplierAdvanceOffsets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PrepaymentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PayableId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ProposedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfirmedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ConfirmedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LedgerTransactionId = table.Column<int>(type: "int", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierAdvanceOffsets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierAdvanceOffsets_Payables_PayableId",
                        column: x => x.PayableId,
                        principalTable: "Payables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierAdvanceOffsets_SupplierPrepayments_PrepaymentId",
                        column: x => x.PrepaymentId,
                        principalTable: "SupplierPrepayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierAdvanceOffsets_Transactions_LedgerTransactionId",
                        column: x => x.LedgerTransactionId,
                        principalTable: "Transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SupplierPrepaymentApprovalTasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PrepaymentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Step = table.Column<int>(type: "int", nullable: false),
                    AssigneeId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Approved = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierPrepaymentApprovalTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierPrepaymentApprovalTasks_SupplierPrepayments_Prepayme~",
                        column: x => x.PrepaymentId,
                        principalTable: "SupplierPrepayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.Sql("CREATE UNIQUE INDEX IX_FinanceAccounts_CompanyEntityId_Currency ON FinanceAccounts (CompanyEntityId, Currency, (CASE WHEN IsSupplierAdvanceAccount = 1 THEN 1 ELSE NULL END))");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseContractPaymentMilestones_PurchaseContractId_Purchas~",
                table: "PurchaseContractPaymentMilestones",
                columns: new[] { "PurchaseContractId", "PurchaseOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseContractPaymentMilestones_PurchaseOrderId",
                table: "PurchaseContractPaymentMilestones",
                column: "PurchaseOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierAdvanceOffsets_LedgerTransactionId",
                table: "SupplierAdvanceOffsets",
                column: "LedgerTransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierAdvanceOffsets_PayableId",
                table: "SupplierAdvanceOffsets",
                column: "PayableId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierAdvanceOffsets_PrepaymentId_PayableId_Status",
                table: "SupplierAdvanceOffsets",
                columns: new[] { "PrepaymentId", "PayableId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPrepaymentApprovalTasks_PrepaymentId_Step",
                table: "SupplierPrepaymentApprovalTasks",
                columns: new[] { "PrepaymentId", "Step" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPrepayments_AdvanceAccountId",
                table: "SupplierPrepayments",
                column: "AdvanceAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPrepayments_LedgerTransactionId",
                table: "SupplierPrepayments",
                column: "LedgerTransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPrepayments_MilestoneId",
                table: "SupplierPrepayments",
                column: "MilestoneId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupplierAdvanceOffsets");

            migrationBuilder.DropTable(
                name: "SupplierPrepaymentApprovalTasks");

            migrationBuilder.DropTable(
                name: "SupplierPrepayments");

            migrationBuilder.DropTable(
                name: "PurchaseContractPaymentMilestones");

            migrationBuilder.DropIndex(
                name: "IX_FinanceAccounts_CompanyEntityId_Currency",
                table: "FinanceAccounts");

            migrationBuilder.DropColumn(
                name: "IsSupplierAdvanceAccount",
                table: "FinanceAccounts");

            migrationBuilder.CreateIndex(
                name: "IX_FinanceAccounts_CompanyEntityId",
                table: "FinanceAccounts",
                column: "CompanyEntityId");
        }
    }
}
