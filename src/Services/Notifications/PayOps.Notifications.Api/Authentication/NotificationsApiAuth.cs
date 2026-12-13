using PayOps.ServiceDefaults;

namespace PayOps.Notifications.Api.Authentication;

public static class NotificationsApiAuth
{
    public const string ReadPolicy = "NotificationsRead";
    public const string OperatePolicy = "NotificationsOperate";
    public const string AdminPolicy = "NotificationsAdmin";

    public static IServiceCollection AddNotificationsApiAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddPayOpsEntraAuthentication(configuration, environment);
        services.AddAuthorizationBuilder()
            .AddPolicy(ReadPolicy, policy => policy.RequireRole(PayOpsRoles.Reader, PayOpsRoles.Operator, PayOpsRoles.Approver, PayOpsRoles.ClientAdmin))
            .AddPolicy(OperatePolicy, policy => policy.RequireRole(PayOpsRoles.Operator))
            .AddPolicy(AdminPolicy, policy => policy.RequireRole(PayOpsRoles.ClientAdmin));
        return services;
    }
}
