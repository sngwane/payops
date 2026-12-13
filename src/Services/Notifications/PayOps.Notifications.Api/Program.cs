using System.Text.Json.Serialization;
using PayOps.Notifications.Api.Authentication;
using PayOps.Notifications.Api.Endpoints;
using PayOps.Notifications.Data;
using PayOps.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayOps")
    ?? throw new InvalidOperationException("Connection string 'PayOps' is not configured (user-secrets or ConnectionStrings__PayOps).");

builder.Services.AddNotificationsData(connectionString);
builder.Services.Configure<NotificationsOptions>(builder.Configuration.GetSection(NotificationsOptions.SectionName));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddNotificationsApiAuth(builder.Configuration, builder.Environment);
builder.Services.AddPayOpsApiDefaults().AddDbContextCheck<NotificationsDbContext>();

var app = builder.Build();

app.UsePayOpsApiDefaults();
app.MapNotificationsEndpoints();

app.Run();

namespace PayOps.Notifications.Api
{
    public sealed class NotificationsApiMarker;
}
