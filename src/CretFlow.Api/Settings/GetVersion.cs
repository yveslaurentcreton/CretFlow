using System.Reflection;

namespace CretFlow.Api.Settings;

// The version the build was given; the image build passes its release version, so this matches the image label.
internal sealed class GetVersion
{
    private readonly string _version =
        typeof(GetVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    public string Execute() => _version;
}
