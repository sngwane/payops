using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayOps.BankFile.Data.Formats;

namespace PayOps.BankFile.Data;

public static class BankFileDataServiceCollectionExtensions
{
    public static IServiceCollection AddBankFileData(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<BankFileDbContext>(options => options.UseSqlServer(connectionString));
        services.AddSingleton<IBankFileFormat, NedbankBankFileFormat>();
        services.AddSingleton<BusinessCalendar>();
        services.AddScoped<BankRunService>();
        services.AddScoped<IncomingBankFileService>();
        services.AddScoped<BankProfileService>();
        services.AddScoped<JobLeaseService>();
        return services;
    }
}
