namespace PharmaLedger.Api.Infrastructure;

/// <summary>Policy names double as the app roles expected in the token's "roles" claim.</summary>
public static class Policies
{
    public const string Admin = "Admin";
    public const string Accountant = "Accountant";   // Accountant or Admin
    public const string Compliance = "Compliance";   // Compliance or Admin
}

public interface ICurrentUser
{
    string Name { get; }
    string CorrelationId { get; }
    /// <summary>True only when Authentication:Disabled=true (local development). Maker-checker rules are relaxed.</summary>
    bool IsDevBypass { get; }
}

public class CurrentUser(IHttpContextAccessor http, IConfiguration config) : ICurrentUser
{
    public bool IsDevBypass => config.GetValue<bool>("Authentication:Disabled");

    public string Name
    {
        get
        {
            var user = http.HttpContext?.User;
            var name = user?.Identity?.Name
                       ?? user?.FindFirst("preferred_username")?.Value
                       ?? user?.FindFirst("sub")?.Value;
            return name ?? (IsDevBypass ? "dev-user" : "system");
        }
    }

    public string CorrelationId => http.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}
