using System.Net.Sockets;

namespace SensorMonitor.Core.Networking;

public sealed record ReliableSendResult(
    bool Acknowledged,
    uint SequenceNumber,
    int Attempts);

/// <summary>
/// Application-level reliable TCP sender (Task N5).
/// Assigns monotonically increasing sequence numbers, sends framed payloads,
/// and retransmits on application-level ACK timeout.
/// </summary>
public sealed class ReliableTcpSender : IAsyncDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly TimeSpan _ackTimeout;
    private readonly int _maxRetries;

    private TcpClient? _client;
    private NetworkStream? _stream;
    private uint _nextSequenceNumber = 1;

    private readonly byte[] _rxBuffer = new byte[4096];
    private int _rxCount;

    private int _totalTransmissions;
    private int _retransmissions;

    public ReliableTcpSender(
        string host,
        int port,
        TimeSpan? ackTimeout = null,
        int maxRetries = 3)
    {
        if (maxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetries));
        }

        _host = host;
        _port = port;
        _ackTimeout = ackTimeout ?? TimeSpan.FromMilliseconds(200);
        _maxRetries = maxRetries;
    }

    public int TotalTransmissions => Volatile.Read(ref _totalTransmissions);

    public int Retransmissions => Volatile.Read(ref _retransmissions);

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await DisconnectAsync();
        _client = new TcpClient();
        await _client.ConnectAsync(_host, _port, ct);
        _stream = _client.GetStream();
        _rxCount = 0;
    }

    public async Task DisconnectAsync()
    {
        if (_stream is not null)
        {
            await _stream.DisposeAsync();
            _stream = null;
        }
        if (_client is not null)
        {
            _client.Dispose();
            _client = null;
        }
        _rxCount = 0;
    }

    /// <summary>
    /// Sends a payload and waits for an explicit application-layer ACK matching its sequence number.
    /// Retransmits up to MaxRetries times if the ACK times out.
    /// </summary>
    public async Task<ReliableSendResult> SendReliableAsync(
        byte[] payload,
        CancellationToken ct = default)
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("Sender is not connected. Call ConnectAsync first.");
        }

        uint sequenceNumber = _nextSequenceNumber++;
        byte[] frameBytes = FrameCodec.Encode(
            new PacketFrame(PacketMessageType.Data, sequenceNumber, payload));

        for (int attempt = 0; attempt <= _maxRetries; attempt++)
        {
            Interlocked.Increment(ref _totalTransmissions);
            if (attempt > 0)
            {
                Interlocked.Increment(ref _retransmissions);
            }

            await _stream.WriteAsync(frameBytes, ct);
            await _stream.FlushAsync(ct);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_ackTimeout);

            try
            {
                while (true)
                {
                    PacketFrame? response = await ReadNextFrameAsync(timeoutCts.Token);
                    if (response is null)
                    {
                        throw new IOException("Remote receiver closed the TCP connection.");
                    }

                    if (response.Type == PacketMessageType.Nack)
                    {
                        throw new InvalidDataException("Receiver rejected frame with NACK.");
                    }

                    if (response.Type == PacketMessageType.Ack &&
                        response.SequenceNumber == sequenceNumber)
                    {
                        return new ReliableSendResult(true, sequenceNumber, attempt + 1);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Application-level ACK timed out -> retry loop will retransmit same sequence number
            }
        }

        return new ReliableSendResult(false, sequenceNumber, _maxRetries + 1);
    }

    private async Task<PacketFrame?> ReadNextFrameAsync(CancellationToken ct)
    {
        while (true)
        {
            if (FrameCodec.TryDecode(
                _rxBuffer.AsSpan(0, _rxCount),
                out PacketFrame? frame,
                out int consumed))
            {
                int remaining = _rxCount - consumed;
                if (remaining > 0)
                {
                    System.Buffer.BlockCopy(_rxBuffer, consumed, _rxBuffer, 0, remaining);
                }
                _rxCount = remaining;
                return frame;
            }

            int bytesRead = await _stream!.ReadAsync(
                _rxBuffer.AsMemory(_rxCount, _rxBuffer.Length - _rxCount),
                ct);

            if (bytesRead == 0)
            {
                return null;
            }

            _rxCount += bytesRead;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
    }
}
