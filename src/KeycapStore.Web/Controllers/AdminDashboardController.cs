using KeycapStore.Application.Identity;
using KeycapStore.Application.Orders;
using KeycapStore.Web.Models;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KeycapStore.Web.Controllers;

[Authorize(Roles = Roles.Admin)]
[Route("admin")]
public sealed class AdminDashboardController(IAdminDashboardQueries dashboard, TimeProvider time) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? view, string? period, CancellationToken cancellationToken)
    {
        var model = await dashboard.GetAsync(
            DashboardQuery.ParseView(view),
            DashboardQuery.ParsePeriod(period),
            time.GetUtcNow(),
            cancellationToken);

        return View(model);
    }
}
