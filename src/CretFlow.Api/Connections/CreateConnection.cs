using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Connections;

// Saves the app details of a new connection, which stays Pending until its first authorization. A secret that expires
// within 30 days raises its expiry item in the same save (REQ-012).
internal sealed partial class CreateConnection(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    AuthorizationProfiles profiles,
    ICredentialProtector protector,
    ConnectionAttention attention,
    TimeProvider timeProvider,
    IOptions<CretFlowOptions> options,
    ILogger<CreateConnection> logger)
{
    private readonly ConnectionAttention _attention = attention;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AuthorizationProfiles _profiles = profiles;
    private readonly ICredentialProtector _protector = protector;
    private readonly IOptions<CretFlowOptions> _options = options;
    private readonly ILogger<CreateConnection> _logger = logger;

    public async Task<CreateConnectionOutcome> ExecuteAsync(CreateConnectionRequest request, CancellationToken cancellationToken)
    {
        var profile = _profiles.Find(request.Provider);
        if (profile is null)
        {
            return new CreateConnectionOutcome.Invalid(new() { ["provider"] = ["CretFlow cannot connect to this provider yet."] });
        }

        var settings = request.ProviderSettings.ToSettings();
        var secret = request.Secret?.Trim();
        var secretCheck = Connection.CheckSecret(request.Provider, settings, hasSecret: secret is not null, hasExpiry: request.SecretExpiresOn is not null);
        var validation = profile.ValidateSettings(new ProviderSettingsCandidate(settings, secret is not null, request.SecretExpiresOn, _options.Value.PublicUri()));
        if (validation is not ProviderSettingsValidation.Valid valid || secretCheck is not SecretCheck.Accepted)
        {
            return new CreateConnectionOutcome.Invalid(Errors(validation, secretCheck).ByField());
        }

        if (await _connections.FindByLabelAsync(request.Label, cancellationToken) is { } existing)
        {
            return new CreateConnectionOutcome.DuplicateLabel(existing);
        }

        var protectedSecret = secret is null ? (ProtectedCredential?)null : _protector.Protect(CredentialKind.ClientSecret, secret);
        var appDetails = new ConnectionAppDetails(valid.Settings, protectedSecret, request.SecretExpiresOn);
        var connection = Connection.Create(Guid.NewGuid(), request.Provider, request.Label, appDetails, profile.GetRequiredScopes(valid.Settings, CalendarDetail.Basic));
        _connections.Add(connection);
        await _attention.CheckSecretAsync(connection, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogCreated(_logger, connection.Id, connection.Provider);
        return new CreateConnectionOutcome.Created(connection);
    }

    private static List<ProviderSettingsError> Errors(ProviderSettingsValidation validation, SecretCheck secretCheck)
    {
        var profileErrors = validation is ProviderSettingsValidation.Invalid invalid ? invalid.Errors : [];
        return profileErrors.WithSecretCheck(secretCheck);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} to {Provider} created; it waits for its first authorization")]
    private static partial void LogCreated(ILogger logger, Guid connectionId, string provider);
}

internal abstract record CreateConnectionOutcome
{
    private CreateConnectionOutcome()
    {
    }

    public sealed record Created(Connection Connection) : CreateConnectionOutcome;

    public sealed record Invalid(Dictionary<string, string[]> Errors) : CreateConnectionOutcome;

    public sealed record DuplicateLabel(Connection Existing) : CreateConnectionOutcome;
}
