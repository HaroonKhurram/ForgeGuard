using System.Buffers.Binary;

namespace SensorMonitor.Core.Networking;

/// <summary>
/// Encodes and decodes PacketFrame instances across raw TCP byte streams,
/// safely handling partial reads, coalesced frames, length limits, and CRC-32 validation.
/// </summary>
public static class FrameCodec
{
    /// <summary>
    /// Serializes a PacketFrame into its wire-format byte array.
    /// </summary>
    public static byte[] Encode(PacketFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        byte[] payload = frame.Payload ?? Array.Empty<byte>();

        if (payload.Length > PacketFrame.MaxPayloadBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frame),
                $"Payload size ({payload.Length} bytes) exceeds maximum allowed ({PacketFrame.MaxPayloadBytes} bytes).");
        }

        int totalSize = PacketFrame.HeaderSize + payload.Length + PacketFrame.TrailerSize;
        byte[] buffer = new byte[totalSize];

        buffer[0] = PacketFrame.MagicByte1;
        buffer[1] = PacketFrame.MagicByte2;
        buffer[2] = (byte)frame.Type;
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(3, 4), frame.SequenceNumber);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(7, 4), payload.Length);

        if (payload.Length > 0)
        {
            payload.CopyTo(buffer, PacketFrame.HeaderSize);
        }

        uint crc = PacketFrame.ComputeCrc32(buffer.AsSpan(0, PacketFrame.HeaderSize + payload.Length));
        BinaryPrimitives.WriteUInt32BigEndian(
            buffer.AsSpan(PacketFrame.HeaderSize + payload.Length, PacketFrame.TrailerSize),
            crc);

        return buffer;
    }

    /// <summary>
    /// Attempts to decode a single complete frame from the front of <paramref name="buffer"/>.
    /// Returns false if more bytes are needed (partial TCP read).
    /// Throws InvalidDataException if magic bytes, message type, payload length, or CRC-32 are invalid.
    /// </summary>
    public static bool TryDecode(
        ReadOnlySpan<byte> buffer,
        out PacketFrame? frame,
        out int bytesConsumed)
    {
        frame = null;
        bytesConsumed = 0;

        if (buffer.Length < PacketFrame.HeaderSize)
        {
            return false;
        }

        if (buffer[0] != PacketFrame.MagicByte1 || buffer[1] != PacketFrame.MagicByte2)
        {
            throw new InvalidDataException(
                $"Invalid frame magic bytes: 0x{buffer[0]:X2} 0x{buffer[1]:X2}.");
        }

        byte rawType = buffer[2];
        if (!Enum.IsDefined(typeof(PacketMessageType), rawType))
        {
            throw new InvalidDataException($"Unknown packet message type: {rawType}.");
        }

        int payloadLength = BinaryPrimitives.ReadInt32BigEndian(buffer.Slice(7, 4));
        if (payloadLength < 0 || payloadLength > PacketFrame.MaxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Invalid frame payload length: {payloadLength} bytes.");
        }

        int totalFrameSize = PacketFrame.HeaderSize + payloadLength + PacketFrame.TrailerSize;
        if (buffer.Length < totalFrameSize)
        {
            return false; // Wait for remaining bytes of this frame
        }

        uint expectedCrc = PacketFrame.ComputeCrc32(
            buffer.Slice(0, PacketFrame.HeaderSize + payloadLength));
        uint actualCrc = BinaryPrimitives.ReadUInt32BigEndian(
            buffer.Slice(PacketFrame.HeaderSize + payloadLength, PacketFrame.TrailerSize));

        if (expectedCrc != actualCrc)
        {
            throw new InvalidDataException(
                $"CRC-32 checksum mismatch (expected 0x{expectedCrc:X8}, got 0x{actualCrc:X8}).");
        }

        uint sequenceNumber = BinaryPrimitives.ReadUInt32BigEndian(buffer.Slice(3, 4));
        byte[] payload = payloadLength == 0
            ? Array.Empty<byte>()
            : buffer.Slice(PacketFrame.HeaderSize, payloadLength).ToArray();

        frame = new PacketFrame((PacketMessageType)rawType, sequenceNumber, payload);
        bytesConsumed = totalFrameSize;
        return true;
    }
}