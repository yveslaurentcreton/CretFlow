using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Flows;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// Only the instance that holds the instance lease works on flows (REQ-044): every request under /api/flows on another
// instance answers 503 and changes nothing. The node catalogue reads nothing stored and answers there too.
public sealed class FlowsInstanceNotActiveTests : IDisposable
{
    private static readonly string[] WatchedTables = ["Flows", "FlowVersions", "FlowDefaults", "Connections"];

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task EveryFlowEndpoint_OnTheInstanceWithoutTheLease_AnswersInstanceNotActiveAndChangesNothing()
    {
        // Arrange
        Guid flowId;
        System.Text.Json.Nodes.JsonObject definition;
        using (var seeding = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var owner = await Browser.WithOwnerAsync(seeding);
            (flowId, _, _, definition) = await FlowSeed.MirrorAsync(seeding);
        }

        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
        using var first = new CretFlowApplication(_directory).WithSyntheticProfiles();
        first.Start();
        using var second = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = new Browser(second);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        var before = Tables();
        var requests = FlowEndpoints(second)
            .SelectMany(endpoint => Methods(endpoint).Select(method => (Method: method, Path: SamplePath(endpoint, flowId))))
            .ToList();

        // Act
        var answers = new List<(string Request, HttpResponseMessage Response)>();
        foreach (var (method, path) in requests)
        {
            var body = method is "GET" or "DELETE" ? null : new { definition, expectedVersion = 1 };
            answers.Add(($"{method} {path}", await browser.SendAsync(new HttpMethod(method), path, body)));
        }

        using var nodeTypes = await browser.SendAsync(HttpMethod.Get, Api.Flows.FlowEndpoints.NodeTypesPath);

        // Assert
        Assert.True(requests.Count >= 10, $"Only {requests.Count} requests under {FlowRoutes.Prefix}, {FlowManagementRoutes.TemplatesPath} and {FlowManagementRoutes.DefaultsPath}.");
        foreach (var (request, response) in answers)
        {
            using (response)
            {
                Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{request} answered {response.StatusCode}.");
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
                Assert.Equal(InstanceLeaseGate.Reason, problem.GetProperty("reason").GetString());
            }
        }

        Assert.Equal(before, Tables());
        Assert.Equal(HttpStatusCode.OK, nodeTypes.StatusCode);
    }

    // An endpoint added under /api/flows without the group helper fails here.
    [Fact]
    public void RouteTable_EveryFlowEndpoint_HasTheGateAndTheNodeCatalogueHasNot()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var endpoints = application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        // Assert
        var flowEndpoints = endpoints.Where(IsUnderFlows).ToList();
        Assert.NotEmpty(flowEndpoints);
        Assert.All(flowEndpoints, endpoint => Assert.True(
            endpoint.Metadata.GetMetadata<RequiresInstanceLease>() is { CheckedByHandler: false },
            $"{endpoint.RoutePattern.RawText} is not mapped through {nameof(FlowRoutes.MapFlowsGroup)}."));
        var catalogue = Assert.Single(endpoints, endpoint => endpoint.RoutePattern.RawText == Api.Flows.FlowEndpoints.NodeTypesPath);
        Assert.Null(catalogue.Metadata.GetMetadata<RequiresInstanceLease>());
    }

    // The flows, the flow templates and the flow defaults: everything that reads or writes stored flow data.
    internal static bool IsUnderFlows(RouteEndpoint endpoint) =>
        endpoint.RoutePattern.RawText is { } pattern
        && new[] { FlowRoutes.Prefix, FlowManagementRoutes.TemplatesPath, FlowManagementRoutes.DefaultsPath }
            .Any(prefix => pattern == prefix || pattern.StartsWith(prefix + "/", StringComparison.Ordinal));

    private static List<RouteEndpoint> FlowEndpoints(CretFlowApplication application) =>
        [.. application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(IsUnderFlows)];

    private static IReadOnlyList<string> Methods(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? throw new InvalidOperationException($"{endpoint.RoutePattern.RawText} has no method.");

    private static string SamplePath(RouteEndpoint endpoint, Guid flowId) =>
        "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment => segment.Parts.Single() switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart { Name: "id" } => flowId.ToString(),
            var part => throw new InvalidOperationException($"No sample for {part} in {endpoint.RoutePattern.RawText}."),
        }));

    private string Tables() =>
        string.Join('\n', WatchedTables.Select(table =>
        {
            using var connection = SqliteFile.Open(_directory.DatabasePath);
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY 1";
            using var reader = command.ExecuteReader();
            var rows = new List<string> { table };
            while (reader.Read())
            {
                rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? "null" : reader.GetValue(index).ToString())));
            }

            return string.Join('\n', rows);
        }));
}
