using Saucery.Core.Dojo;

namespace Saucery.Core.Tests.XUnitv3.Fixtures;

public class PlatformConfiguratorEmulatedFixture {
    public PlatformConfigurator PlatformConfigurator { get; }

    public PlatformConfiguratorEmulatedFixture() => PlatformConfigurator = new PlatformConfigurator(PlatformFilter.Emulated);
}
