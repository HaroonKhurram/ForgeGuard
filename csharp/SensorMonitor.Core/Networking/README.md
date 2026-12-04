# Task N5 — Custom Application-Level Reliable Messaging Protocol over TCP

## Wire Frame Layout
Each application message is framed over the TCP byte stream as:

| Offset | Field | Size | Description |
| :--- | :--- | :---: | :--- |
| `0..1` | `Magic` | 2 B | ASCII `"FG"` (`0x46 0x47`) header marker |
| `2` | `Type` | 1 B | `1 = Data`, `2 = Ack`, `3 = Nack` |
| `3..6` | `SequenceNumber` | 4 B | Big-endian `uint32` monotonic sequence ID |
| `7..10` | `PayloadLength` | 4 B | Big-endian `int32` byte length (`0` to `65536`) |
| `11..11+N-1` | `Payload` | `N` B | UTF-8 JSON or binary telemetry/alert payload |
| `11+N..14+N` | `CRC32` | 4 B | Big-endian IEEE 802.3 CRC-32 checksum over header + payload |

## Transport Layer (TCP) vs. Application Layer (N5) Guarantees
- **Provided by TCP:** Ordered, reliable byte-stream delivery between connected sockets, congestion control, and segment-level retransmission. TCP does **not** preserve application message boundaries or confirm that the receiving application parsed and processed a message.
- **Provided by N5 (`FrameCodec`, `ReliableTcpSender`, `ReliableTcpReceiver`):**
  1. **Explicit Message Framing:** Reconstructs discrete packets across partial TCP reads and coalesced multi-packet reads (`FrameCodec.TryDecode`).
  2. **End-to-End Integrity:** Validates header magic bytes, payload bounds (`<= 64 KB`), and CRC-32 checksums, replying with `Nack` on corruption.
  3. **Application-Level ACKs & Retransmission:** `ReliableTcpSender` waits for an explicit application `Ack` matching `SequenceNumber` and retransmits on timeout (`ackTimeout`, `maxRetries`).
  4. **Duplicate Suppression:** `ReliableTcpReceiver` tracks processed sequence numbers (`HashSet<uint>`) so retransmitted frames after a lost `Ack` are acknowledged again without duplicating application state.
