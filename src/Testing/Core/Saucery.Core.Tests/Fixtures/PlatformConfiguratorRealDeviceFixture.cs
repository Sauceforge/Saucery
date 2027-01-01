using Saucery.Core.Dojo;

namespace Saucery.Core.Tests.Fixtures;

public class PlatformConfiguratorRealDeviceFixture {
    public PlatformConfigurator PlatformConfigurator { get; }

    public PlatformConfiguratorRealDeviceFixture() => PlatformConfigurator = new PlatformConfigurator(PlatformFilter.RealDevice);
}
