using AlfaVovremya.Application.Collection;
using AlfaVovremya.Infrastructure.Documents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlfaVovremya.Infrastructure;

public static class PilotDocumentReaderExtensions
{
    public static IServiceCollection AddPilotDocumentReader(this IServiceCollection services)
    {
        services.TryAddSingleton<IPilotDocumentReader, PilotDocumentReader>();
        return services;
    }
}
