using KeycapStore.Application.Orders;

namespace KeycapStore.Web.Models;

public static class DashboardQuery
{
    public static SalesView ParseView(string? value) => value == "all" ? SalesView.AllPaid : SalesView.Kept;

    public static DashboardPeriod ParsePeriod(string? value) => value switch
    {
        "7" => DashboardPeriod.Last7Days,
        "all" => DashboardPeriod.AllTime,
        _ => DashboardPeriod.Last30Days,
    };

    public static string Value(SalesView view) => view == SalesView.AllPaid ? "all" : "kept";

    public static string Value(DashboardPeriod period) => period switch
    {
        DashboardPeriod.Last7Days => "7",
        DashboardPeriod.AllTime => "all",
        _ => "30",
    };

    public static string Url(SalesView view, DashboardPeriod period) => $"/admin?view={Value(view)}&period={Value(period)}";
}
