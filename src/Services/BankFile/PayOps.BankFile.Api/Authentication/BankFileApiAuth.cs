using PayOps.ServiceDefaults;

namespace PayOps.BankFile.Api.Authentication;

public static class BankFileApiAuth
{
    public const string ReadPolicy = "BankFileRead";
    public const string OperatePolicy = "BankFileOperate";
    public const string ApprovePolicy = "BankFileApprove";
    public const string AdminPolicy = "BankFileAdmin";

    public static IServiceCollection AddBankFileApiAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddPayOpsEntraAuthentication(configuration, environment);
        services.AddAuthorizationBuilder()
            .AddPolicy(ReadPolicy, policy => policy.RequireRole(PayOpsRoles.Reader, PayOpsRoles.Operator, PayOpsRoles.Approver, PayOpsRoles.ClientAdmin))
            .AddPolicy(OperatePolicy, policy => policy.RequireRole(PayOpsRoles.Operator))
            .AddPolicy(ApprovePolicy, policy => policy.RequireRole(PayOpsRoles.Approver))
            .AddPolicy(AdminPolicy, policy => policy.RequireRole(PayOpsRoles.ClientAdmin));
        services.AddHttpContextAccessor();
        services.AddScoped<CurrentStaff>();
        return services;
    }
}
