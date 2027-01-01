using Saucery.Core.Dojo;

namespace Saucery.Core.Tests.Fixtures;

public class PlatformConfiguratorAllFixture {
    public PlatformConfigurator PlatformConfigurator { get; }

    public PlatformConfiguratorAllFixture() => PlatformConfigurator = new PlatformConfigurator(PlatformFilter.All);
}
