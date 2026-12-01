using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Data;
using PharmaLedger.Api.Infrastructure;
using PharmaLedger.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// ---------- Configuration ----------
builder.Services.Configure<AzureOptions>(builder.Configuration.GetSection("Azure"));
var azure = builder.Configuration.GetSection("Azure").Get<AzureOptions>() ?? new AzureOptions();
var authDisabled = builder.Configuration.GetValue<bool>("Authentication:Disabled");

// ---------- Database ----------
builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Default")));

// ---------- Azure Blob Storage (documents + long-term audit archive) ----------
builder.Services.AddSingleton(azure.Blob.CreateClient());
builder.Services.AddSingleton<AuditLogArchive>();
builder.Services.AddSingleton<DocumentStorage>();

// ---------- Azure Service Bus (audit log pipeline) ----------
// API -> Service Bus queue -> background consumer -> Blob archive.
// If Service Bus is not configured (local dev), events are written straight to the Blob archive.
if (azure.ServiceBus.IsConfigured)
{
    builder.Services.AddSingleton(azure.ServiceBus.CreateClient());
    builder.Services.AddSingleton<IAuditLogPublisher, ServiceBusAuditLogPublisher>();
    builder.Services.AddHostedService<AuditLogConsumerService>();
}
else
{
    builder.Services.AddSingleton<IAuditLogPublisher, DirectArchiveAuditLogPublisher>();
}

// ---------- Application services ----------
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<AuditTrail>();
builder.Services.AddScoped<LedgerService>();
builder.Services.AddScoped<OrderService>();

// ---------- AuthN / AuthZ ----------
if (!authDisabled)
{
    builder.Services
        .AddAuthentication(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(o =>
        {
            o.Authority = builder.Configuration["Authentication:Authority"];
            o.Audience = builder.Configuration["Authentication:Audience"];
            o.TokenValidationParameters.NameClaimType = "preferred_username";
            o.TokenValidationParameters.RoleClaimType = "roles";
        });
}
else
{
    builder.Services.AddAuthentication(); // no schemes: lets UseAuthentication() run as a no-op in local dev
}

builder.Services.AddAuthorization(o =>
{
    if (authDisabled)
    {
        // LOCAL DEVELOPMENT ONLY: every caller passes every policy.
        o.AddPolicy(Policies.Admin, p => p.RequireAssertion(_ => true));
        o.AddPolicy(Policies.Accountant, p => p.RequireAssertion(_ => true));
        o.AddPolicy(Policies.Compliance, p => p.RequireAssertion(_ => true));
    }
    else
    {
        o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        o.AddPolicy(Policies.Admin, p => p.RequireAuthenticatedUser().RequireRole("Admin"));
        o.AddPolicy(Policies.Accountant, p => p.RequireAuthenticatedUser().RequireRole("Accountant", "Admin"));
        o.AddPolicy(Policies.Compliance, p => p.RequireAuthenticatedUser().RequireRole("Compliance", "Admin"));
    }
});

// ---------- Web ----------
builder.Services.AddProblemDetails();
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    // Dev convenience. For production use EF Core migrations (see README).
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
    DbSeeder.Seed(db);

    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseExceptionHandler();
app.UseMiddleware<AuditLoggingMiddleware>();   // sees final status code of every /api call
app.UseMiddleware<ApiExceptionMiddleware>();   // maps domain errors to 4xx before the audit middleware sees them
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapControllers();

app.Run();
