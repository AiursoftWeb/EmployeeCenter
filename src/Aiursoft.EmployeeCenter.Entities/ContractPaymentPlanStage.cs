namespace Aiursoft.EmployeeCenter.Entities;

public sealed record ContractPaymentPlanStage(
    ContractPaymentTiming Timing,
    decimal Percentage,
    string Trigger,
    bool RequiresInvoiceBeforePayment,
    decimal? FixedAmount = null,
    string? Currency = null,
    ContractStageAllocation Allocation = ContractStageAllocation.Unspecified);

public enum ContractStageAllocation
{
    Unspecified,
    FullContractOrderOnly,
    ProportionalPartialOrders
}
