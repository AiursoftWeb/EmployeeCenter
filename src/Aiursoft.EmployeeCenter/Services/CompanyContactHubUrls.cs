using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Services;

public static class CompanyContactHubUrls
{
    public static string CompanyContactHub(this IUrlHelper url, string? tab = null, string? role = null,
        string? keyword = null, int? companyEntityId = null, int page = 1)
        => url.RouteUrl("CompanyContactHub", new
        {
            tab = tab == "contacts" ? "contacts" : "companies",
            role = role is "own" or "customer" ? role : "all",
            keyword = string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim(),
            companyEntityId = companyEntityId > 0 ? companyEntityId : null,
            page = Math.Max(1, page)
        })!;
}
