using System.Net.Sockets;
using System.Text;
using SensorMonitor.Core.Networking;

namespace SensorMonitor.Tests.Networking;

public class ReliableTcpProtocolTests
{
    [Fact]
    public async Task SendReliableAsync_ValidPayloads_ReceivesAcksAndDeliversOnce()
    {
        await using var receiver = new ReliableTcpReceiver();
        receiver.Start();

        await using var sender = new ReliableTcpSender("127.0.0.1", receiver.Port);
        await sender.ConnectAsync();

        var r1 = await sender.SendReliableAsync("pump1:0.51"u8.ToArray());
        var r2 = await sender.SendReliableAsync("pump2:0.48"u8.ToArray());
        var r3 = await sender.SendReliableAsync("pump3:0.62"u8.ToArray());

        Assert.True(r1.Acknowledged && r2.Acknowledged && r3.Acknowledged);
        Assert.Equal(1, r1.Attempts);
        Assert.Equal(1, r2.Attempts);
        Assert.Equal(1, r3.Attempts);
        Assert.Equal(3, receiver.ReceivedFrames.Count);
        Assert.Equal(0, receiver.DuplicateFramesSuppressed);
    }

    [Fact]
    public async Task SendReliableAsync_SimulatedAckLoss_RetransmitsAndSuppressesDuplicates()
    {
        await using var receiver = new ReliableTcpReceiver
        {
            SimulatedAckDropsRemaining = 2
        };
        receiver.Start();

        await using var sender = new ReliableTcpSender(
            "127.0.0.1",
            receiver.Port,
            ackTimeout: TimeSpan.FromMilliseconds(80),
            maxRetries: 4);
        await sender.ConnectAsync();

        ReliableSendResult result = await sender.SendReliableAsync("critical-alert-pump1"u8.ToArray());

        Assert.True(result.Acknowledged);
        Assert.Equal(3, result.Attempts);
        Assert.Equal(2, sender.Retransmissions);
        Assert.Single(receiver.ReceivedFrames);
        Assert.Equal(2, receiver.DuplicateFramesSuppressed);
    }

    [Fact]
    public async Task SendReliableAsync_DelayedAckWithinTimeout_SucceedsWithoutRetry()
    {
        await using var receiver = new ReliableTcpReceiver
        {
            SimulatedAckDelay = TimeSpan.FromMilliseconds(35)
        };
        receiver.Start();

        await using var sender = new ReliableTcpSender(
            "127.0.0.1",
            receiver.Port,
            ackTimeout: TimeSpan.FromMilliseconds(250),
            maxRetries: 2);
        await sender.ConnectAsync();

        ReliableSendResult result = await sender.SendReliableAsync("delayed-ack-test"u8.ToArray());

        Assert.True(result.Acknowledged);
        Assert.Equal(1, result.Attempts);
        Assert.Equal(0, sender.Retransmissions);
        Assert.Single(receiver.ReceivedFrames);
    }

    [Fact]
    public async Task SendReliableAsync_RetriesExhausted_ReturnsUnacknowledged()
    {
        await using var receiver = new ReliableTcpReceiver
        {
            SimulatedAckDropsRemaining = 10
        };
        receiver.Start();

        await using var sender = new ReliableTcpSender(
            "127.0.0.1",
            receiver.Port,
            ackTimeout: TimeSpan.FromMilliseconds(50),
            maxRetries: 2);
        await sender.ConnectAsync();

        ReliableSendResult result = await sender.SendReliableAsync("dropped-packet"u8.ToArray());

        Assert.False(result.Acknowledged);
        Assert.Equal(3, result.Attempts);
        Assert.Equal(2, sender.Retransmissions);
    }

    [Fact]
    public async Task RawTcpClient_CorruptedChecksum_ReceiverRepliesWithNack()
    {
        await using var receiver = new ReliableTcpReceiver();
        receiver.Start();

        using var rawClient = new TcpClient();
        await rawClient.ConnectAsync("127.0.0.1", receiver.Port);
        await using NetworkStream stream = rawClient.GetStream();

        byte[] corruptedFrame = FrameCodec.Encode(
            new PacketFrame(PacketMessageType.Data, 99, "bad-crc-payload"u8.ToArray()));
        corruptedFrame[PacketFrame.HeaderSize] ^= 0x55;

        await stream.WriteAsync(corruptedFrame);
        await stream.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        byte[] rxBuf = new byte[256];
        int totalRead = 0;
        PacketFrame? response = null;

        while (!cts.IsCancellationRequested)
        {
            int n = await stream.ReadAsync(rxBuf.AsMemory(totalRead, rxBuf.Length - totalRead), cts.Token);
            Assert.True(n > 0);
            totalRead += n;

            if (FrameCodec.TryDecode(rxBuf.AsSpan(0, totalRead), out response, out _))
            {
                break;
            }
        }

        Assert.NotNull(response);
        Assert.Equal(PacketMessageType.Nack, response!.Type);
        Assert.Equal(1, receiver.CorruptedFramesRejected);
        Assert.Empty(receiver.ReceivedFrames);
    }

    [Fact]
    public async Task SendReliableAsync_ReconnectAfterDisconnect_ResumesDelivery()
    {
        await using var receiver = new ReliableTcpReceiver();
        receiver.Start();

        await using var sender = new ReliableTcpSender("127.0.0.1", receiver.Port);
        await sender.ConnectAsync();

        var first = await sender.SendReliableAsync("before-disconnect"u8.ToArray());
        Assert.True(first.Acknowledged);

        await sender.DisconnectAsync();
        await sender.ConnectAsync();

        var second = await sender.SendReliableAsync("after-reconnect"u8.ToArray());
        Assert.True(second.Acknowledged);
        Assert.Equal(2, receiver.ReceivedFrames.Count);
    }
}