using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using FluentValidation;

namespace CretFlow.Api.Flows;

internal static class FlowsServiceCollectionExtensions
{
    // Node types are scoped, so that the run behaviour later added to a type can take scoped and typed-client services;
    // the catalogue and the validator follow them.
    public static IServiceCollection AddFlows(this IServiceCollection services)
    {
        services.AddScoped<INodeType, CalendarShapeNodeType>();
        services.AddScoped<NodeTypeCatalogue>();
        services.AddScoped<FlowDefinitionValidator>();
        services.AddScoped<IFlowRepository, FlowRepository>();
        services.AddScoped<GetFlow>();
        services.AddScoped<SaveFlowDefinition>();
        services.AddScoped<FlowMirrors>();
        services.AddScoped<ListFlowVersions>();
        services.AddSingleton<IValidator<SaveFlowDefinitionRequest>, SaveFlowDefinitionRequestValidator>();
        services.AddFlowManagement();
        services.AddFlowDeletion();
        services.AddStopMarkers();
        return services;
    }
}
