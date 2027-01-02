namespace SensorMonitor.Core.Networking;

/// <summary>
/// Application-layer frame types sent over the TCP byte stream (Task N5).
/// </summary>
public enum PacketMessageType : byte
{
    Data = 1,
    Ack = 2,
    Nack = 3
}

/// <summary>
/// Wire format for one application-level message over TCP:
/// [Magic: 2B ("FG")] [Type: 1B] [SeqNum: 4B] [PayloadLen: 4B] [Payload: NB] [CRC32: 4B]
/// </summary>
public sealed record PacketFrame(
    PacketMessageType Type,
    uint SequenceNumber,
    byte[] Payload)
{
    public const byte MagicByte1 = 0x46; // 'F'
    public const byte MagicByte2 = 0x47; // 'G'
    public const int HeaderSize = 11;    // 2 (Magic) + 1 (Type) + 4 (SeqNum) + 4 (PayloadLen)
    public const int TrailerSize = 4;    // 4 (CRC32 Checksum)
    public const int MinFrameSize = HeaderSize + TrailerSize; // 15 bytes (empty payload)
    public const int MaxPayloadBytes = 64 * 1024; // 64 KB maximum payload guard

    /// <summary>
    /// Computes an IEEE 802.3 CRC-32 checksum over the header + payload to detect corruption.
    /// </summary>
    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return ~crc;
    }
}