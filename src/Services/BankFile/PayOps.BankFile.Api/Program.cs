using System.Text.Json.Serialization;
using PayOps.BankFile.Api.Authentication;
using PayOps.BankFile.Api.Endpoints;
using PayOps.BankFile.Data;
using PayOps.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayOps")
    ?? throw new InvalidOperationException("Connection string 'PayOps' is not configured (user-secrets or ConnectionStrings__PayOps).");

builder.Services.AddBankFileData(connectionString);
builder.Services.Configure<BankFileOptions>(builder.Configuration.GetSection(BankFileOptions.SectionName));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddBankFileApiAuth(builder.Configuration, builder.Environment);
builder.Services.AddPayOpsApiDefaults().AddDbContextCheck<BankFileDbContext>();

var app = builder.Build();

app.UsePayOpsApiDefaults();
app.MapBankFileEndpoints();

app.Run();

namespace PayOps.BankFile.Api
{
    public sealed class BankFileApiMarker;
}
