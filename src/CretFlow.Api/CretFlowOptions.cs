using System.ComponentModel.DataAnnotations;
using System.Net;

namespace CretFlow.Api;

internal sealed class CretFlowOptions : IValidatableObject
{
    private const string DemoVariable = "CRETFLOW_DEMO";
    private const string PublicUrlExample = "https://cretflow.contoso.example";

    [ConfigurationKeyName("CRETFLOW_PUBLIC_URL")]
    public string? PublicUrl { get; set; }

    [ConfigurationKeyName("CRETFLOW_TRUSTED_PROXIES")]
    public string? TrustedProxies { get; set; }

    [ConfigurationKeyName(DemoVariable)]
    public string? DemoValue { get; set; }

    // Methods, not properties: options validation reads every property, also before the values are valid.
    public Uri PublicUri() => new(PublicUrl!.EndsWith('/') ? PublicUrl : PublicUrl + "/", UriKind.Absolute);

    public bool IsHttps() => PublicUri().Scheme == Uri.UriSchemeHttps;

    public bool Demo() => Switch.Read(DemoValue, unset: false);

    public Uri RedirectUri() => new(PublicUri(), "oauth/callback");

    public IReadOnlyList<string> TrustedProxyEntries() =>
        (TrustedProxies ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(PublicUrl))
        {
            yield return new ValidationResult(
                $"CRETFLOW_PUBLIC_URL is required: the absolute http or https URL at which the browser reaches CretFlow, for example {PublicUrlExample}.",
                [nameof(PublicUrl)]);
        }
        else if (!IsAbsoluteHttpUrl(PublicUrl))
        {
            yield return new ValidationResult(
                $"CRETFLOW_PUBLIC_URL must be an absolute http or https URL without query or fragment, for example {PublicUrlExample}; '{PublicUrl}' is not.",
                [nameof(PublicUrl)]);
        }

        foreach (var entry in TrustedProxyEntries().Where(entry => !IsAddressOrNetwork(entry)))
        {
            yield return new ValidationResult(
                $"CRETFLOW_TRUSTED_PROXIES must list IP addresses or networks separated by commas, for example 192.0.2.1, 127.0.0.0/8; '{entry}' is not.",
                [nameof(TrustedProxies)]);
        }

        if (!Switch.IsValid(DemoValue))
        {
            yield return Switch.Invalid(DemoVariable, DemoValue, nameof(DemoValue));
        }
    }

    private static bool IsAbsoluteHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0;

    private static bool IsAddressOrNetwork(string entry) =>
        IPAddress.TryParse(entry, out _) || IPNetwork.TryParse(entry, out _);
}
