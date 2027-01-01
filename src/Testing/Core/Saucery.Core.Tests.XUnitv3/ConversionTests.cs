using Saucery.Core.Util;
using Shouldly;
using Xunit;

namespace Saucery.Core.Tests.XUnitv3;

public class ConversionTests
{
    [Fact]
    public void SanitisedLongVersionTest()
    {
        const string longVersion = "10.0.";
        var result = longVersion.EndsWith(SauceryConstants.DOT)
                        ? longVersion.Trim()[..(longVersion.Length - 1)]
                        : longVersion.Trim();
        result.ShouldBe("10.0");
    }
}
