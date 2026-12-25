using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Models.PaymentViewModels;

public class PaymentHistoryQuery
{
    public string Tab { get; set; } = "tasks";
    public string? Keyword { get; set; }
    public PaymentBusinessStatus? BusinessStatus { get; set; }
    public PaymentApprovalStatus? ApprovalStatus { get; set; }
    public PaymentExecutionStatus? ExecutionStatus { get; set; }
    public string? DateFrom { get; set; }
    public string? DateTo { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;

    public Dictionary<string, string> Routes(int page, string tab = "history") => new()
    {
        ["tab"] = tab,
        ["keyword"] = Keyword ?? "", ["businessStatus"] = BusinessStatus?.ToString() ?? "",
        ["approvalStatus"] = ApprovalStatus?.ToString() ?? "", ["executionStatus"] = ExecutionStatus?.ToString() ?? "",
        ["dateFrom"] = DateFrom ?? "", ["dateTo"] = DateTo ?? "",
        ["page"] = page.ToString(), ["pageSize"] = PageSize.ToString()
    };
}

public static class PaymentHistoryLabels
{
    public static string Business(PaymentBusinessStatus status) => status switch
    {
        PaymentBusinessStatus.Draft => "草稿", PaymentBusinessStatus.Approval => "审批中",
        PaymentBusinessStatus.Approved => "已批准", PaymentBusinessStatus.Processing => "付款处理中",
        PaymentBusinessStatus.Paid => "已付款", PaymentBusinessStatus.Returned => "已退回",
        PaymentBusinessStatus.Rejected => "已拒绝", PaymentBusinessStatus.Cancelled => "已取消",
        PaymentBusinessStatus.Failed => "付款失败", PaymentBusinessStatus.Reversed => "已冲销", _ => "未知状态"
    };
    public static string Approval(PaymentApprovalStatus status) => status switch
    {
        PaymentApprovalStatus.NotStarted => "未开始", PaymentApprovalStatus.Pending => "待审批",
        PaymentApprovalStatus.Approved => "已批准", PaymentApprovalStatus.Returned => "已退回",
        PaymentApprovalStatus.Rejected => "已拒绝", PaymentApprovalStatus.Cancelled => "已取消", _ => "未知状态"
    };
    public static string Execution(PaymentExecutionStatus status) => status switch
    {
        PaymentExecutionStatus.NotStarted => "未开始", PaymentExecutionStatus.Pending => "待执行",
        PaymentExecutionStatus.Processing => "处理中", PaymentExecutionStatus.Paid => "已付款",
        PaymentExecutionStatus.Failed => "失败", PaymentExecutionStatus.Reversed => "已冲销", _ => "未知状态"
    };
}
