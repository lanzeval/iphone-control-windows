using System.Reflection;

namespace IPhoneControl.AgentProtocol;

/// <summary>One product version, supplied by the shared build properties.</summary>
public static class ProductInfo
{
    public static string Version { get; } = typeof(ProductInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "development";
}
