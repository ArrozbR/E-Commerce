namespace KeycapStore.Application.Catalog;

public interface IRestocker
{
    Task<int> RestockAsync(CancellationToken cancellationToken = default);
}
