using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Tests;

public class SetupSmokeTests
{
    [Fact]
    public void SolutionSetup_TransportFactoryContract_IsAvailable()
    {
        var type = typeof(ITransportFactory);

        Assert.True(type.IsInterface);
        Assert.NotNull(type.GetMethod(nameof(ITransportFactory.ConnectAsync)));
        Assert.NotNull(type.GetMethod(nameof(ITransportFactory.CreateClientStreamAsync)));
        Assert.NotNull(type.GetMethod(nameof(ITransportFactory.CreateServerStreamAsync)));
    }
}
