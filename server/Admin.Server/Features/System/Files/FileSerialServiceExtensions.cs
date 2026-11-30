using Admin.Framework.Storage;
using Admin.Server.Features.System.Files;
using Admin.Server.Features.System.SerialRules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.System;

public static class FileSerialServiceExtensions
{
    public static IServiceCollection AddFileAndSerialServices(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        if (configuration is not null)
        {
            services.Configure<FileStorageOptions>(configuration.GetSection(FileStorageOptions.SectionName));
        }
        else
        {
            services.AddOptions<FileStorageOptions>();
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IFileStorage, LocalFileStorage>();
        services.TryAddScoped<IFileService, FileService>();
        services.TryAddScoped<ISerialNumberGenerator, SerialNumberGenerator>();
        services.TryAddScoped<ISerialRuleService, SerialRuleService>();

        return services;
    }
}
