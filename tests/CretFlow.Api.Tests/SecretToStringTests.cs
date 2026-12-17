using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Tests;

// No type of the API or the connectors prints a secret, code, verifier, password or token in ToString, as a log
// message, an exception or a debugger would show it (REQ-055). The rule that finds them: every concrete, non-generic
// type, public or not and nested ones included, with an instance property of type string or ProtectedCredential whose
// name contains Secret, Password, Verifier or Token (not TokenType), or is Code, State, BrowserBinding, or ends with
// AuthorizationCode or SetupCode, except the properties in NotSecret. Each is built without its constructor, every such property gets a plainly synthetic
// value, and its ToString must show none of them.
public sealed partial class SecretToStringTests
{
    // Names the rule finds that hold no secret: a connection's or a flow's state as the API shows it, a provider's error
    // code, the code of a problem in a flow's definition, and what a profile tells the owner to do when a sign-in brought
    // no refresh token.
    private static readonly HashSet<string> NotSecret =
    [
        "CretFlow.Connectors.Google.GoogleAuthorizationProfile.RefreshTokenMissingAction",
        "CretFlow.Connectors.Microsoft365.Microsoft365AuthorizationProfile.RefreshTokenMissingAction",
        "CretFlow.Api.Flows.GetFlowResponse.State",
        "CretFlow.Api.Flows.CreateFlowResponse.State",
        "CretFlow.Api.Flows.ListFlowsResponse+Item.State",
        "CretFlow.Api.Flows.FlowDefinitionProblem.Code",
        "CretFlow.Connectors.Flows.NodeSettingsProblem.Code",
        "CretFlow.Api.Connections.CreateConnectionResponse.State",
        "CretFlow.Api.Connections.GetConnectionResponse.State",
        "CretFlow.Api.Connections.ListConnectionsResponse+Connection.State",
        "CretFlow.Connectors.Authorization.ProviderErrorExplanation.Code",
        "CretFlow.Connectors.Microsoft365.Graph.GraphDeltaAnswer+SyncStateRejected.Code",
        "CretFlow.Connectors.Microsoft365.Graph.GraphDeltaAnswer+Refused.Code",
        "CretFlow.Connectors.Microsoft365.Graph.GraphDeltaAnswer+Forbidden.Code",
        "CretFlow.Connectors.Microsoft365.Graph.GraphEventAnswer+Refused.Code",
        "CretFlow.Connectors.Microsoft365.Graph.GraphEventAnswer+Forbidden.Code",
        "CretFlow.Connectors.Microsoft365.Graph.GraphInstancesAnswer+Refused.Code",
        "CretFlow.Connectors.Microsoft365.Graph.GraphInstancesAnswer+Forbidden.Code",
    ];

    public static TheoryData<string> TypesThatCarrySecrets()
    {
        var data = new TheoryData<string>();
        foreach (var type in CandidateTypes())
        {
            data.Add(type.AssemblyQualifiedName!);
        }

        return data;
    }

    [Fact]
    public void TypesThatCarrySecrets_IncludeTheRequestsAndAnswersOfTheOAuthClient()
    {
        // Arrange
        var expected = new[]
        {
            typeof(CreateConnectionRequest),
            typeof(StartAuthorizationRequest),
            typeof(ReplaceConnectionSecretRequest),
            typeof(AuthorizationAnswer),
            typeof(CachedAccessToken),
            typeof(TokenResponse),
            typeof(CretFlow.Api.Access.SignInRequest),
            typeof(CretFlow.Api.Access.SetUpOwnerRequest),
            typeof(CretFlow.Api.Access.ChangePasswordRequest),
        };

        // Act
        var found = CandidateTypes().ToHashSet();

        // Assert
        Assert.All(expected, type => Assert.Contains(type, found));
    }

    [Theory]
    [MemberData(nameof(TypesThatCarrySecrets))]
    public void ToString_TypeWithSyntheticSecrets_ShowsNoneOfThem(string typeName)
    {
        // Arrange
        var type = Type.GetType(typeName, throwOnError: true)!;
        var instance = RuntimeHelpers.GetUninitializedObject(type);
        var values = new List<string>();
        foreach (var property in SensitiveProperties(type))
        {
            var value = $"synthetic-{property.Name.ToLowerInvariant()}-value-{values.Count + 1}";
            if (Assign(instance, property, value))
            {
                values.Add(value);
            }
        }

        // Act
        var text = instance.ToString() ?? "";

        // Assert
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.DoesNotContain(value, text, StringComparison.Ordinal));
    }

    private static IEnumerable<Type> CandidateTypes() =>
        new[] { typeof(CretFlow.Api.HostSetup).Assembly, typeof(IAccessTokenSource).Assembly, typeof(CretFlow.Connectors.Microsoft365.Microsoft365AuthorizationProfile).Assembly, typeof(CretFlow.Connectors.Google.GoogleAuthorizationProfile).Assembly }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsAbstract && !type.IsInterface && !type.ContainsGenericParameters && !type.IsEnum && !typeof(Delegate).IsAssignableFrom(type))
            .Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .Where(type => SensitiveProperties(type).Any())
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

    private static IEnumerable<PropertyInfo> SensitiveProperties(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(property => property.GetIndexParameters().Length == 0)
            .Where(property => property.PropertyType == typeof(string) || property.PropertyType == typeof(ProtectedCredential) || property.PropertyType == typeof(ProtectedCredential?))
            .Where(property => SensitiveName().IsMatch(property.Name) && !NotSecret.Contains($"{type.FullName}.{property.Name}"));

    // Through the setter, private or init, or else the backing field of an auto-property.
    private static bool Assign(object instance, PropertyInfo property, string value)
    {
        object boxed = property.PropertyType == typeof(string) ? value : new ProtectedCredential(value);
        if (property.GetSetMethod(nonPublic: true) is { } setter)
        {
            setter.Invoke(instance, [boxed]);
            return true;
        }

        var field = property.DeclaringType!.GetField($"<{property.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null)
        {
            return false;
        }

        field.SetValue(instance, boxed);
        return true;
    }

    [GeneratedRegex("^(?!TokenType$)(.*(Secret|Password|Verifier|Token).*|Code|State|BrowserBinding|.*AuthorizationCode|.*SetupCode)$")]
    private static partial Regex SensitiveName();
}
