using System;
using System.Buffers.Binary;

namespace FusionMP.Core.Net
{
    /// <summary>Frame: [u32 length][u16 type][u32 seq][u32 hostTick][payload], little-endian; length = 10 + payload.</summary>
    public static class FrameCodec
    {
        public const int HeaderBytes = 14;
        public const int MaxFrameBytes = 16 * 1024 * 1024;
        internal const int MinLength = 10;
        internal const int MaxLength = MaxFrameBytes - 4;

        public static byte[] Encode(MsgType type, uint seq, uint hostTick, ReadOnlySpan<byte> payload)
        {
            long length = (long)MinLength + payload.Length;
            if (length > MaxLength)
                throw new ArgumentException("payload too large: " + payload.Length);
            var buf = new byte[HeaderBytes + payload.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)length);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), (ushort)type);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(6, 4), seq);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(10, 4), hostTick);
            payload.CopyTo(buf.AsSpan(HeaderBytes));
            return buf;
        }
    }
}
