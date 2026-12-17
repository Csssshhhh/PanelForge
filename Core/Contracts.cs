namespace PanelForge;

/// <summary>One open physical channel. The scheduler serializes exchanges.</summary>
public interface ITransport : IDisposable
{
    Task Connect(Device device, CancellationToken token);
    ValueTask Send(ReadOnlyMemory<byte> bytes, CancellationToken token);
    ValueTask<int> Receive(Memory<byte> destination, CancellationToken token);
}

public interface IProtocolDriver
{
    DriverInfo Info { get; }
    decimal Decode(Tag tag, ReadOnlySpan<byte> payload, int origin = 0);
}
public interface IPollDriver : IProtocolDriver
{
    byte[] Request(ushort transaction, int function, int address, ushort value);
    int HeaderSize { get; }
    int PayloadSize(ReadOnlySpan<byte> header);
    byte[] Response(byte[] request, byte[] reply);
}
public interface IStreamDriver : IProtocolDriver
{
    int Lost { get; }
    int Remaining { get; }
    List<byte[]> Push(ReadOnlySpan<byte> bytes, long now);
    void Verify(ReadOnlySpan<byte> frame);
}

public interface IPointStore
{
    decimal? Get(string id);
    IReadOnlyDictionary<string, Sample> Values { get; }
    DateTimeOffset At { get; }
}

public interface ICommandService
{
    bool Maintainer { get; }
    bool Pending(Tag tag);
    void Resolve(Tag tag);
    Guid? Connection(Tag tag);
    Task<string> Write(string id, decimal value, decimal expected, string condition = "", Guid? confirmedConnection = null);
}

public sealed record Alert(string Key, string Point, string Text, DateTimeOffset Start, DateTimeOffset? End = null, string Ack = "", DateTimeOffset? Confirmed = null);

public interface IPanelSession : IPointStore, ICommandService
{
    Alert[] Alerts { get; }
    IReadOnlyDictionary<string, string> Status { get; }
}
