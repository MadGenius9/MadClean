using System.Text;

namespace MadClean.Windows;

internal static class DefenderRequestPipe
{
    // Read the borrowed pipe before text decoding can strip a BOM or hide diagnostic bytes.
    // Keep draining rejected output so a full pipe cannot prevent the child from exiting.
    internal static async Task<string?> DrainAsync(Stream stream, bool standardOutput)
    {
        byte[] buffer = new byte[4096];
        byte[] marker = new byte[64];
        int length = 0;
        bool rejected = false, diagnosticSeen = false;
        try
        {
            while (true)
            {
                int count = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
                if (count == 0) break;
                if (count < 0 || count > buffer.Length) return null;
                if (!standardOutput) { diagnosticSeen = true; continue; }
                if (rejected) continue;
                if (count > marker.Length - length || !Ascii.IsValid(buffer.AsSpan(0, count)))
                {
                    rejected = true;
                    continue;
                }
                buffer.AsSpan(0, count).CopyTo(marker.AsSpan(length));
                length += count;
            }
            if (!standardOutput) return diagnosticSeen ? "present" : string.Empty;
            return rejected ? null : Encoding.ASCII.GetString(marker, 0, length);
        }
        catch (Exception) { return null; }
        finally
        {
            Array.Clear(buffer);
            Array.Clear(marker);
        }
    }
}
