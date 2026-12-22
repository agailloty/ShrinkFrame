using ShrinkFrame.Application;

namespace ShrinkFrame.Infrastructure.Immich;

/// <summary>
/// Creates the appropriate Immich API adapter based on the detected server major version.
/// </summary>
public static class ImmichApiAdapterFactory
{
    public static IImmichApiAdapter Create(int majorVersion, Uri origin, bool allowInvalidCertificate, ImmichConnectionOptions options)
        => majorVersion switch
        {
            3 => new ImmichV3ApiAdapter(origin, allowInvalidCertificate, options),
            4 => new ImmichV4ApiAdapter(origin, allowInvalidCertificate, options),
            _ => throw new ImmichConnectionException("connection.version_unsupported",
                $"Immich major version {majorVersion} is not supported. Supported versions: 3, 4.")
        };
}
