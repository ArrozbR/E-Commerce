using KeycapStore.Application.Catalog;

namespace KeycapStore.Web.Models;

public sealed record AdminProductsPageViewModel(IReadOnlyList<AdminProductView> Products, DateTimeOffset NextRestockAt);
