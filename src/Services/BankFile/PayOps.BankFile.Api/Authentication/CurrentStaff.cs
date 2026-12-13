using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using PayOps.BankFile.Data;

namespace PayOps.BankFile.Api.Authentication;

/// <summary>
/// Resolves the signed-in staff member from Entra ID claims (oid -> AppUser.ExternalId).
/// Outside Production/Staging a caller without an oid is mapped deterministically by username.
/// </summary>
public sealed class CurrentStaff(IHttpContextAccessor accessor, IHostEnvironment environment)
{
    public const string DevelopmentUsername = "dev.user";

    public StaffIdentity? Identity => Resolve(accessor.HttpContext?.User);

    private StaffIdentity? Resolve(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
            return null;

        var name = user.FindFirstValue("name") ?? user.Identity.Name;
        var username = user.FindFirstValue("preferred_username") ?? user.FindFirstValue("upn") ?? name;
        var objectId = user.FindFirstValue("oid") ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier");

        if (Guid.TryParse(objectId, out var externalId))
            return new StaffIdentity(
                externalId,
                username ?? externalId.ToString(),
                user.FindFirstValue("email") ?? user.FindFirstValue("preferred_username"),
                user.FindFirstValue("given_name"),
                user.FindFirstValue("family_name"));

        if (environment.IsProduction() || environment.IsStaging())
            return null;

        var devName = username is null or "developer" ? DevelopmentUsername : username;
        return new StaffIdentity(new Guid(MD5.HashData(Encoding.UTF8.GetBytes("payops-dev:" + devName))), devName, null, devName, "(development)");
    }
}
