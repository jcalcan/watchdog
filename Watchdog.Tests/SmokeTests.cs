namespace Watchdog.Tests;

/// <summary>
/// Baseline smoke test proving the xUnit harness runs. Real Week 1 exit tests
/// (OAuth discovery idempotency, webhook dedupe, bad-signature rejection,
/// health-sample charting) arrive in later features.
/// </summary>
public class SmokeTests
{
    [Fact]
    public void TestHarness_Runs()
    {
        Assert.True(true);
    }
}
