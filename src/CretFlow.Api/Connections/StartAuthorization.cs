using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using FluentValidation;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Connections;

// Starts an authorization of a connection: a pending authorization with a fresh state, PKCE verifier and browser
// binding, and the provider's authorization URL for the browser. App details given for a re-authorization take
// effect only when the authorization succeeds, so a failed attempt cannot break a working connection.
internal sealed partial class StartAuthorization(
    IConnectionRepository connections,
    IPendingAuthorizationRepository pendingAuthorizations,
    IConnectionUsage usage,
    IUnitOfWork unitOfWork,
    AuthorizationProfiles profiles,
    ICredentialProtector protector,
    IOptions<CretFlowOptions> options,
    TimeProvider timeProvider,
    ILogger<StartAuthorization> logger)
{
    private static readonly HashSet<string> SharedParameters = new(StringComparer.Ordinal)
    {
        "response_type", "client_id", "redirect_uri", "scope", "state", "code_challenge", "code_challenge_method",
    };

    private const string ProviderSettingsPrefix = "providerSettings.";

    private readonly IConnectionRepository _connections = connections;
    private readonly IPendingAuthorizationRepository _pendingAuthorizations = pendingAuthorizations;
    private readonly IConnectionUsage _usage = usage;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AuthorizationProfiles _profiles = profiles;
    private readonly ICredentialProtector _protector = protector;
    private readonly IOptions<CretFlowOptions> _options = options;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<StartAuthorization> _logger = logger;

    public async Task<StartAuthorizationOutcome> ExecuteAsync(Guid connectionId, StartAuthorizationRequest request, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(connectionId, cancellationToken);
        if (connection is null)
        {
            return new StartAuthorizationOutcome.NotFound();
        }

        var profile = _profiles.Find(connection.Provider);
        if (profile is null)
        {
            return new StartAuthorizationOutcome.Invalid(new() { ["provider"] = ["CretFlow cannot connect to this provider yet."] });
        }

        if (ShapeErrors(connection.Provider, request) is { } shapeErrors)
        {
            return new StartAuthorizationOutcome.Invalid(shapeErrors);
        }

        var details = AppDetails(connection, request);
        var validation = profile.ValidateSettings(new ProviderSettingsCandidate(details.Settings, details.HasSecret, details.SecretExpiresOn, _options.Value.PublicUri()));
        var errors = Errors(connection, validation, details);
        if (errors.Count > 0 || validation is not ProviderSettingsValidation.Valid valid)
        {
            return new StartAuthorizationOutcome.Invalid(errors.ByField());
        }

        var settings = valid.Settings;
        var authorizationEndpoint = profile.GetEndpoints(settings).AuthorizationEndpoint;
        if (!ProviderHttpClients.IsAuthorizationEndpoint(authorizationEndpoint))
        {
            // Fails closed before anything is stored or a cookie set: the browser would carry the state there.
            LogSignInPageRefused(_logger, connection.Id, authorizationEndpoint.IdnHost);
            return new StartAuthorizationOutcome.Invalid(new() { ["provider"] = ["CretFlow cannot connect to this provider: its sign-in page is not on one of CretFlow's provider hosts."] });
        }

        // The calendar detail asked for, or the one the connection's required scopes hold now. New required scopes, like
        // new app details, apply only when the sign-in succeeds: changed earlier, the next refresh would ask for a scope
        // that the grant does not hold.
        var calendarDetail = ConnectionApiValues.Parse<CalendarDetail>(request.CalendarDetail) ?? CurrentCalendarDetail(profile, connection);
        var newRequiredScopes = profile.GetRequiredScopes(settings, calendarDetail);

        // Narrowed to basic, a flow that reads the connection at "full" would lose the scope it needs (REQ-007): the
        // owner changes that flow first.
        if (calendarDetail is CalendarDetail.Basic
            && !newRequiredScopes.SetEquals(profile.GetRequiredScopes(settings, CalendarDetail.Full))
            && await _usage.ListFullDetailReadersAsync(connection.Id, cancellationToken) is [_, ..] readers)
        {
            return new StartAuthorizationOutcome.FullDetailInUse(readers);
        }

        var reconfiguration = IsReconfiguration(connection, request, settings) || !newRequiredScopes.SetEquals(connection.RequiredScopes)
            ? new ConnectionReconfiguration(settings, Secret(details), newRequiredScopes)
            : null;
        var requiredScopes = reconfiguration?.RequiredScopes ?? connection.RequiredScopes;
        var requestedScopes = profile.GetRequestedScopes(settings, requiredScopes);
        var redirect = profile.GetRedirect(settings, _options.Value.PublicUri());
        var state = OAuthValues.NewRandomValue();
        var verifier = OAuthValues.NewRandomValue();
        var browserBinding = OAuthValues.NewRandomValue();
        var pending = PendingAuthorization.Start(
            new PendingAuthorizationStart
            {
                Id = Guid.NewGuid(),
                ConnectionId = connection.Id,
                State = state,
                BrowserBinding = browserBinding,
                PkceVerifier = _protector.Protect(CredentialKind.PkceVerifier, verifier),
                RedirectUri = redirect.RequestUri,
                RequestedScopes = requestedScopes,
                Reconfiguration = reconfiguration,
            },
            _timeProvider.GetUtcNow().UtcDateTime);
        var authorizationUrl = AuthorizationUrl(profile, settings, connection, redirect.RequestUri, requestedScopes, state, verifier);
        _pendingAuthorizations.Add(pending);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogStarted(_logger, pending.Id, connection.Id);
        return new StartAuthorizationOutcome.Started(new StartedAuthorization
        {
            AuthorizationId = pending.Id,
            AuthorizationUrl = authorizationUrl,
            RedirectUri = redirect.RequestUri,
            Completion = redirect.Completion,
            ExpiresAt = pending.ExpiresAt,
            BrowserBinding = browserBinding,
        });
    }

    // The shape of new provider settings depends on the connection's provider, which only the use case knows.
    private static Dictionary<string, string[]>? ShapeErrors(string provider, StartAuthorizationRequest request)
    {
        if (request.ProviderSettings is not { } providerSettings)
        {
            return null;
        }

        var result = new ProviderSettingsRequestValidator(provider).Validate(providerSettings with { RedirectChoice = request.RedirectChoice });
        return result.IsValid
            ? null
            : result.Errors
                .GroupBy(failure => $"{ProviderSettingsPrefix}{System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(failure.PropertyName)}")
                .ToDictionary(group => group.Key, group => group.Select(failure => failure.ErrorMessage).ToArray());
    }

    // A new secret replaces the stored one; otherwise the stored secret stays, unless the registration has none. The
    // stored secret and its expiry date are read here only to check them: the completion keeps what is stored then.
    private static RequestedAppDetails AppDetails(Connection connection, StartAuthorizationRequest request)
    {
        var redirectChoice = ConnectionApiValues.Parse<RedirectChoice>(request.RedirectChoice)!.Value;
        var settings = request.ProviderSettings is { } providerSettings
            ? (providerSettings with { RedirectChoice = request.RedirectChoice }).ToSettings()
            : connection.Settings with { RedirectChoice = redirectChoice };
        if (request.Secret?.Trim() is { } newSecret)
        {
            return new RequestedAppDetails(settings, newSecret, StoredSecret: null, request.SecretExpiresOn);
        }

        var hasNoSecret = Connection.CheckSecret(connection.Provider, settings, hasSecret: true, hasExpiry: false) is SecretCheck.SecretForbidden;
        return hasNoSecret
            ? new RequestedAppDetails(settings, NewSecret: null, StoredSecret: null, SecretExpiresOn: null)
            : new RequestedAppDetails(settings, NewSecret: null, connection.ClientSecret, connection.SecretExpiresOn);
    }

    private List<ProviderSettingsError> Errors(Connection connection, ProviderSettingsValidation validation, RequestedAppDetails details)
    {
        var secretCheck = Connection.CheckSecret(connection.Provider, details.Settings, details.HasSecret, hasExpiry: details.SecretExpiresOn is not null);
        var errors = (validation is ProviderSettingsValidation.Invalid invalid ? invalid.Errors : []).WithSecretCheck(secretCheck);
        if (!StoredSecretDecrypts(details))
        {
            errors.Add(new ProviderSettingsError(ProviderSettingsFields.Secret, "CretFlow cannot read the stored client secret with its current keys. Enter the secret again."));
        }

        return errors;
    }

    // A stored secret that the key ring cannot read would fail at the token endpoint, after the owner signed in.
    private bool StoredSecretDecrypts(RequestedAppDetails details) =>
        details.StoredSecret is not { } stored || _protector.Unprotect(CredentialKind.ClientSecret, stored) is CredentialUnprotection.Unprotected;

    // Only a new secret travels with the pending authorization. Keeping the stored secret is an intention, so a secret
    // that the owner replaces while the sign-in is open is the one the completion sends and keeps (S-043).
    private ReconfiguredSecret Secret(RequestedAppDetails details) => details switch
    {
        { NewSecret: { } newSecret } => new ReconfiguredSecret.New(_protector.Protect(CredentialKind.ClientSecret, newSecret), details.SecretExpiresOn),
        { StoredSecret: not null } => new ReconfiguredSecret.Keep(),
        _ => new ReconfiguredSecret.None(),
    };

    // Full when the connection requires the scopes of the detail level "full" and they differ from the basic ones.
    private static CalendarDetail CurrentCalendarDetail(IAuthorizationProfile profile, Connection connection)
    {
        var full = profile.GetRequiredScopes(connection.Settings, CalendarDetail.Full);
        var basic = profile.GetRequiredScopes(connection.Settings, CalendarDetail.Basic);
        return !full.SetEquals(basic) && full.IsSubsetOf(connection.RequiredScopes) ? CalendarDetail.Full : CalendarDetail.Basic;
    }

    private static bool IsReconfiguration(Connection connection, StartAuthorizationRequest request, ProviderSettings settings) =>
        request.ProviderSettings is not null || request.Secret is not null || settings != connection.Settings;

    private static Uri AuthorizationUrl(
        IAuthorizationProfile profile,
        ProviderSettings settings,
        Connection connection,
        Uri redirectUri,
        IReadOnlyList<string> requestedScopes,
        string state,
        string verifier)
    {
        var parameters = new List<KeyValuePair<string, string?>>
        {
            new("response_type", "code"),
            new("client_id", settings.ClientId),
            new("redirect_uri", redirectUri.AbsoluteUri),
            new("scope", string.Join(' ', requestedScopes)),
            new("state", state),
        };
        if (profile.UsesPkce)
        {
            parameters.Add(new("code_challenge", OAuthValues.CodeChallenge(verifier)));
            parameters.Add(new("code_challenge_method", "S256"));
        }

        foreach (var (name, value) in profile.GetAuthorizationParameters(settings, new AuthorizationRequestContext(connection.AccountName)))
        {
            if (SharedParameters.Contains(name))
            {
                throw new InvalidOperationException($"The profile of {profile.ProviderKey} sets the shared authorization parameter {name}.");
            }

            parameters.Add(new(name, value));
        }

        return new Uri(QueryHelpers.AddQueryString(profile.GetEndpoints(settings).AuthorizationEndpoint.AbsoluteUri, parameters));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The authorization of connection {ConnectionId} was not started: the profile's sign-in page on {Host} is not HTTPS on an authorization host")]
    private static partial void LogSignInPageRefused(ILogger logger, Guid connectionId, string host);

    [LoggerMessage(Level = LogLevel.Information, Message = "Authorization {AuthorizationId} of connection {ConnectionId} started")]
    private static partial void LogStarted(ILogger logger, Guid authorizationId, Guid connectionId);

    // NewSecret is plain text from the request, StoredSecret the connection's protected one; at most one is set.
    private sealed record RequestedAppDetails(ProviderSettings Settings, string? NewSecret, ProtectedCredential? StoredSecret, DateOnly? SecretExpiresOn)
    {
        public bool HasSecret => NewSecret is not null || StoredSecret is not null;

        public override string ToString() => nameof(RequestedAppDetails);
    }
}

internal sealed record StartAuthorizationRequest(
    string? RedirectChoice,
    ProviderSettingsRequest? ProviderSettings,
    string? Secret,
    DateOnly? SecretExpiresOn,
    string? CalendarDetail)
{
    // The secret never reaches a log, an exception or a debugger's view.
    public override string ToString() => nameof(StartAuthorizationRequest);
}

// The provider-specific shape of new provider settings is checked by the use case, which knows the provider.
internal sealed class StartAuthorizationRequestValidator : AbstractValidator<StartAuthorizationRequest>
{
    public StartAuthorizationRequestValidator()
    {
        RuleFor(request => request.RedirectChoice)
            .Must(ConnectionApiValues.IsValid<RedirectChoice>)
            .WithMessage(ConnectionValidationRules.ChooseOneOf<RedirectChoice>());
        RuleFor(request => request.ProviderSettings!.RedirectChoice)
            .Must((request, choice) => choice is null || choice == request.RedirectChoice)
            .WithMessage("The redirect choice is given once, beside the provider settings.")
            .When(request => request.ProviderSettings is not null);
        RuleFor(request => request.Secret).MustBeASecret().When(request => request.Secret is not null);
        RuleFor(request => request.SecretExpiresOn)
            .Null()
            .WithMessage("An expiry date is given with a new client secret.")
            .When(request => request.Secret is null);
        RuleFor(request => request.CalendarDetail)
            .Must(ConnectionApiValues.IsValid<CalendarDetail>)
            .WithMessage(ConnectionValidationRules.ChooseOneOf<CalendarDetail>())
            .When(request => request.CalendarDetail is not null);
    }
}

internal sealed class StartedAuthorization
{
    public required Guid AuthorizationId { get; init; }

    public required Uri AuthorizationUrl { get; init; }

    public required Uri RedirectUri { get; init; }

    public required RedirectCompletion Completion { get; init; }

    public required DateTime ExpiresAt { get; init; }

    // The plain value for the browser's cookie; only its hash is stored.
    public required string BrowserBinding { get; init; }
}

internal abstract record StartAuthorizationOutcome
{
    private StartAuthorizationOutcome()
    {
    }

    public sealed record Started(StartedAuthorization Authorization) : StartAuthorizationOutcome;

    public sealed record NotFound : StartAuthorizationOutcome;

    public sealed record Invalid(Dictionary<string, string[]> Errors) : StartAuthorizationOutcome;

    // A narrowing to the detail level "basic" while these flows read the connection at "full".
    public sealed record FullDetailInUse(IReadOnlyList<ConnectionUser> Flows) : StartAuthorizationOutcome;
}
