// Sample from rovira.dev (ASP.NET Core portfolio site + admin panel) by Reem Mansour.
// Admin auth: BCrypt login with rate limit + audit, and single-use, hashed, 30-minute password-reset tokens.
// Three parts combined: Areas/Admin/Controllers/AccountController.cs, the admin bootstrap from Data/DbInitializer.cs,
// and Tools/HashPassword/Program.cs. Views and unrelated code are omitted.

// ===== Areas/Admin/Controllers/AccountController.cs =====
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using RoviraPortfolio.Data;
using RoviraPortfolio.Models;
using RoviraPortfolio.Services;

namespace RoviraPortfolio.Areas.Admin.Controllers;

[Area("Admin")]
public class AccountController(ApplicationDbContext db, IAuditService audit, IEmailSender emailSender) : Controller
{
    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        ViewBag.ReturnUrl = returnUrl;
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login([FromForm] string email, [FromForm] string password, string? returnUrl,
        CancellationToken cancellationToken)
    {
        var admin = await db.AdminCredentials.AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (admin is null || string.IsNullOrWhiteSpace(admin.Email) || string.IsNullOrWhiteSpace(admin.PasswordHash))
        {
            ModelState.AddModelError("", "لم يتم تهيئة حساب المسؤول في الإعدادات.");
            return View();
        }

        var normalizedEmail = (email ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(password)
            || !string.Equals(normalizedEmail, admin.Email, StringComparison.OrdinalIgnoreCase)
            || !BCrypt.Net.BCrypt.Verify(password, admin.PasswordHash))
        {
            ModelState.AddModelError("", "الإيميل أو كلمة المرور غير صحيحة.");
            await audit.LogAsync("login_failed", "Account", null, cancellationToken).ConfigureAwait(false);
            return View();
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.Name, "admin"),
            new Claim(ClaimTypes.Email, admin.Email)
        };
        var id = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(id),
            new AuthenticationProperties { IsPersistent = false }).ConfigureAwait(false);

        await audit.LogAsync("login_ok", "Account", null, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);
        return RedirectToAction("Index", "Home", new { area = "Admin" });
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPassword()
    {
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("password_reset")]
    public async Task<IActionResult> ForgotPassword([FromForm] string email, CancellationToken cancellationToken)
    {
        var normalized = (email ?? "").Trim().ToLowerInvariant();
        var admin = await db.AdminCredentials.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (admin is null || string.IsNullOrWhiteSpace(admin.Email))
        {
            TempData["Ok"] = "إذا كان البريد موجودًا، أرسلنا رابط إعادة التعيين.";
            return RedirectToAction(nameof(ForgotPassword));
        }

        if (string.Equals(normalized, admin.Email, StringComparison.OrdinalIgnoreCase))
        {
            var rawToken = GenerateToken();
            var hash = HashToken(rawToken);
            db.AdminPasswordResetTokens.Add(new AdminPasswordResetToken
            {
                AdminCredentialId = admin.Id,
                TokenHash = hash,
                ExpiresUtc = DateTime.UtcNow.AddMinutes(30),
                CreatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var resetUrl = Url.Action(nameof(ResetPassword), "Account", new { area = "Admin", token = rawToken },
                Request.Scheme, Request.Host.ToString());
            if (!string.IsNullOrWhiteSpace(resetUrl))
            {
                var body = $"""
                            <p>مرحبًا،</p>
                            <p>اضغطي الرابط التالي لإعادة تعيين كلمة مرور لوحة Rovira:</p>
                            <p><a href="{resetUrl}">{resetUrl}</a></p>
                            <p>صلاحية الرابط 30 دقيقة.</p>
                            """;
                await emailSender.SendAsync(admin.Email, "Rovira - إعادة تعيين كلمة المرور", body, cancellationToken)
                    .ConfigureAwait(false);
            }

            await audit.LogAsync("password_reset_requested", "Account", admin.Email, cancellationToken).ConfigureAwait(false);
        }

        TempData["Ok"] = "إذا كان البريد موجودًا، أرسلنا رابط إعادة التعيين.";
        return RedirectToAction(nameof(ForgotPassword));
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> ResetPassword(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
            return BadRequest("رمز غير صالح.");
        var valid = await IsResetTokenValidAsync(token, cancellationToken).ConfigureAwait(false);
        if (!valid)
            return BadRequest("انتهت صلاحية الرابط أو أنه غير صالح.");
        ViewBag.Token = token;
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("password_reset")]
    public async Task<IActionResult> ResetPassword([FromForm] string token, [FromForm] string password,
        [FromForm] string confirmPassword, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
            return BadRequest("رمز غير صالح.");
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            ModelState.AddModelError("", "كلمة المرور يجب أن تكون 8 أحرف على الأقل.");
            ViewBag.Token = token;
            return View();
        }
        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
        {
            ModelState.AddModelError("", "تأكيد كلمة المرور غير مطابق.");
            ViewBag.Token = token;
            return View();
        }

        var tokenHash = HashToken(token);
        var row = await db.AdminPasswordResetTokens
            .Include(x => x.AdminCredential)
            .FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken).ConfigureAwait(false);
        if (row is null || row.UsedUtc != null || row.ExpiresUtc < DateTime.UtcNow)
            return BadRequest("انتهت صلاحية الرابط أو أنه غير صالح.");

        row.AdminCredential.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
        row.AdminCredential.UpdatedUtc = DateTime.UtcNow;
        row.UsedUtc = DateTime.UtcNow;

        var otherTokens = await db.AdminPasswordResetTokens
            .Where(x => x.AdminCredentialId == row.AdminCredentialId && x.Id != row.Id && x.UsedUtc == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var t in otherTokens)
            t.UsedUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await audit.LogAsync("password_reset_completed", "Account", row.AdminCredential.Email, cancellationToken)
            .ConfigureAwait(false);
        TempData["Ok"] = "تم تغيير كلمة المرور بنجاح. يمكنك تسجيل الدخول الآن.";
        return RedirectToAction(nameof(Login));
    }

    [HttpPost]
    [Authorize(Policy = "Admin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme).ConfigureAwait(false);
        return RedirectToAction(nameof(Login));
    }

    private async Task<bool> IsResetTokenValidAsync(string token, CancellationToken cancellationToken)
    {
        var tokenHash = HashToken(token);
        return await db.AdminPasswordResetTokens.AsNoTracking()
            .AnyAsync(x => x.TokenHash == tokenHash && x.UsedUtc == null && x.ExpiresUtc >= DateTime.UtcNow, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string HashToken(string token)
    {
        var data = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(data);
    }
}

// ===== Data/DbInitializer.cs (excerpt) =====
    private static async Task EnsureAdminCredentialAsync(ApplicationDbContext db, AdminAuthOptions auth,
        ILogger logger, CancellationToken cancellationToken)
    {
        var row = await db.AdminCredentials.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            // No built-in default password: the first admin is created only from a
            // configured hash (env var AdminAuth__PasswordHash / user-secrets).
            // Until then the login page reports the account as not configured.
            if (string.IsNullOrWhiteSpace(auth.PasswordHash))
            {
                logger.LogWarning("No admin account exists and AdminAuth:PasswordHash is not set. " +
                                  "Set it (env var AdminAuth__PasswordHash) and restart to create the admin.");
                return;
            }

            db.AdminCredentials.Add(new AdminCredential
            {
                Email = string.IsNullOrWhiteSpace(auth.AdminEmail) ? "admin@example.com" : auth.AdminEmail.Trim().ToLowerInvariant(),
                PasswordHash = auth.PasswordHash.Trim(),
                UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var changed = false;
        if (string.IsNullOrWhiteSpace(row.Email) && !string.IsNullOrWhiteSpace(auth.AdminEmail))
        {
            row.Email = auth.AdminEmail.Trim().ToLowerInvariant();
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(row.PasswordHash) && !string.IsNullOrWhiteSpace(auth.PasswordHash))
        {
            row.PasswordHash = auth.PasswordHash.Trim();
            row.UpdatedUtc = DateTime.UtcNow;
            changed = true;
        }

        if (changed)
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

// ===== Tools/HashPassword/Program.cs =====
if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run --project Tools/HashPassword -- <plain-password>");
    return 1;
}

var plain = string.Join(' ', args);
Console.WriteLine(BCrypt.Net.BCrypt.HashPassword(plain, workFactor: 12));
return 0;
