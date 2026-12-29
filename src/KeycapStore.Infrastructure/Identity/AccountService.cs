using System.Security.Claims;

using KeycapStore.Application.Identity;
using KeycapStore.Application.Notifications;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Notifications;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace KeycapStore.Infrastructure.Identity;

internal sealed class AccountService(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    SignInManager<IdentityUser> signInManager,
    TimeProvider clock) : IAccountService
{
    public async Task<AccountResult> RegisterAsync(string email, string password, string language = Order.DefaultLanguage, CancellationToken cancellationToken = default)
    {
        var user = new IdentityUser { UserName = email, Email = email };

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await userManager.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            return AccountResult.Failure(result.Errors.Select(e => e.Description).Distinct());
        }

        await QueueWelcomeAsync(user, language, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return AccountResult.Success(user.Id);
    }


    public async Task<AccountResult> SignInAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        var result = await signInManager.PasswordSignInAsync(email, password, isPersistent: false, lockoutOnFailure: true);

        if (result.Succeeded)
        {
            return AccountResult.Success();
        }

        return result.IsLockedOut
            ? AccountResult.Failure(["Muitas tentativas erradas. Tente de novo em alguns minutos."])
            : AccountResult.Failure(["E-mail ou senha inválidos."]);
    }

    public async Task<ExternalLoginResult> SignInWithExternalLoginAsync(string language = Order.DefaultLanguage, CancellationToken cancellationToken = default)
    {
        var info = await signInManager.GetExternalLoginInfoAsync();
        await signInManager.Context.SignOutAsync(IdentityConstants.ExternalScheme);
        if (info is null)
        {
            return ExternalLoginResult.Failed;
        }

        var user = await userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (user is null)
        {
            var email = info.Principal.FindFirstValue(ClaimTypes.Email);
            if (string.IsNullOrWhiteSpace(email))
            {
                return ExternalLoginResult.Failed;
            }

            if (await userManager.FindByEmailAsync(email) is not null)
            {
                return ExternalLoginResult.EmailAlreadyRegistered;
            }

            user = new IdentityUser { UserName = email, Email = email };
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!(await userManager.CreateAsync(user)).Succeeded || !(await userManager.AddLoginAsync(user, info)).Succeeded)
            {
                return ExternalLoginResult.Failed;
            }

            await QueueWelcomeAsync(user, language, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (await userManager.IsInRoleAsync(user, Roles.Admin))
        {
            return ExternalLoginResult.AdminNotAllowed;
        }

        await signInManager.SignInAsync(user, isPersistent: false);
        return ExternalLoginResult.SignedIn;
    }

    public async Task<LinkExternalLoginResult> LinkExternalLoginAsync(string customerId, CancellationToken cancellationToken = default)
    {
        var user = await userManager.FindByIdAsync(customerId);
        var info = await signInManager.GetExternalLoginInfoAsync(customerId);
        await signInManager.Context.SignOutAsync(IdentityConstants.ExternalScheme);
        if (user is null || info is null)
        {
            return LinkExternalLoginResult.Failed;
        }

        if (await userManager.IsInRoleAsync(user, Roles.Admin))
        {
            return LinkExternalLoginResult.AdminNotAllowed;
        }

        if (!string.Equals(info.Principal.FindFirstValue(ClaimTypes.Email), user.Email, StringComparison.OrdinalIgnoreCase))
        {
            return LinkExternalLoginResult.DifferentEmail;
        }

        var owner = await userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (owner is not null)
        {
            return owner.Id == user.Id ? LinkExternalLoginResult.Linked : LinkExternalLoginResult.LinkedToAnotherAccount;
        }

        return (await userManager.AddLoginAsync(user, info)).Succeeded
            ? LinkExternalLoginResult.Linked
            : LinkExternalLoginResult.Failed;
    }

    public async Task<AccountSummary> GetSummaryAsync(string customerId, CancellationToken cancellationToken = default)
    {
        var user = await userManager.FindByIdAsync(customerId)
            ?? throw new InvalidOperationException("Conta não encontrada.");

        return new AccountSummary(
            await userManager.HasPasswordAsync(user),
            (await userManager.GetLoginsAsync(user)).Any(l => l.LoginProvider == ExternalProviders.Google),
            await userManager.IsInRoleAsync(user, Roles.Admin));
    }

    public async Task<ChangePasswordResult> ChangePasswordAsync(string customerId, string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        var user = await userManager.FindByIdAsync(customerId)
            ?? throw new InvalidOperationException("Conta não encontrada.");

        if (!await userManager.HasPasswordAsync(user))
        {
            return ChangePasswordResult.Of(ChangePasswordStatus.NoPassword);
        }

        var check = await signInManager.CheckPasswordSignInAsync(user, currentPassword, lockoutOnFailure: true);
        if (check.IsLockedOut)
        {
            return ChangePasswordResult.Of(ChangePasswordStatus.LockedOut);
        }

        if (!check.Succeeded)
        {
            return ChangePasswordResult.Of(ChangePasswordStatus.WrongPassword);
        }

        var changed = await userManager.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!changed.Succeeded)
        {
            return new ChangePasswordResult(ChangePasswordStatus.Rejected, [.. changed.Errors.Select(e => e.Description)]);
        }

        await signInManager.RefreshSignInAsync(user);
        return ChangePasswordResult.Of(ChangePasswordStatus.Changed);
    }

    public Task SignOutAsync(CancellationToken cancellationToken = default) => signInManager.SignOutAsync();

    private async Task QueueWelcomeAsync(IdentityUser user, string language, CancellationToken cancellationToken)
    {
        db.OutboxEmails.Add(OutboxEmail.ForCustomer(EmailKind.Welcome, user.Id, language, clock.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
    }
}
