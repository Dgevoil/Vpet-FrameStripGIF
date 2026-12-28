using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Media;

namespace FrameStrip
{
    // Build one palette for the entire strip, so unchanged areas never shimmer.
    // Source pixels are non-premultiplied BGRA32. GIF offers one bit of alpha.
    internal sealed class ColorTable
    {
        private struct Sum
        {
            public long Count, R, G, B;
            public void Add(Sum x)
            {
                Count += x.Count; R += x.R; G += x.G; B += x.B;
            }
            public int Mean(int channel)
            {
                long component = channel == 0 ? R : (channel == 1 ? G : B);
                return (int)((component + Count / 2) / Count);
            }
            public Color Average()
            {
                return Color.FromRgb((byte)Mean(0), (byte)Mean(1), (byte)Mean(2));
            }
            public double Score()
            {
                return ((double)R * R + (double)G * G + (double)B * B) / Count;
            }
        }

        private sealed class Sample
        {
            public Sum Total;
            public byte Index;
        }

        // A split maximizes the decrease in squared color error. Evaluate
        // RGB plane cuts using 256 weighted bins per axis, without sorting.
        private sealed class Group
        {
            public readonly List<Sample> Samples;
            public Sum Total;
            public double Gain;
            public int Channel, Cut;

            public Group(List<Sample> samples)
            {
                Samples = samples;
                foreach (Sample s in samples) Total.Add(s.Total);
                if (samples.Count <= 1) return;
                Sum[] bins = new Sum[256];
                double baseline = Total.Score();
                for (int axis = 0; axis < 3; axis++)
                {
                    Array.Clear(bins, 0, bins.Length);
                    foreach (Sample s in samples) bins[s.Total.Mean(axis)].Add(s.Total);
                    Sum left = new Sum();
                    Sum right = Total;
                    for (int i = 0; i < 255; i++)
                    {
                        Sum bin = bins[i];
                        if (bin.Count == 0) continue;
                        left.Add(bin);
                        right.Count -= bin.Count;
                        if (right.Count == 0) break;
                        right.R -= bin.R; right.G -= bin.G; right.B -= bin.B;
                        double improvement = left.Score() + right.Score() - baseline;
                        if (improvement <= Gain) continue;
                        Gain = improvement;
                        Channel = axis;
                        Cut = i;
                    }
                }
            }

            public void Split(out Group first, out Group second)
            {
                List<Sample> a = new List<Sample>(), b = new List<Sample>();
                foreach (Sample s in Samples)
                    (s.Total.Mean(Channel) <= Cut ? a : b).Add(s);
                first = new Group(a);
                second = new Group(b);
            }
        }

        private Dictionary<int, Sample> colors = new Dictionary<int, Sample>();
        private int mask = 0xFFFFFF;
        public bool Transparent { get; private set; }

        // Only reduce the histogram for photos with very many unique colors.
        // Color sums still use the full RGB values for the palette entries.
        private void LimitHistogram()
        {
            mask = 0xF8F8F8;
            var smaller = new Dictionary<int, Sample>();
            foreach (var entry in colors)
            {
                Sample s;
                int key = entry.Key & mask;
                if (!smaller.TryGetValue(key, out s)) smaller.Add(key, s = new Sample());
                s.Total.Add(entry.Value.Total);
            }
            colors = smaller;
        }

        public void Collect(byte[] bgra, int length, CancellationToken cancel)
        {
            int previous = -1;
            Sample s = null;
            for (int i = 0; i < length; i += 4)
            {
                if ((i & 0xFFFFF) == 0) cancel.ThrowIfCancellationRequested();
                if (bgra[i + 3] < 128) { Transparent = true; continue; }
                int r = bgra[i + 2], g = bgra[i + 1], b = bgra[i];
                int key = ((r << 16) | (g << 8) | b) & mask;
                if (key != previous)
                {
                    if (colors.Count >= 65536)
                    {
                        LimitHistogram();
                        key &= mask;
                    }
                    if (!colors.TryGetValue(key, out s)) colors.Add(key, s = new Sample());
                    previous = key;
                }
                s.Total.Count++; s.Total.R += r; s.Total.G += g; s.Total.B += b;
            }
        }

        public Color[] Build(CancellationToken cancel)
        {
            var result = new List<Color>();
            if (Transparent) result.Add(Color.FromArgb(0, 0, 0, 0));
            int first = result.Count;
            if (colors.Count <= 256 - first)
            {
                foreach (var s in colors.Values)
                {
                    s.Index = (byte)result.Count;
                    result.Add(s.Total.Average());
                }
                return result.ToArray();
            }
            var groups = new List<Group> { new Group(new List<Sample>(colors.Values)) };
            while (groups.Count < 256 - first)
            {
                cancel.ThrowIfCancellationRequested();
                int best = 0;
                for (int i = 1; i < groups.Count; i++)
                    if (groups[i].Gain > groups[best].Gain) best = i;
                if (groups[best].Gain <= 0) break;
                Group a, b;
                groups[best].Split(out a, out b);
                groups[best] = a;
                groups.Add(b);
            }
            int[] rr = new int[256], gg = new int[256], bb = new int[256];
            foreach (var g in groups)
            {
                Color c = g.Total.Average();
                rr[result.Count] = c.R; gg[result.Count] = c.G; bb[result.Count] = c.B;
                result.Add(c);
            }
            foreach (var s in colors.Values)
            {
                cancel.ThrowIfCancellationRequested();
                int r = s.Total.Mean(0), g = s.Total.Mean(1), b = s.Total.Mean(2);
                int best = Int32.MaxValue;
                for (int i = first; i < result.Count; i++)
                {
                    int dr = r - rr[i], dg = g - gg[i], db = b - bb[i];
                    int d = dr * dr + dg * dg + db * db;
                    if (d < best) { best = d; s.Index = (byte)i; }
                }
            }
            return result.ToArray();
        }

        public void Map(byte[] bgra, int start, int stride, int side, byte[] dest, CancellationToken cancel)
        {
            int pos = 0, previous = -1;
            byte mapped = 0;
            for (int y = 0; y < side; y++)
            {
                cancel.ThrowIfCancellationRequested();
                int pixel = start + stride * y;
                for (int x = 0; x < side; x++, pixel += 4)
                {
                    if (bgra[pixel + 3] < 128) { dest[pos++] = 0; continue; }
                    int key = ((bgra[pixel + 2] << 16) | (bgra[pixel + 1] << 8) | bgra[pixel]) & mask;
                    if (key != previous)
                    {
                        mapped = colors[key].Index;
                        previous = key;
                    }
                    dest[pos++] = mapped;
                }
            }
        }
    }
}
