using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Onboarding;

public static class OnboardingServiceExtensions
{
    public static IServiceCollection AddOnboardingServices(this IServiceCollection services)
    {
        services.AddScoped<IOnboardingService, OnboardingService>();
        return services;
    }
}
