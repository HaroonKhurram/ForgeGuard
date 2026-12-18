using System.Text;
using SensorMonitor.Core.Networking;

namespace SensorMonitor.Tests.Networking;

public class FrameCodecTests
{
    [Fact]
    public void EncodeAndTryDecode_RoundTrip_PreservesTypeSequenceAndPayload()
    {
        byte[] payload = Encoding.UTF8.GetBytes("""{"device_id":"pump1","vibration":0.54,"temp":62.1}""");
        var original = new PacketFrame(PacketMessageType.Data, 42, payload);

        byte[] wireBytes = FrameCodec.Encode(original);
        bool decoded = FrameCodec.TryDecode(wireBytes, out PacketFrame? result, out int consumed);

        Assert.True(decoded);
        Assert.Equal(wireBytes.Length, consumed);
        Assert.NotNull(result);
        Assert.Equal(PacketMessageType.Data, result!.Type);
        Assert.Equal(42u, result.SequenceNumber);
        Assert.Equal(payload, result.Payload);
    }

    [Fact]
    public void TryDecode_PartialTcpRead_ReturnsFalseUntilFullFrameArrives()
    {
        byte[] payload = Encoding.UTF8.GetBytes("pump2-reading");
        byte[] wireBytes = FrameCodec.Encode(new PacketFrame(PacketMessageType.Data, 7, payload));

        for (int len = 0; len < wireBytes.Length; len++)
        {
            bool decoded = FrameCodec.TryDecode(
                wireBytes.AsSpan(0, len),
                out PacketFrame? partialFrame,
                out int consumed);

            Assert.False(decoded);
            Assert.Null(partialFrame);
            Assert.Equal(0, consumed);
        }

        bool finalDecoded = FrameCodec.TryDecode(wireBytes, out PacketFrame? completeFrame, out int totalConsumed);
        Assert.True(finalDecoded);
        Assert.Equal(wireBytes.Length, totalConsumed);
        Assert.Equal(7u, completeFrame!.SequenceNumber);
    }

    [Fact]
    public void TryDecode_CoalescedFramesInSingleBuffer_DecodesSequentially()
    {
        byte[] frame1 = FrameCodec.Encode(new PacketFrame(PacketMessageType.Data, 1, "first"u8.ToArray()));
        byte[] frame2 = FrameCodec.Encode(new PacketFrame(PacketMessageType.Ack, 1, Array.Empty<byte>()));
        byte[] frame3 = FrameCodec.Encode(new PacketFrame(PacketMessageType.Data, 2, "second"u8.ToArray()));

        byte[] combined = new byte[frame1.Length + frame2.Length + frame3.Length];
        frame1.CopyTo(combined, 0);
        frame2.CopyTo(combined, frame1.Length);
        frame3.CopyTo(combined, frame1.Length + frame2.Length);

        ReadOnlySpan<byte> cursor = combined;

        Assert.True(FrameCodec.TryDecode(cursor, out var decoded1, out int c1));
        Assert.Equal(1u, decoded1!.SequenceNumber);
        cursor = cursor.Slice(c1);

        Assert.True(FrameCodec.TryDecode(cursor, out var decoded2, out int c2));
        Assert.Equal(PacketMessageType.Ack, decoded2!.Type);
        cursor = cursor.Slice(c2);

        Assert.True(FrameCodec.TryDecode(cursor, out var decoded3, out int c3));
        Assert.Equal("second", Encoding.UTF8.GetString(decoded3!.Payload));
        cursor = cursor.Slice(c3);

        Assert.Equal(0, cursor.Length);
    }

    [Fact]
    public void TryDecode_CorruptedPayloadByte_ThrowsInvalidDataException()
    {
        byte[] wireBytes = FrameCodec.Encode(new PacketFrame(PacketMessageType.Data, 9, "telemetry"u8.ToArray()));
        wireBytes[PacketFrame.HeaderSize + 1] ^= 0xFF;

        Assert.Throws<InvalidDataException>(() =>
            FrameCodec.TryDecode(wireBytes, out _, out _));
    }

    [Fact]
    public void TryDecode_InvalidMagicHeader_ThrowsInvalidDataException()
    {
        byte[] wireBytes = FrameCodec.Encode(new PacketFrame(PacketMessageType.Data, 1, "abc"u8.ToArray()));
        wireBytes[0] = 0x00;

        Assert.Throws<InvalidDataException>(() =>
            FrameCodec.TryDecode(wireBytes, out _, out _));
    }

    [Fact]
    public void Encode_OversizedPayload_ThrowsArgumentOutOfRangeException()
    {
        byte[] oversized = new byte[PacketFrame.MaxPayloadBytes + 1];
        var frame = new PacketFrame(PacketMessageType.Data, 1, oversized);

        Assert.Throws<ArgumentOutOfRangeException>(() => FrameCodec.Encode(frame));
    }
}