using MadClean.Core;

namespace MadClean.Windows;

internal static class DefenderRequestLifetime
{
    // A per-call infinite delay can itself become unreachable. Root pending continuations
    // for the process lifetime even if an observer drops its reference to the request.
    internal static readonly Task RetainUntilShutdown = Task.Delay(Timeout.InfiniteTimeSpan);

    internal interface IClient : IDisposable
    {
        bool Start();
        Task<string?> DrainAsync(bool standardOutput);
        Task<bool> SendAsync();
        Task WaitForExitAsync();
        int ExitCode { get; }
    }

    internal sealed record SettledClient(ProcessResult Result, bool HasStandardError)
    {
        internal ProcessResult? AcceptedResult => HasStandardError ? null : Result;
    }

    internal static async Task<SettledClient?> RunAsync(IClient process)
    {
        bool settled = false;
        Task<string?>? stdout = null, stderr = null;
        Task<bool>? sent = null;
        try
        {
            if (!process.Start())
            {
                settled = true;
                return null;
            }

            stdout = process.DrainAsync(standardOutput: true);
            stderr = process.DrainAsync(standardOutput: false);
            sent = process.SendAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr, sent).ConfigureAwait(false);
            settled = true;
            if (!sent.Result || stdout.Result is not { } marker || stderr.Result == null)
                return null;
            return new(new(process.ExitCode, marker), stderr.Result.Length != 0);
        }
        catch (Exception) { return null; }
        finally
        {
            if (settled)
            {
                try { process.Dispose(); }
                catch (Exception) { settled = false; }
            }
            if (!settled)
            {
                // Keep managed owners reachable across the pending await. No kill or caller
                // cancellation can substitute for knowing the redirected client has settled.
                await RetainUntilShutdown.ConfigureAwait(false);
                GC.KeepAlive(process);
                GC.KeepAlive(stdout);
                GC.KeepAlive(stderr);
                GC.KeepAlive(sent);
            }
        }
    }
}
