namespace CretFlow.Connectors.Microsoft365;

// The sections of the Microsoft 365 setup guide that the error catalogue points to, by their anchor. The guide
// (S-017) must provide each of them.
public static class Microsoft365GuideSections
{
    public const string Registration = "registration";
    public const string RedirectUri = "redirect-uri";
    public const string Shapes = "shapes";
    public const string Secret = "secret";
    public const string Permissions = "permissions";
    public const string WhatToAskTheTenantsAdministrator = "what-to-ask-the-tenants-administrator";
    public const string Reauthorization = "re-authorization";
    public const string Troubleshooting = "troubleshooting";

    public static IReadOnlyList<string> All { get; } =
        [Registration, RedirectUri, Shapes, Secret, Permissions, WhatToAskTheTenantsAdministrator, Reauthorization, Troubleshooting];
}
