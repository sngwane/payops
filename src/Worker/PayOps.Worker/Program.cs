using PayOps.BankFile.Data;
using PayOps.Notifications.Data;
using PayOps.Worker;
using PayOps.Worker.Jobs;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayOps")
    ?? throw new InvalidOperationException("Connection string 'PayOps' is not configured (user-secrets or ConnectionStrings__PayOps).");

builder.Services.AddBankFileData(connectionString);
builder.Services.AddNotificationsData(connectionString);
builder.Services.Configure<BankFileOptions>(builder.Configuration.GetSection(BankFileOptions.SectionName));
builder.Services.Configure<NotificationsOptions>(builder.Configuration.GetSection(NotificationsOptions.SectionName));
builder.Services.Configure<WorkerOptions>(builder.Configuration.GetSection(WorkerOptions.SectionName));

builder.Services.AddHostedService<BankRunCreationJob>();
builder.Services.AddHostedService<OutgoingFileDispatchJob>();
builder.Services.AddHostedService<IncomingFilePollingJob>();
builder.Services.AddHostedService<OutgoingQueueWatcherJob>();
builder.Services.AddHostedService<NotificationDispatchJob>();

var host = builder.Build();
host.Run();
