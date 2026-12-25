using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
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
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PurchaseContractPaymentMilestones",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PurchaseContractId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PurchaseOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Trigger = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DueDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    RequiresInvoiceBeforePayment = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseContractPaymentMilestones", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PurchaseContractPaymentMilestones_PurchaseContracts_PurchaseContractId",
                        column: x => x.PurchaseContractId,
                        principalTable: "PurchaseContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseContractPaymentMilestones_PurchaseOrders_PurchaseOrderId",
                        column: x => x.PurchaseOrderId,
                        principalTable: "PurchaseOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupplierPrepayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MilestoneId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CompanyEntityId = table.Column<int>(type: "INTEGER", nullable: false),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    OffsetAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    ProjectApprovedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    FinanceApprovedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ExecutedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    RecipientBankNameSnapshot = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    RecipientAccountNameSnapshot = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RecipientBankAccountSnapshot = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    BankTransferReference = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    PaymentVoucherPath = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    AdvanceAccountId = table.Column<int>(type: "INTEGER", nullable: true),
                    LedgerTransactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PaidAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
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
                        name: "FK_SupplierPrepayments_PurchaseContractPaymentMilestones_MilestoneId",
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
                });

            migrationBuilder.CreateTable(
                name: "SupplierAdvanceOffsets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PrepaymentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PayableId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ProposedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    ConfirmedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConfirmedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LedgerTransactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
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
                });

            migrationBuilder.CreateTable(
                name: "SupplierPrepaymentApprovalTasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PrepaymentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Step = table.Column<int>(type: "INTEGER", nullable: false),
                    AssigneeId = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    ActedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ActedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Approved = table.Column<bool>(type: "INTEGER", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierPrepaymentApprovalTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierPrepaymentApprovalTasks_SupplierPrepayments_PrepaymentId",
                        column: x => x.PrepaymentId,
                        principalTable: "SupplierPrepayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FinanceAccounts_CompanyEntityId_Currency",
                table: "FinanceAccounts",
                columns: new[] { "CompanyEntityId", "Currency" },
                unique: true,
                filter: "IsSupplierAdvanceAccount = 1");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseContractPaymentMilestones_PurchaseContractId_PurchaseOrderId",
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
