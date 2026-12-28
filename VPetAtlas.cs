using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FrameStrip
{
    internal sealed class VPetAtlas
    {
        private struct Frame
        {
            internal Int32Rect Crop;
            internal int Left, Top;
        }

        private readonly List<Frame> frames = new List<Frame>();
        private byte[] sheet;
        private int width;
        internal int Side { get; private set; }
        internal int Count { get { return frames.Count; } }
        internal int Page { get; private set; }
        internal int Pages { get; private set; }
        internal string MetaFile { get; private set; }

        private static InputError Invalid()
        {
            return new InputError(Converter.RatioMessage,
                "配套的 .meta 文件与图片不匹配或内容不完整。\n请确认两个文件来自同一份图集。");
        }

        // Missing or unusable metadata permits the caller to try a regular strip.
        // Keep the specific failure for images that cannot be split either way.
        internal static VPetAtlas TryLoad(string input, BitmapSource image, CancellationToken cancel,
                                         out InputError failure)
        {
            cancel.ThrowIfCancellationRequested();
            failure = null;
            try
            {
                foreach (var match in MetaLookup.Candidates(input, cancel))
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        var atlas = new VPetAtlas { Page = match.Page, MetaFile = match.FileName, width = image.PixelWidth };
                        atlas.ReadLayout(image.PixelHeight, cancel);
                        atlas.ReadPixels(image, cancel);
                        return atlas;
                    }
                    catch (InputError ex) { failure = ex; }
                    catch (Exception ex) { failure = LookupError(ex); if (failure == null) throw; }
                }
            }
            // The optional Steam library index may itself be unavailable.
            catch (Exception ex) { failure = LookupError(ex); if (failure == null) throw; }
            return null;
        }

        private static InputError LookupError(Exception ex)
        {
            if (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is ArgumentException || ex is NotSupportedException) return Invalid();
            return null;
        }

        private static int[] Fields(string row)
        {
            if (String.IsNullOrWhiteSpace(row) || row.Length > 256) throw Invalid();
            string[] values = row.Split(',');
            if (values.Length != 7) throw Invalid();
            int[] numbers = new int[7];
            for (int i = 0; i < 7; i++)
                if (!Int32.TryParse(values[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                    throw Invalid();
            return numbers;
        }

        // The header describes the original canvas, union bounds and page count.
        // Each following row is page, sheet x/y, crop width/height, canvas x/y.
        // Preserve file order even when the packed positions are not sorted.
        private void ReadLayout(int height, CancellationToken cancel)
        {
            using (var file = File.OpenRead(MetaFile))
            using (var reader = new StreamReader(file))
            {
                if (file.Length > 1024 * 1024 || (long)width * height > 33554432) throw Invalid();
                int[] header = Fields(reader.ReadLine());
                Side = header[0];
                Pages = header[6];
                if (Side < 1 || Side != header[1] || Side > 4096 || Pages < 1 || Pages > 4096 || Page >= Pages)
                    throw Invalid();
                int left = Side, top = Side, right = 0, bottom = 0, rows = 0;
                var pages = new HashSet<int>();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    if (++rows > 16384) throw Invalid();
                    int[] v = Fields(line);
                    int w = v[3], h = v[4];
                    if (v[0] >= Pages || w == 0 || h == 0 || w > Side - v[5] || h > Side - v[6])
                        throw Invalid();
                    pages.Add(v[0]);
                    left = Math.Min(left, v[5]); top = Math.Min(top, v[6]);
                    right = Math.Max(right, v[5] + w); bottom = Math.Max(bottom, v[6] + h);
                    // A single drop processes the selected page only.
                    if (v[0] != Page) continue;
                    if (w > width - v[1] || h > height - v[2]) throw Invalid();
                    frames.Add(new Frame { Crop = new Int32Rect(v[1], v[2], w, h), Left = v[5], Top = v[6] });
                }
                if (Count == 0 || pages.Count != Pages || left != header[2] || top != header[3]
                    || right - left != header[4] || bottom - top != header[5]
                    || (long)Side * Side * Count > 1073741824L) throw Invalid();
            }
        }

        private void ReadPixels(BitmapSource image, CancellationToken cancel)
        {
            int pixels = checked(width * image.PixelHeight);
            var assigned = new bool[pixels];
            var seen = new HashSet<Int32Rect>();
            foreach (var frame in frames)
            {
                cancel.ThrowIfCancellationRequested();
                Int32Rect r = frame.Crop;
                // Identical regions can be referenced twice. Partial overlap is invalid.
                if (!seen.Add(r)) continue;
                for (int y = r.Y; y < r.Y + r.Height; y++)
                {
                    int p = y * width + r.X;
                    for (int end = p + r.Width; p < end; p++)
                    {
                        if (assigned[p]) throw Invalid();
                        assigned[p] = true;
                    }
                }
            }
            if (image.Format != PixelFormats.Bgra32)
                image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            sheet = new byte[checked(pixels * 4)];
            cancel.ThrowIfCancellationRequested();
            image.CopyPixels(sheet, width * 4, 0);
            // Reject mismatches instead of silently dropping disconnected effects.
            for (int p = 0; p < pixels; p++)
            {
                if ((p & 0xFFFFF) == 0) cancel.ThrowIfCancellationRequested();
                if (!assigned[p] && sheet[4 * p + 3] != 0) throw Invalid();
            }
        }

        internal void CopyFrame(int index, byte[] dest)
        {
            Frame frame = frames[index];
            Int32Rect r = frame.Crop;
            Array.Clear(dest, 0, dest.Length);
            for (int y = 0; y < r.Height; y++)
                Buffer.BlockCopy(sheet, ((r.Y + y) * width + r.X) * 4, dest,
                    ((frame.Top + y) * Side + frame.Left) * 4, r.Width * 4);
        }
    }
}
