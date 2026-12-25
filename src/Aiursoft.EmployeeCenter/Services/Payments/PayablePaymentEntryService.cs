using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Payments;

public sealed record PayablePaymentEntry(Payable Payable, decimal AvailableAmount, string? BlockReason,
    IReadOnlyList<string> Projects)
{
    public bool Eligible => BlockReason == null;
}

public class PayablePaymentEntryService(EmployeeCenterDbContext db) : IScopedDependency
{
    public static bool HasBankDetails(Supplier? supplier) => supplier != null &&
        !string.IsNullOrWhiteSpace(supplier.BankName) && !string.IsNullOrWhiteSpace(supplier.BankAccountName) &&
        !string.IsNullOrWhiteSpace(supplier.BankAccount);

    public async Task<List<PayablePaymentEntry>> GetAsync(Guid? orderId = null, CancellationToken cancellationToken = default)
    {
        var payables = await db.Payables.AsNoTracking().Include(p => p.Supplier).Include(p => p.BuyerCompanyEntity)
            .Include(p => p.DeliveryAcceptance)!.ThenInclude(a => a!.PurchaseOrder)
            .Where(p => p.Status != PayableStatus.Settled && p.Status != PayableStatus.Cancelled &&
                (!orderId.HasValue || p.DeliveryAcceptance!.PurchaseOrderId == orderId.Value))
            .OrderBy(p => p.DueDate).ToListAsync(cancellationToken);
        var result = new List<PayablePaymentEntry>();
        foreach (var payable in payables)
        {
            var reservations = await db.PaymentSettlements.AsNoTracking().Where(s => s.PayableId == payable.Id &&
                s.Status == PaymentSettlementStatus.Reserved).Select(s => s.Amount).ToListAsync(cancellationToken);
            var offsets = await db.SupplierAdvanceOffsets.AsNoTracking().Where(s => s.PayableId == payable.Id &&
                s.Status == SupplierAdvanceOffsetStatus.Proposed).Select(s => s.Amount).ToListAsync(cancellationToken);
            var available = payable.OriginalAmount - payable.SettledAmount - reservations.Sum() - offsets.Sum();
            var costs = await db.ProjectCosts.AsNoTracking().Include(c => c.CostObject)!.ThenInclude(c => c!.Project)
                .Where(c => c.SourceType == ProjectCostSourceType.DeliveryAcceptance &&
                    c.SourceId == payable.DeliveryAcceptanceId.ToString() && c.Status == ProjectCostStatus.Actual)
                .ToListAsync(cancellationToken);
            string? reason = payable.DeliveryAcceptance?.Status != DeliveryAcceptanceStatus.Approved ? "验收尚未正式批准，请先完成独立验收审批。" : available <= 0 ? "应付已结清或已被付款／预付款冲抵占用。" :
                payable.BuyerCompanyEntity is not { IsActive: true, CanOwnProjects: true } ? "付款公司必须是有效的自有公司。" :
                payable.Supplier is not { IsActive: true } ? "供应商已停用，请联系供应商管理员。" :
                !HasBankDetails(payable.Supplier) ? "供应商收款银行资料不完整；请由授权人员在供应商管理中核实并补齐银行、户名和账号后申请。" :
                costs.Count == 0 || costs.Sum(c => c.Amount) != payable.OriginalAmount ? "验收项目成本归属不完整，请联系财务核实。" : null;
            if (reason == null && await db.PaymentSettlements.AnyAsync(s => s.PayableId == payable.Id &&
                    (s.Payment!.BusinessStatus == PaymentBusinessStatus.Draft || s.Payment.BusinessStatus == PaymentBusinessStatus.Returned), cancellationToken))
                reason = "已有付款草稿或退回申请，请在付款列表继续原申请，勿重复创建。";
            if (reason == null)
            {
                var proposed = new Payment { PaymentNo = "eligibility", Currency = payable.Currency,
                    Purpose = PaymentPurpose.PayableSettlement };
                proposed.Settlements.Add(new PaymentSettlement { PayableId = payable.Id, Amount = available });
                try { await SupplierInvoiceService.RequirePayableInvoiceCoverageAsync(db, proposed, cancellationToken); }
                catch (InvalidOperationException ex) { reason = ex.Message; }
            }
            result.Add(new PayablePaymentEntry(payable, Math.Max(0, available), reason,
                costs.Select(c => $"{c.CostObject?.Project?.Code} — {c.CostObject?.Project?.Name}").Distinct().ToList()));
        }
        return result;
    }
}
