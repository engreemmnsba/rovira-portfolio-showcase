// Sample from rovira.dev (ASP.NET Core portfolio site + admin panel) by Reem Mansour.
// Production setup: fixed Kestrel URL behind nginx, persisted Data Protection keys, cookie auth, rate limits, forwarded headers.
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using RoviraPortfolio.Data;
using RoviraPortfolio.Filters;
using RoviraPortfolio.Middleware;
using RoviraPortfolio.Options;
using RoviraPortfolio.Services;

var builder = WebApplication.CreateBuilder(args);
var dataProtectionKeysDir = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys");
Directory.CreateDirectory(dataProtectionKeysDir);

// الإنتاج: منفذ ثابت لـ Nginx/systemd (appsettings.Production.json → "urls" أو ASPNETCORE_URLS).
if (builder.Environment.IsProduction())
{
    var listen = builder.Configuration["urls"]
        ?? builder.Configuration["Urls"]
        ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
    if (!string.IsNullOrWhiteSpace(listen))
        builder.WebHost.UseUrls(listen.Trim());
}

builder.Services.Configure<AdminAuthOptions>(builder.Configuration.GetSection(AdminAuthOptions.SectionName));
builder.Services.Configure<UploadOptions>(builder.Configuration.GetSection(UploadOptions.SectionName));
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection(SmtpOptions.SectionName));
builder.Services.Configure<ContactOptions>(builder.Configuration.GetSection(ContactOptions.SectionName));
builder.Services.AddDbContext<ApplicationDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Default") ?? "Data Source=App_Data/rovira.db"));

builder.Services.AddScoped<ISiteSettingsProvider, SiteSettingsProvider>();
builder.Services.AddScoped<SiteSettingsFilter>();
builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<IFileStorageService, LocalApkStorageService>();
builder.Services.AddSingleton<IImageMediaService, ImageMediaService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddDataProtection()
    .SetApplicationName("RoviraPortfolio")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysDir));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Admin/Account/Login";
        o.LogoutPath = "/Admin/Account/Logout";
        o.AccessDeniedPath = "/Admin/Account/Login";
        o.Cookie.Name = "rovira_admin";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.SlidingExpiration = true;
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
    });

builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("Admin", p => p.RequireAuthenticatedUser());
});

builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "RequestVerificationToken";
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = (int)HttpStatusCode.TooManyRequests;
    options.AddPolicy("login", http =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 8,
                Window = TimeSpan.FromMinutes(10),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            }));
    options.AddPolicy("contact", http =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 12,
                Window = TimeSpan.FromHours(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            }));
    options.AddPolicy("password_reset", http =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(15),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            }));
});

builder.Services.AddControllersWithViews();

var app = builder.Build();

// خلف Nginx على نفس السيرفر: نثق بـ X-Forwarded-* القادمة من البروكسي حتى يصير Request.Scheme = https
// (بدونها غالباً يفشل Anti-forgery بعد POST ويعطي 400). Kestrel هنا على 127.0.0.1 فقط فلا خطر من الإنترنت المباشر.
var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    ForwardLimit = 2
};
forwardedHeadersOptions.KnownIPNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeadersOptions);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
// صفحات المدارس على دومينها الفرعي (<school>.rovira.dev ← wwwroot/<school>) قبل الملفات الثابتة.
app.UseMiddleware<SchoolHostMiddleware>();
app.UseStaticFiles();

// صور المشاريع المرفوعة من لوحة التحكم (App_Data/uploads/media → /media) بكاش طويل؛ أسماء الملفات فريدة.
var mediaRoot = ImageMediaService.RootDir(app.Environment);
Directory.CreateDirectory(mediaRoot);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(mediaRoot),
    RequestPath = ImageMediaService.RequestPath,
    OnPrepareResponse = ctx =>
        ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable"
});
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<AdminHostRedirectMiddleware>();

app.MapStaticAssets();

app.MapControllerRoute(
        name: "areas",
        pattern: "{area:exists}/{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

await DbInitializer.MigrateAndSeedAsync(app).ConfigureAwait(false);

app.Run();
