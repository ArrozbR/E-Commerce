using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace KeycapStore.Web.Security;

public static class LoginRedirect
{
    public static Func<RedirectContext<CookieAuthenticationOptions>, Task> BackToTheFormPage(
        Func<RedirectContext<CookieAuthenticationOptions>, Task> redirect) =>
        context =>
        {
            var request = context.Request;
            if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            {
                var formPage = FormPage(request);
                context.RedirectUri = request.PathBase + context.Options.LoginPath
                    + (formPage is null ? QueryString.Empty : QueryString.Create(context.Options.ReturnUrlParameter, formPage));
            }

            return redirect(context);
        };

    private static string? FormPage(HttpRequest request) =>
        Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
        && string.Equals(referer.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)
            ? referer.PathAndQuery
            : null;
}
