using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using ShrinkFrame.Web.Configuration;

namespace ShrinkFrame.Web.Pages.Account;

[AllowAnonymous]
public sealed class LoginModel(IOptions<PasswordAuthenticationOptions> configured) : PageModel
{
    public string ReturnUrl { get; private set; } = "/";

    public string? Error { get; private set; }

    public void OnGet(string? returnUrl = null)
    {
        ReturnUrl = LocalReturnUrl(returnUrl);
    }

    public async Task<IActionResult> OnPostAsync(string? password, string? returnUrl)
    {
        ReturnUrl = LocalReturnUrl(returnUrl);
        if (!PasswordMatches(password, configured.Value.Password))
        {
            Error = "Invalid password.";
            return Page();
        }

        var identity = new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.Name, "operator") },
            CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity));
        return LocalRedirect(ReturnUrl);
    }

    private string LocalReturnUrl(string? returnUrl) =>
        string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl) ? "/" : returnUrl;

    private static bool PasswordMatches(string? candidate, string expected)
    {
        if (candidate is null) return false;
        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(candidateHash, expectedHash);
    }
}
