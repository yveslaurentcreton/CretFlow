using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// The profiles the connectors registered, by provider key. Two profiles for one provider stop the first use.
internal sealed class AuthorizationProfiles(IEnumerable<IAuthorizationProfile> profiles)
{
    private readonly FrozenDictionary<string, IAuthorizationProfile> _byProvider =
        profiles.ToFrozenDictionary(profile => profile.ProviderKey, StringComparer.Ordinal);

    public IAuthorizationProfile? Find(string provider) => _byProvider.GetValueOrDefault(provider);
}
