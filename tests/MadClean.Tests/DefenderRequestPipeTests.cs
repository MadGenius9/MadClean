using System.Text;
using MadClean.Windows;
using Xunit;

namespace MadClean.Tests;

public sealed class DefenderRequestPipeTests
{
    private const string Marker = "MadClean.DefenderRequest/1:returned\r\n";

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    public async Task FragmentedAsciiIsPreservedThroughTheLimit(int chunk)
    {
        foreach (var value in new[] { "", Marker, new string('a', 64) })
        {
            using var pipe = new FragmentedPipe(Encoding.ASCII.GetBytes(value), chunk);
            Assert.Equal(value, await DefenderRequestPipe.DrainAsync(pipe, true));
            Assert.True(pipe.EofObserved);
            Assert.True(pipe.CanRead);
        }
    }

    [Theory]
    [InlineData(65)]
    [InlineData(131072)]
    public async Task OversizeOutputIsDiscardedThroughEof(int size)
    {
        using var pipe = new FragmentedPipe(new byte[size], 32);
        Assert.Null(await DefenderRequestPipe.DrainAsync(pipe, true));
        Assert.True(pipe.EofObserved);
    }

    [Fact]
    public async Task ByteOrderMarkCannotDisappearFromEitherPipe()
    {
        byte[] bom = [0xef, 0xbb, 0xbf];
        using var output = new FragmentedPipe([.. bom, .. Encoding.ASCII.GetBytes(Marker)], 1);
        using var error = new FragmentedPipe(bom, 1);
        Assert.Null(await DefenderRequestPipe.DrainAsync(output, true));
        Assert.Equal("present", await DefenderRequestPipe.DrainAsync(error, false));
        Assert.True(output.EofObserved && error.EofObserved);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(131072)]
    public async Task DiagnosticPipeRetainsOnlyPresence(int size)
    {
        using var pipe = new FragmentedPipe(new byte[size], 128);
        Assert.Equal(size == 0 ? "" : "present", await DefenderRequestPipe.DrainAsync(pipe, false));
        Assert.True(pipe.EofObserved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadFaultAfterValidBytesInvalidatesObservation(bool stdout)
    {
        using var pipe = new FragmentedPipe(Encoding.ASCII.GetBytes(Marker), 8, failAtEnd: true);
        Assert.Null(await DefenderRequestPipe.DrainAsync(pipe, stdout));
        Assert.Equal(pipe.Length, pipe.Position);
    }

    private sealed class FragmentedPipe(byte[] bytes, int chunk, bool failAtEnd = false) : MemoryStream(bytes)
    {
        internal bool EofObserved { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == Length)
            {
                if (failAtEnd) return ValueTask.FromException<int>(new IOException());
                EofObserved = true;
            }
            return base.ReadAsync(buffer[..Math.Min(chunk, buffer.Length)], token);
        }
    }
}
