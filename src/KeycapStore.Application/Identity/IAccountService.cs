using KeycapStore.Domain.Orders;

namespace KeycapStore.Application.Identity;

public interface IAccountService
{
    Task<AccountResult> RegisterAsync(string email, string password, string language = Order.DefaultLanguage, CancellationToken cancellationToken = default);

    Task<AccountResult> SignInAsync(string email, string password, CancellationToken cancellationToken = default);

    Task<ExternalLoginResult> SignInWithExternalLoginAsync(string language = Order.DefaultLanguage, CancellationToken cancellationToken = default);

    Task<LinkExternalLoginResult> LinkExternalLoginAsync(string customerId, CancellationToken cancellationToken = default);

    Task<AccountSummary> GetSummaryAsync(string customerId, CancellationToken cancellationToken = default);

    Task<ChangePasswordResult> ChangePasswordAsync(string customerId, string currentPassword, string newPassword, CancellationToken cancellationToken = default);

    Task SignOutAsync(CancellationToken cancellationToken = default);
}
