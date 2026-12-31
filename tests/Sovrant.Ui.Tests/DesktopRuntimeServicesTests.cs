using Microsoft.Extensions.DependencyInjection;
using Sovrant.Desktop;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Permissions;
using Sovrant.Tools.Extended;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Desktop must ask the person. The runtime's defaults, which refuse everything, used to win.</summary>
public sealed class DesktopRuntimeServicesTests
{
    [Fact]
    public void DesktopPrompts_WinOverTheRuntimeDefaults()
    {
        var handler = new DesktopConfirmationHandler();
        var services = new ServiceCollection();

        services.AddEmbeddedRuntime(new SovrantConfig(), new BootstrapConfig(), handler);

        Assert.Same(handler, services.Last(d => d.ServiceType == typeof(IToolConfirmationHandler)).ImplementationInstance);
        Assert.Equal(typeof(DesktopUserInputProvider), services.Last(d => d.ServiceType == typeof(IUserInputProvider)).ImplementationType);
    }
}
