using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Payments;

internal static class PurchaseOrderCashGuard
{
    internal const string LimitExceeded = "Payment would exceed the purchase order cash limit.";

    internal static async Task RequireCapacityAsync(EmployeeCenterDbContext db,
        IReadOnlyDictionary<Guid, decimal> cashByOrder, int companyId, int? supplierId, string currency,
        CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Purchase order cash must be posted in a database transaction.");

        // Both cash writers lock the order through commit without changing its business version.
        foreach (var orderId in cashByOrder.Keys.Order())
        {
            await db.PurchaseOrders.Where(o => o.Id == orderId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(o => o.Version, o => o.Version), ct);
        }

        foreach (var (orderId, amount) in cashByOrder)
        {
            var order = await db.PurchaseOrders.AsNoTracking().SingleAsync(o => o.Id == orderId, ct);
            if (order.BuyerCompanyEntityId != companyId || order.SupplierId != supplierId || order.Currency != currency)
                throw new InvalidOperationException("Supplier cash payment must match the order company, supplier and currency.");

            var advances = await db.SupplierPrepayments.Where(p => p.Milestone!.PurchaseOrderId == orderId &&
                    p.Status == SupplierPrepaymentStatus.Paid).Select(p => p.Amount).ToListAsync(ct);
            var settlements = await db.PaymentSettlements.Where(s => s.Payable!.DeliveryAcceptance!.PurchaseOrderId == orderId &&
                    s.Status == PaymentSettlementStatus.Settled).Select(s => s.Amount).ToListAsync(ct);
            // Offsets transfer an already-paid advance; they neither add nor refund cash.
            if (amount <= 0 || advances.Sum() + settlements.Sum() + amount > order.TotalAmount)
                throw new InvalidOperationException(LimitExceeded);
        }
    }
}
