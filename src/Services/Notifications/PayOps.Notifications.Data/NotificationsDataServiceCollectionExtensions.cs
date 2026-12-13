using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayOps.Notifications.Data.Templates;
using PayOps.Notifications.Data.Transports;

namespace PayOps.Notifications.Data;

public static class NotificationsDataServiceCollectionExtensions
{
    public static IServiceCollection AddNotificationsData(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<NotificationsDbContext>(options => options.UseSqlServer(connectionString));
        services.AddHttpClient(HttpWebhookSmsSender.HttpClientName);
        services.AddSingleton<INotificationTemplateRenderer, DefaultNotificationTemplateRenderer>();
        services.AddScoped<IEmailSender, MailKitSmtpEmailSender>();
        services.AddScoped<ISmsSender, HttpWebhookSmsSender>();
        services.AddScoped<NotificationDispatchService>();
        services.AddScoped<NotificationQueryService>();
        services.AddScoped<ClientContactService>();
        return services;
    }
}
