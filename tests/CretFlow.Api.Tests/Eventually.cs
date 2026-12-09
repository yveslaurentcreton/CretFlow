namespace CretFlow.Api.Tests;

// Waits for work the application finishes on its own threads, such as a timer tick or an export. A condition that
// does not hold in time, or does not answer in time, fails the test after ten seconds and names what it waited for.
internal static class Eventually
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    public static Task WaitUntilAsync(string expected, Func<bool> condition) =>
        WaitUntilAsync(expected, _ => Task.FromResult(condition()));

    public static async Task WaitUntilAsync(string expected, Func<CancellationToken, Task<bool>> condition)
    {
        var testCancellation = TestContext.Current.CancellationToken;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        timeout.CancelAfter(Timeout);
        try
        {
            while (!await condition(timeout.Token).WaitAsync(timeout.Token))
            {
                await Task.Delay(PollInterval, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!testCancellation.IsCancellationRequested)
        {
            Assert.Fail($"Waited {Timeout.TotalSeconds:0} seconds for {expected}, in vain.");
        }
    }
}
