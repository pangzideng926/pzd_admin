using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Quality;

public static class QualityServiceExtensions
{
    public static IServiceCollection AddQualityServices(this IServiceCollection services)
    {
        services.AddScoped<INonconformingReviewService, NonconformingReviewService>();
        return services;
    }
}
