namespace Sovrant.Server.Tests;

public sealed class SsrfGuardTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("[::ffff:127.0.0.1]")]
    [InlineData("::")]
    [InlineData("fd00::1")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.169.254")]
    public async Task ReservedAddresses_AreRefused(string host) =>
        Assert.True(await SsrfGuard.IsReservedAddressAsync(host));

    [Fact]
    public async Task PublicAddress_IsAllowed() =>
        Assert.False(await SsrfGuard.IsReservedAddressAsync("93.184.216.34"));
}
