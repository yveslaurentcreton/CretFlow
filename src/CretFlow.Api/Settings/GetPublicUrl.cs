using Microsoft.Extensions.Options;

namespace CretFlow.Api.Settings;

internal sealed class GetPublicUrl(IOptions<CretFlowOptions> options)
{
    private readonly CretFlowOptions _options = options.Value;

    public PublicUrl Execute() => new(_options.PublicUri(), _options.RedirectUri());
}
