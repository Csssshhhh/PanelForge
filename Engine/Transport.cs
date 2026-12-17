using System.IO.Ports;
using System.Net.Sockets;

namespace PanelForge;

sealed class TcpTransport : ITransport
{
    readonly TcpClient socket = new() { NoDelay = true };
    NetworkStream Stream => socket.GetStream();
    public async Task Connect(Device d, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(3000);
        await socket.ConnectAsync(d.Endpoint, d.Port, timeout.Token).ConfigureAwait(false);
    }
    public ValueTask Send(ReadOnlyMemory<byte> bytes, CancellationToken token) => Stream.WriteAsync(bytes, token);
    public ValueTask<int> Receive(Memory<byte> destination, CancellationToken token) => Stream.ReadAsync(destination, token);
    public void Dispose() => socket.Dispose();
}

sealed class PortTransport : ITransport
{
    SerialPort? serial;
    SerialPort Port => serial ?? throw new ObjectDisposedException(nameof(PortTransport));
    public Task Connect(Device d, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        serial = new SerialPort(d.Endpoint, d.Baud, d.Serial[1] switch { 'O' => Parity.Odd, 'E' => Parity.Even, _ => Parity.None },
            d.Serial[0] - '0', d.Serial[2] == '2' ? StopBits.Two : StopBits.One)
        { ReadTimeout = 100, WriteTimeout = d.TimeoutMs };
        serial.Open();
        return Task.CompletedTask;
    }
    public async ValueTask Send(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        var port = Port;
        await Task.Delay(Math.Max(2, (int)Math.Ceiling(39000d / port.BaudRate)), token).ConfigureAwait(false);
        port.DiscardInBuffer();
        var buffer = bytes.ToArray();
        await Task.Run(() => port.Write(buffer, 0, buffer.Length), token).ConfigureAwait(false);
    }
    public ValueTask<int> Receive(Memory<byte> destination, CancellationToken token)
    {
        var port = Port;
        // SerialPort.BaseStream does not reliably cancel an outstanding read on all adapters.
        // Bound each read so a station timeout doesn't close the shared port.
        return new(Task.Run(() =>
        {
            var buffer = new byte[Math.Min(8192, destination.Length)];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    int count = port.Read(buffer, 0, buffer.Length);
                    token.ThrowIfCancellationRequested();
                    buffer.AsSpan(0, count).CopyTo(destination.Span);
                    return count;
                }
                catch (TimeoutException) { }
            }
        }, token));
    }
    public void Dispose() => Interlocked.Exchange(ref serial, null)?.Dispose();
}
