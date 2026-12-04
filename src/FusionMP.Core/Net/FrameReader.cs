using System;
using System.Buffers.Binary;

namespace FusionMP.Core.Net
{
    /// <summary>Incremental frame parser. A declared length is validated as soon as its 4 bytes
    /// are buffered, so the buffer never grows beyond one maximum frame. After a FrameException
    /// the reader is faulted and keeps throwing.</summary>
    public sealed class FrameReader
    {
        byte[] _buf = new byte[256];
        int _start, _end;
        string? _fault;
        int _maxLength = FrameCodec.MaxLength;

        /// <summary>Largest declared frame length accepted from now on (never above the protocol maximum).</summary>
        public int MaxLength
        {
            get => _maxLength;
            set => _maxLength = Math.Max(FrameCodec.MinLength, Math.Min(value, FrameCodec.MaxLength));
        }

        int Count => _end - _start;

        public void Feed(ReadOnlySpan<byte> data)
        {
            ThrowIfFaulted();
            if (data.Length == 0) return;
            if (_end + data.Length > _buf.Length)
            {
                int need = Count + data.Length;
                if (need <= _buf.Length && _start > 0)
                {
                    Buffer.BlockCopy(_buf, _start, _buf, 0, Count);
                }
                else
                {
                    var nb = new byte[Math.Max(_buf.Length * 2, need)];
                    Buffer.BlockCopy(_buf, _start, nb, 0, Count);
                    _buf = nb;
                }
                _end = Count; _start = 0;
            }
            data.CopyTo(_buf.AsSpan(_end));
            _end += data.Length;
            PeekLength(); // reject bad lengths immediately
        }

        public bool TryRead(out Frame frame)
        {
            ThrowIfFaulted();
            frame = null!;
            int length = PeekLength();
            if (length < 0 || Count < 4 + length) return false;
            var s = _buf.AsSpan(_start + 4, length);
            var type = (MsgType)BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(0, 2));
            uint seq = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(2, 4));
            uint tick = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(6, 4));
            frame = new Frame(type, seq, tick, s.Slice(10).ToArray());
            _start += 4 + length;
            if (_start == _end) { _start = 0; _end = 0; }
            return true;
        }

        /// <summary>Returns the declared length of the frame at the head, or -1 if fewer than 4 bytes buffered.</summary>
        int PeekLength()
        {
            if (Count < 4) return -1;
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(_buf.AsSpan(_start, 4));
            if (len < FrameCodec.MinLength || len > _maxLength)
            {
                _fault = "bad frame length " + len + " (limit " + _maxLength + ")";
                throw new FrameException(_fault);
            }
            return (int)len;
        }

        void ThrowIfFaulted()
        {
            if (_fault != null) throw new FrameException(_fault);
        }
    }
}
