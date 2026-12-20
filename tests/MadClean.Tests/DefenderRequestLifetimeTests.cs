using MadClean.Windows;
using Xunit;

namespace MadClean.Tests;

public sealed class DefenderRequestLifetimeTests
{
    [Theory]
    [InlineData("start")]
    [InlineData("wait")]
    [InlineData("dispose")]
    public void UncertainOwnershipKeepsTheCallerPending(string fault)
    {
        var client = new Client(fault);
        var pending = DefenderRequestLifetime.RunAsync(client);
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, client.Starts);
        Assert.Equal(fault == "dispose" ? 1 : 0, client.Disposals);
        Assert.Equal(fault == "start" ? 0 : 2, client.Drains);
    }

    [Theory]
    [InlineData("no-child")]
    [InlineData("input")]
    [InlineData("output")]
    [InlineData("error")]
    [InlineData("exit-code")]
    public async Task KnownSettlementAllowsReleaseButNoResult(string fault)
    {
        var client = new Client(fault);
        Assert.Null(await DefenderRequestLifetime.RunAsync(client).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, client.Disposals);
        Assert.Equal(fault == "no-child" ? 0 : 2, client.Drains);
    }

    [Theory]
    [InlineData("stdout")]
    [InlineData("stderr")]
    [InlineData("stdin")]
    [InlineData("exit")]
    public async Task EveryWorkerMustSettleBeforeRelease(string delayed)
    {
        var client = new Client(delayed);
        var pending = DefenderRequestLifetime.RunAsync(client);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, client.Disposals);
        client.Resume.SetResult();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("marker", result?.AcceptedResult?.Output);
        Assert.Equal(1, client.Disposals);
    }

    private sealed class Client(string fault) : DefenderRequestLifetime.IClient
    {
        internal int Starts, Disposals, Drains;
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Start()
        {
            Starts++;
            if (fault == "start") throw new InvalidOperationException();
            return fault != "no-child";
        }

        public async Task<string?> DrainAsync(bool standardOutput)
        {
            Drains++;
            if (fault == (standardOutput ? "stdout" : "stderr")) await Resume.Task;
            if (fault == (standardOutput ? "output" : "error")) return null;
            return standardOutput ? "marker" : "";
        }

        public async Task<bool> SendAsync()
        {
            if (fault == "stdin") await Resume.Task;
            return fault != "input";
        }

        public Task WaitForExitAsync() => fault switch
        {
            "wait" => Task.FromException(new InvalidOperationException()),
            "exit" => Resume.Task,
            _ => Task.CompletedTask
        };

        public int ExitCode => fault == "exit-code" ? throw new InvalidOperationException() : 0;

        public void Dispose()
        {
            Disposals++;
            if (fault == "dispose") throw new IOException();
        }
    }
}
