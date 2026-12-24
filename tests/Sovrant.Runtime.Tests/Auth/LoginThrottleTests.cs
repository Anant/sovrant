using Sovrant.Runtime.Auth;

namespace Sovrant.Runtime.Tests.Auth;

public sealed class LoginThrottleTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Locks_AfterTooManyFailures_AndReopensAfterWindow()
    {
        var clock = new Clock();
        var throttle = new LoginThrottle(clock);

        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++) throttle.RecordFailure("a");
        Assert.False(throttle.IsLocked("a"));

        throttle.RecordFailure("a");
        Assert.True(throttle.IsLocked("a"));
        Assert.False(throttle.IsLocked("b"));

        clock.Now += LoginThrottle.Window;
        Assert.False(throttle.IsLocked("a"));
    }

    [Fact]
    public void Clear_ResetsTheCount()
    {
        var throttle = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxFailures; i++) throttle.RecordFailure("a");

        throttle.Clear("a");

        Assert.False(throttle.IsLocked("a"));
    }
}
