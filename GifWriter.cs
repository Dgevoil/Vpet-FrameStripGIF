using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media;

namespace FrameStrip
{
    // Full-canvas GIF89a frames with one shared palette. A repeated frame is
    // still an independent frame with its own Graphics Control Extension.
    internal sealed class GifWriter
    {
        private readonly BinaryWriter output;
        private readonly Stream stream;
        private readonly int side, minimumCodeSize;
        private readonly bool transparency;
        private readonly int[] keys = new int[8192];
        private readonly int[] values = new int[8192];
        private readonly byte[] block = new byte[255];
        private int used, bits, buffer;

        public GifWriter(Stream target, int size, Color[] colors, bool transparent)
        {
            if (size < 1 || size > 65535 || colors.Length < 1 || colors.Length > 256)
                throw new ArgumentOutOfRangeException();
            stream = target;
            output = new BinaryWriter(target, Encoding.ASCII, true);
            side = size;
            transparency = transparent;
            int depth = 1;
            while ((1 << depth) < colors.Length) depth++;
            minimumCodeSize = Math.Max(2, depth);
            output.Write(Encoding.ASCII.GetBytes("GIF89a"));
            output.Write((ushort)side);
            output.Write((ushort)side);
            output.Write((byte)(0xF0 | (depth - 1)));
            output.Write((ushort)0);
            for (int i = 0; i < (1 << depth); i++)
            {
                Color c = i < colors.Length ? colors[i] : Colors.Black;
                output.Write(c.R);
                output.Write(c.G);
                output.Write(c.B);
            }
            output.Write(new byte[] { 0x21, 0xFF, 11 });
            output.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            output.Write(new byte[] { 3, 1, 0, 0, 0 }); // Loop forever.
        }

        public long AddFrame(byte[] indices, int delayInHundredths, CancellationToken cancel)
        {
            if (indices.LongLength != (long)side * side)
                throw new ArgumentException("Unexpected pixel count.");
            output.Write(new byte[] { 0x21, 0xF9, 4 });
            // Restore the background before painting the next transparent frame.
            output.Write((byte)(transparency ? 0x09 : 0x04));
            long delayPosition = stream.Position;
            output.Write((ushort)delayInHundredths);
            output.Write((ushort)0);
            output.Write((byte)0x2C);
            output.Write(0);
            output.Write((ushort)side);
            output.Write((ushort)side);
            output.Write((byte)0);
            output.Write((byte)minimumCodeSize);
            Compress(indices, cancel);
            output.Write((byte)0);
            return delayPosition;
        }

        public void Finish()
        {
            output.Write((byte)0x3B);
            output.Flush();
        }

        private void FlushBlock()
        {
            if (used == 0) return;
            output.Write((byte)used);
            output.Write(block, 0, used);
            used = 0;
        }

        private void Send(int code, int width)
        {
            buffer |= code << bits;
            bits += width;
            while (bits >= 8)
            {
                block[used++] = (byte)buffer;
                if (used == block.Length) FlushBlock();
                buffer >>= 8;
                bits -= 8;
            }
        }

        private void Compress(byte[] pixels, CancellationToken cancel)
        {
            int clear = 1 << minimumCodeSize, end = clear + 1;
            int next = end + 1, width = minimumCodeSize + 1;
            Array.Clear(keys, 0, keys.Length);
            bits = buffer = used = 0;
            Send(clear, width);
            int prefix = pixels[0];
            for (int i = 1; i < pixels.Length; i++)
            {
                if ((i & 0x3FFFF) == 0) cancel.ThrowIfCancellationRequested();
                int value = pixels[i];
                int key = ((prefix << 8) | value) + 1;
                int slot = (int)(unchecked((uint)key * 2654435761u) >> 19);
                while (keys[slot] != 0 && keys[slot] != key)
                    slot = (slot + 1) & 8191;
                if (keys[slot] == key)
                {
                    prefix = values[slot];
                    continue;
                }
                Send(prefix, width);
                // The decoder learns an entry one code later than the encoder.
                if (next == (1 << width) && width < 12) width++;
                if (next < 4096)
                {
                    keys[slot] = key;
                    values[slot] = next++;
                }
                else
                {
                    Send(clear, width);
                    Array.Clear(keys, 0, keys.Length);
                    width = minimumCodeSize + 1;
                    next = end + 1;
                }
                prefix = value;
            }
            Send(prefix, width);
            if (next == (1 << width) && width < 12) width++;
            Send(end, width);
            if (bits > 0)
            {
                block[used++] = (byte)buffer;
                bits = buffer = 0;
            }
            FlushBlock();
        }
    }
}
