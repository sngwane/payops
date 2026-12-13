using PayOps.BankFile.Data;
using PayOps.Worker;
using PayOps.Worker.Jobs;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayOps")
    ?? throw new InvalidOperationException("Connection string 'PayOps' is not configured (user-secrets or ConnectionStrings__PayOps).");

builder.Services.AddBankFileData(connectionString);
builder.Services.Configure<BankFileOptions>(builder.Configuration.GetSection(BankFileOptions.SectionName));
builder.Services.Configure<WorkerOptions>(builder.Configuration.GetSection(WorkerOptions.SectionName));

builder.Services.AddHostedService<BankRunCreationJob>();
builder.Services.AddHostedService<OutgoingFileDispatchJob>();
builder.Services.AddHostedService<IncomingFilePollingJob>();
builder.Services.AddHostedService<OutgoingQueueWatcherJob>();

var host = builder.Build();
host.Run();
