using PanelForge;

internal sealed class SharedBus : ITransport
{
    public int Opens;
    public int Healthy;
    public int Timeouts;
    public volatile bool Recovered;
    readonly Queue<byte> reply = new();
    public Task Connect(Device device, CancellationToken token)
    {
        Interlocked.Increment(ref Opens);
        return Task.CompletedTask;
    }
    public ValueTask Send(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (reply.Count != 0 || bytes.Length != 8 || Wire.Crc(bytes.Span) != 0) throw new InvalidDataException("invalid RTU request");
        byte station = bytes.Span[0];
        if (station == 1 && !Recovered) { Interlocked.Increment(ref Timeouts); return ValueTask.CompletedTask; }
        if (station == 2) Interlocked.Increment(ref Healthy);
        byte[] data = [station, bytes.Span[1], 2, 0, (byte)(station * 10)];
        ushort crc = Wire.Crc(data);
        foreach (var b in data) reply.Enqueue(b);
        reply.Enqueue((byte)crc); reply.Enqueue((byte)(crc >> 8));
        return ValueTask.CompletedTask;
    }
    public async ValueTask<int> Receive(Memory<byte> destination, CancellationToken token)
    {
        if (reply.Count == 0) await Task.Delay(Timeout.Infinite, token);
        // Deliberately return one byte per read, splitting header and payload.
        destination.Span[0] = reply.Dequeue();
        return 1;
    }
    public void Dispose() { }
}
