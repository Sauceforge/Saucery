using Saucery.Core.Dojo;

namespace Saucery.Core.Tests.XUnitv3.Fixtures;

public class PlatformConfiguratorAllFixture {
    public PlatformConfigurator PlatformConfigurator { get; }

    public PlatformConfiguratorAllFixture() => PlatformConfigurator = new PlatformConfigurator(PlatformFilter.All);
}
