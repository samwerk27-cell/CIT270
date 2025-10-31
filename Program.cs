using System.Linq;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SpaceTransform.Data;
using System.Text.RegularExpressions;
using SpaceTransform.Services;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorPages();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IAvailabilityService, AvailabilityService>();
builder.Services.AddScoped<ILoyaltyService, LoyaltyService>();
builder.Services.AddScoped<ILoyaltyTierProvider, LoyaltyTierProvider>();
builder.Services.AddScoped<IRewardCatalogService, RewardCatalogService>();
builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();
builder.Services.AddScoped<ICartService, CartService>();
builder.Services.AddSingleton<IEmailService>(sp =>
{
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    var templatePath = Path.Combine(env.ContentRootPath, "EmailTemplates", "BaseEmailTemplate.html");
    return new EmailService(
        email: "chrysalis.restaurant.ccafe@gmail.com",
        password: "zgie wfxj ullo rnat",
        smtpServer: "smtp.gmail.com",
        smtpPort: 587,
        templatePath: templatePath
    );
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Login";
        options.LogoutPath = "/Logout";
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
    });
var configuredProvider = (builder.Configuration["Database:Provider"] ?? "Sqlite").Trim();
var provider = configuredProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase) ? "Postgres" : "Sqlite";
builder.Services.AddDbContext<SpaceTransform.Data.AppDbContext>(options =>
{
    if (provider == "Postgres")
    {
        var pgConn = builder.Configuration.GetConnectionString("Postgres") ?? string.Empty;
        var looksValid = pgConn.Contains("Host=", StringComparison.OrdinalIgnoreCase) && pgConn.Contains("Database=", StringComparison.OrdinalIgnoreCase);
        if (looksValid)
        {
            options.UseNpgsql(pgConn);
        }
        else
        {
            provider = "Sqlite";
            var sqliteConn = builder.Configuration.GetConnectionString("Sqlite") ?? "Data Source=space.db";
            var absoluteSqliteConn = NormalizeSqlitePath(sqliteConn, builder.Environment.ContentRootPath);
            options.UseSqlite(absoluteSqliteConn);
        }
    }
    else
    {
        var sqliteConn = builder.Configuration.GetConnectionString("Sqlite") ?? "Data Source=space.db";
        var absoluteSqliteConn = NormalizeSqlitePath(sqliteConn, builder.Environment.ContentRootPath);
        options.UseSqlite(absoluteSqliteConn);
    }
});
var app = builder.Build();
app.Logger.LogInformation("Database provider in use: {Provider}", provider);
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<SpaceTransform.Data.AppDbContext>();
    var loggerFactory = scope.ServiceProvider.GetRequiredService<ILoggerFactory>();
    var logger = loggerFactory.CreateLogger("DatabaseInitializer");
    DatabaseInitializer.InitializeAsync(db, logger).GetAwaiter().GetResult();
}
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/api/spaces/{id:int}/slots", async (
    int id,
    string? from,
    string? to,
    int? activityId,
    IAvailabilityService availabilityService,
    ILogger<Program> logger) =>
{
    if (!DateOnly.TryParse(from, out var fromDate))
    {
        fromDate = DateOnly.FromDateTime(DateTime.UtcNow);
    }
    if (!DateOnly.TryParse(to, out var toDate))
    {
        toDate = fromDate.AddDays(30);
    }
    if (toDate < fromDate)
    {
        (fromDate, toDate) = (toDate, fromDate);
    }
    var maxSpanDays = 120;
    if (toDate.DayNumber - fromDate.DayNumber > maxSpanDays)
    {
        toDate = fromDate.AddDays(maxSpanDays);
        logger.LogInformation("Slots range truncated to {Days} days for space {SpaceId}.", maxSpanDays, id);
    }
    var fromUtc = DateTime.SpecifyKind(fromDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
    var toUtcExclusive = DateTime.SpecifyKind(toDate.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
    var slots = await availabilityService.GetSlotsAsync(id, fromUtc, toUtcExclusive, activityId);
    var payload = slots.Select(slot => new
    {
        slot.Id,
        slot.SpaceId,
        slot.ActivityId,
        slot.ActivityTitle,
        slot.StartUtc,
        slot.EndUtc,
        slot.StartLocal,
        slot.EndLocal,
        slot.Timezone,
        slot.CapacityLeft,
        slot.Price,
        slot.Label
    });
    return Results.Ok(payload);
});
app.MapGet("/Welcome", (HttpContext context) =>
{
    if (context.User?.Identity?.IsAuthenticated ?? false)
    {
        if (context.User.IsInRole("Admin"))
        {
            return Results.Redirect("/Admin/Index");
        }
        return Results.Redirect("/Home");
    }
    return Results.Redirect("/");
}).AllowAnonymous();
app.MapRazorPages();
app.Run();
static string NormalizeSqlitePath(string connectionString, string contentRoot)
{
    try
    {
        var match = Regex.Match(connectionString, @"Data Source\s*=\s*([^;]+)", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var path = match.Groups[1].Value.Trim();
            if (!System.IO.Path.IsPathRooted(path))
            {
                var full = System.IO.Path.Combine(contentRoot, path);
                return Regex.Replace(connectionString, match.Groups[1].Value, full.Replace("\\", "/"));
            }
        }
    }
    catch
    {
    }
    return connectionString;
}
