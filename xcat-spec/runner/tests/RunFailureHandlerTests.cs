using Styx.Application.HpcLite.Runner.Services;

namespace Styx.Application.HpcLite.Runner.Tests;

[TestFixture]
public sealed class RunFailureHandlerTests
{
    [Test]
    public async Task MarkRunFailed_calls_failDataJobs()
    {
        var called = false;

        await RunFailureHandler.MarkRunFailedAsync(
            () => { called = true; return Task.CompletedTask; },
            _ => { });

        Assert.That(called, Is.True);
    }

    [Test]
    public async Task MarkRunFailed_logs_and_does_not_throw_when_failDataJobs_fails()
    {
        Exception? logged = null;

        await RunFailureHandler.MarkRunFailedAsync(
            () => throw new InvalidOperationException("db"),
            ex => logged = ex);

        Assert.That(logged, Is.InstanceOf<InvalidOperationException>());
    }
}
