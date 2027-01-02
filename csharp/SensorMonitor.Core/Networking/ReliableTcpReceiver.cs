using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace SensorMonitor.Core.Networking;

/// <summary>
/// Application-level reliable TCP receiver (Task N5).
/// Reads framed packets from a TCP byte stream, verifies CRC-32 checksums,
/// suppresses duplicate sequence numbers, and sends explicit ACK frames.
/// </summary>
public sealed class ReliableTcpReceiver : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly HashSet<uint> _seenSequences = new();
    private readonly object _seqLock = new();
    private readonly ConcurrentQueue<PacketFrame> _receivedFrames = new();
    private Task? _acceptLoopTask;

    private int _duplicateFramesSuppressed;
    private int _corruptedFramesRejected;

    public ReliableTcpReceiver(IPAddress? bindAddress = null, int port = 0)
    {
        _listener = new TcpListener(bindAddress ?? IPAddress.Loopback, port);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public IReadOnlyCollection<PacketFrame> ReceivedFrames => _receivedFrames.ToArray();

    public int DuplicateFramesSuppressed => Volatile.Read(ref _duplicateFramesSuppressed);

    public int CorruptedFramesRejected => Volatile.Read(ref _corruptedFramesRejected);

    /// <summary>
    /// Fault-injection hook: drops the next N outgoing ACKs to test sender timeout & retransmission.
    /// </summary>
    public int SimulatedAckDropsRemaining { get; set; }

    /// <summary>
    /// Fault-injection hook: delays outgoing ACKs to test slow-ACK handling.
    /// </summary>
    public TimeSpan SimulatedAckDelay { get; set; } = TimeSpan.Zero;

    public void Start()
    {
        _listener.Start();
        _acceptLoopTask = Task.Run(() => AcceptClientsAsync(_cts.Token));
    }

    private async Task AcceptClientsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (NetworkStream stream = client.GetStream())
        {
            byte[] readChunk = new byte[4096];
            byte[] streamBuffer = new byte[PacketFrame.MaxPayloadBytes + 1024];
            int bufferedCount = 0;

            while (!ct.IsCancellationRequested)
            {
                int bytesRead;
                try
                {
                    bytesRead = await stream.ReadAsync(readChunk.AsMemory(0, readChunk.Length), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }

                if (bytesRead == 0)
                {
                    break; // Remote peer closed TCP connection cleanly
                }

                if (bufferedCount + bytesRead > streamBuffer.Length)
                {
                    Interlocked.Increment(ref _corruptedFramesRejected);
                    break;
                }

                System.Buffer.BlockCopy(readChunk, 0, streamBuffer, bufferedCount, bytesRead);
                bufferedCount += bytesRead;

                try
                {
                    while (FrameCodec.TryDecode(
                        streamBuffer.AsSpan(0, bufferedCount),
                        out PacketFrame? frame,
                        out int bytesConsumed))
                    {
                        int remaining = bufferedCount - bytesConsumed;
                        if (remaining > 0)
                        {
                            System.Buffer.BlockCopy(streamBuffer, bytesConsumed, streamBuffer, 0, remaining);
                        }
                        bufferedCount = remaining;

                        if (frame is not null && frame.Type == PacketMessageType.Data)
                        {
                            await ProcessDataFrameAsync(frame, stream, ct);
                        }
                    }
                }
                catch (InvalidDataException)
                {
                    Interlocked.Increment(ref _corruptedFramesRejected);
                    byte[] nackBytes = FrameCodec.Encode(
                        new PacketFrame(PacketMessageType.Nack, 0, Array.Empty<byte>()));
                    try
                    {
                        await stream.WriteAsync(nackBytes, ct);
                        await stream.FlushAsync(ct);
                    }
                    catch
                    {
                        // Ignore write errors on broken socket
                    }
                    break;
                }
            }
        }
    }

    private async Task ProcessDataFrameAsync(PacketFrame frame, NetworkStream stream, CancellationToken ct)
    {
        bool isNew;
        lock (_seqLock)
        {
            isNew = _seenSequences.Add(frame.SequenceNumber);
        }

        if (isNew)
        {
            _receivedFrames.Enqueue(frame);
        }
        else
        {
            Interlocked.Increment(ref _duplicateFramesSuppressed);
        }

        if (SimulatedAckDropsRemaining > 0)
        {
            SimulatedAckDropsRemaining--;
            return; // Intentionally drop ACK to trigger sender retransmission
        }

        if (SimulatedAckDelay > TimeSpan.Zero)
        {
            await Task.Delay(SimulatedAckDelay, ct);
        }

        byte[] ackBytes = FrameCodec.Encode(
            new PacketFrame(PacketMessageType.Ack, frame.SequenceNumber, Array.Empty<byte>()));
        await stream.WriteAsync(ackBytes, ct);
        await stream.FlushAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask;
            }
            catch
            {
                // Expected on shutdown
            }
        }
        _cts.Dispose();
    }
}
