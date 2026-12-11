using Styx.Application.HpcLite.Runner.Services;

namespace Styx.Application.HpcLite.Runner.Tests;

[TestFixture]
public sealed class RunStateHandlerTests
{
    [Test]
    public async Task TryUpdate_calls_updateState()
    {
        var called = false;

        await RunStateHandler.TryUpdateAsync(
            () => { called = true; return Task.CompletedTask; },
            _ => { });

        Assert.That(called, Is.True);
    }

    [Test]
    public async Task TryUpdate_logs_and_does_not_throw_when_updateState_fails()
    {
        Exception? logged = null;

        await RunStateHandler.TryUpdateAsync(
            () => throw new InvalidOperationException("db"),
            ex => logged = ex);

        Assert.That(logged, Is.InstanceOf<InvalidOperationException>());
    }
}
