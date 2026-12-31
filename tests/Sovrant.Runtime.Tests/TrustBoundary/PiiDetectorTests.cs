using Sovrant.Runtime.TrustBoundary;

namespace Sovrant.Runtime.Tests.TrustBoundary;

public sealed class PiiDetectorTests
{
    private readonly PiiDetector _detector = new();

    [Fact]
    public void DetectsEmailAddresses()
    {
        var detections = _detector.Detect("Contact john.doe@acme.com for details");
        Assert.Contains(detections, d => d.Category == "EMAIL" && d.OriginalValue == "john.doe@acme.com");
    }

    [Fact]
    public void DetectsMultipleEmails()
    {
        var detections = _detector.Detect("From alice@a.com to bob@b.com");
        Assert.Equal(2, detections.Count(d => d.Category == "EMAIL"));
    }

    [Fact]
    public void DetectsPhoneNumbers()
    {
        var detections = _detector.Detect("Call +1-555-123-4567 or (555) 987-6543");
        Assert.True(detections.Count(d => d.Category == "PHONE") >= 2);
    }

    [Fact]
    public void DetectsSsn()
    {
        var detections = _detector.Detect("SSN is 123-45-6789");
        Assert.Contains(detections, d => d.Category == "SSN" && d.OriginalValue == "123-45-6789");
    }

    [Fact]
    public void DetectsCreditCardNumbers()
    {
        var detections = _detector.Detect("Card: 4111-1111-1111-1111");
        Assert.Contains(detections, d => d.Category == "CARD");
    }

    [Fact]
    public void DetectsInternalIpAddresses()
    {
        var detections = _detector.Detect("Server at 10.0.1.50 and 192.168.1.1");
        Assert.Equal(2, detections.Count(d => d.Category == "IP"));
    }

    [Fact]
    public void DoesNotDetectPublicIps()
    {
        var detections = _detector.Detect("Server at 8.8.8.8");
        Assert.DoesNotContain(detections, d => d.Category == "IP");
    }

    [Fact]
    public void EmptyString_ReturnsEmpty()
    {
        Assert.Empty(_detector.Detect(""));
        Assert.Empty(_detector.Detect(null!));
    }

    [Fact]
    public void NoSensitiveData_ReturnsEmpty()
    {
        Assert.Empty(_detector.Detect("Fix the authentication bug in the login flow"));
    }

    [Theory]
    [InlineData("""{"team_id":"team-182f9947efa5551234567bcd0e1f2a3b"}""")]
    [InlineData("run 3f2a9c1d-4111-1111-1111-1111a0b1c2d3 finished")]
    [InlineData("run 0b1c2d3e-aaaa-bbbb-cccc-d5551234567a finished")]
    public void DigitsInsideAGeneratedId_AreLeftAlone(string text) => Assert.Empty(_detector.Detect(text));

    [Theory]
    [InlineData("ref:5551234567")]
    [InlineData("call 555-123-4567 about team-182f9947efa5551234567bcd0e1f2a3b")]
    public void ANumberBesideAnId_IsStillFound(string text) =>
        Assert.Single(_detector.Detect(text), d => d.Category == "PHONE");

    [Fact]
    public void DetectionsAreSortedByPosition()
    {
        var detections = _detector.Detect("Email: a@b.com, IP: 10.0.0.1, SSN: 123-45-6789");
        for (var i = 1; i < detections.Count; i++)
        {
            Assert.True(detections[i].Start >= detections[i - 1].Start);
        }
    }
}
