using System.Diagnostics;
using System.Text;
using MadClean.Core;

namespace MadClean.Windows;

// Used only with fixed application or fixture source. The caller holds its leases until return.
internal static class DefenderRequestTransport
{
    internal static async Task<ProcessResult?> SubmitAsync(SystemToolTrustedLease host, DefenderCustomScanDraft draft) =>
        (await RunAsync(host, DefenderScanRequestHost.EncodedSource, DefenderScanHostProtocol.EncodeFolderInput(draft))
            .ConfigureAwait(false))?.AcceptedResult;

    internal static async Task<ProcessResult?> ObserveInertFixtureAsync(SystemToolTrustedLease host)
    {
        const string script = """
            $value = [Console]::In.ReadToEnd()
            if ($value -cne 'MadCleanInertFixture') { exit 1 }
            [Console]::WriteLine('MadClean.DefenderRequest/1:returned')
            """;
        return (await RunAsync(host, Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), "MadCleanInertFixture")
            .ConfigureAwait(false))?.AcceptedResult;
    }

    internal static async Task<ProcessResult?> ObserveRequestSyntaxFixtureAsync(SystemToolTrustedLease host)
    {
        const string script = """
            try {
              $encoded = [Console]::In.ReadToEnd()
              $source = [Text.UnicodeEncoding]::new($false, $false, $true).GetString([Convert]::FromBase64String($encoded))
              $tokens = $null
              $errors = $null
              [void][Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
              if ($errors.Count -ne 0) { exit 1 }
              [Console]::WriteLine('MadClean.DefenderSyntax/1:parsed')
            } catch { exit 1 }
            """;
        // The child treats candidate source as parser input, never as an executable script block.
        return (await RunAsync(host, Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), DefenderScanRequestHost.EncodedSource)
            .ConfigureAwait(false))?.AcceptedResult;
    }

    internal static async Task<bool> ObserveDiagnosticFixtureAsync(SystemToolTrustedLease host)
    {
        const string script = """
            $value = [Console]::In.ReadToEnd()
            if ($value -cne 'MadCleanInertFixture') { exit 1 }
            [Console]::Error.WriteLine('Inert diagnostic')
            [Console]::WriteLine('MadClean.DefenderRequest/1:returned')
            """;
        var observation = await RunAsync(host, Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), "MadCleanInertFixture")
            .ConfigureAwait(false);
        return observation is { HasStandardError: true, AcceptedResult: null } &&
            DefenderScanHostProtocol.Interpret(observation.Result) ==
            DefenderScanSubmission.RequestReturnedWithoutCommandError;
    }

    internal static async Task<bool> ObserveFailedExitFixtureAsync(SystemToolTrustedLease host)
    {
        const string script = """
            $value = [Console]::In.ReadToEnd()
            if ($value -cne 'MadCleanInertFixture') { exit 1 }
            [Console]::WriteLine('MadClean.DefenderRequest/1:returned')
            exit 23
            """;
        var observation = await RunAsync(host, Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), "MadCleanInertFixture")
            .ConfigureAwait(false);
        // Require the exact positive marker and clean pipes, so only the exit code disqualifies it.
        return observation?.AcceptedResult is { ExitCode: 23 } result &&
            result.Output == "MadClean.DefenderRequest/1:returned\r\n" &&
            DefenderScanHostProtocol.Interpret(result) == DefenderScanSubmission.Unknown;
    }

    internal static async Task<bool> ObserveLargeDiagnosticFixtureAsync(SystemToolTrustedLease host)
    {
        const string script = """
            $value = [Console]::In.ReadToEnd()
            if ($value -cne 'MadCleanInertFixture') { exit 1 }
            [Console]::Error.Write(('x' * 131072))
            [Console]::Error.Flush()
            [Console]::WriteLine('MadClean.DefenderRequest/1:returned')
            """;
        var observation = await RunAsync(host, Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), "MadCleanInertFixture")
            .ConfigureAwait(false);
        return observation is { HasStandardError: true, AcceptedResult: null } &&
            DefenderScanHostProtocol.Interpret(observation.Result) ==
            DefenderScanSubmission.RequestReturnedWithoutCommandError;
    }

    private static Task<DefenderRequestLifetime.SettledClient?> RunAsync(
        SystemToolTrustedLease host, string encodedSource, string input) =>
        DefenderRequestLifetime.RunAsync(new Client(CreateStartInfo(host, encodedSource), input));

    private sealed class Client(ProcessStartInfo info, string input) : DefenderRequestLifetime.IClient
    {
        private readonly Process process = new() { StartInfo = info };
        public bool Start() => process.Start();
        public Task<string?> DrainAsync(bool standardOutput) => DefenderRequestTransport.DrainAsync(process, standardOutput);
        public Task<bool> SendAsync() => DefenderRequestTransport.SendAsync(process, input);
        public Task WaitForExitAsync() => process.WaitForExitAsync(CancellationToken.None);
        public int ExitCode => process.ExitCode;
        public void Dispose() => process.Dispose();
    }

    private static ProcessStartInfo CreateStartInfo(SystemToolTrustedLease lease, string encodedSource)
    {
        var info = new ProcessStartInfo(lease.ToolPath)
        {
            WorkingDirectory = lease.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false, true)
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encodedSource })
            info.ArgumentList.Add(argument);
        info.Environment.Clear();
        string windows = Path.GetDirectoryName(lease.SystemDirectory)!;
        info.Environment["SystemRoot"] = windows;
        info.Environment["windir"] = windows;
        info.Environment["PATH"] = lease.SystemDirectory;
        return info;
    }

    private static async Task<bool> SendAsync(Process child, string input)
    {
        try
        {
            using var stream = child.StandardInput;
            await stream.WriteAsync(input).ConfigureAwait(false);
            return true;
        }
        catch (Exception) { return false; }
    }

    private static Task<string?> DrainAsync(Process child, bool standardOutput)
    {
        try
        {
            var reader = standardOutput ? child.StandardOutput : child.StandardError;
            return DefenderRequestPipe.DrainAsync(reader.BaseStream, standardOutput);
        }
        catch (Exception) { return Task.FromResult<string?>(null); }
    }
}
