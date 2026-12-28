using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FrameStrip
{
    internal sealed class InputError : Exception
    {
        public readonly string Detail;
        public InputError(string message, string detail) : base(message) { Detail = detail; }
    }

    // GIF stores time in hundredths. Round the timeline boundaries rather
    // than each delay so a long strip never accumulates rounding error.
    internal sealed class FrameTiming
    {
        public const int Fps = 30;
        public readonly int Hold;
        private readonly long[] starts;
        public long Cycle { get { return starts[starts.Length - 1]; } }

        public FrameTiming(int count, int hold)
        {
            if (hold < 3 || hold > 5) throw new ArgumentOutOfRangeException("hold");
            if (count < 1) throw new ArgumentOutOfRangeException("count");
            Hold = hold;
            starts = new long[count + 1];
            for (int i = 1; i <= count; i++)
                starts[i] = (i * 100L * hold + Fps / 2) / Fps;
        }

        public int Delay(int index)
        {
            return (int)(starts[index + 1] - starts[index]);
        }

        public int FrameAt(long elapsedMs)
        {
            long position = (elapsedMs / 10) % Cycle;
            int found = Array.BinarySearch(starts, position);
            return found >= 0 ? found : (~found) - 1;
        }

        public int UntilNext(long elapsedMs, int frame)
        {
            return (int)(starts[frame + 1] * 10 - (elapsedMs % (Cycle * 10)));
        }
    }

    internal sealed class Conversion
    {
        public string FileName;
        public int Side, Count;
        public string MetaFile;
        public int Page, Pages;
        public FrameTiming Timing;
        public readonly List<BitmapSource> Preview = new List<BitmapSource>();
        public long[] DelayPositions;
        public byte[] Encoded;

        public Conversion AtSpeed(int hold)
        {
            // Share the read-only GIF and frozen previews, never alter a saved copy.
            var copy = (Conversion)MemberwiseClone();
            copy.Timing = new FrameTiming(Count, hold);
            return copy;
        }
    }

    internal static class Converter
    {
        public const string RatioMessage = "该图片为非标准比例图片，需要手动校准制作";

        public static string OneFile(string[] files)
        {
            if (files == null || files.Length != 1 || String.IsNullOrWhiteSpace(files[0]))
                throw new InputError("请一次只拖入一张图片", "只需拖入图片，配套的 .meta 文件会自动查找。");
            string path = Path.GetFullPath(files[0]);
            if (Directory.Exists(path))
                throw new InputError("请拖入图片文件", "此工具仅处理单张图片，不读取文件夹。");
            if (!File.Exists(path))
                throw new InputError("找不到原图", "请确认图片仍在原来的位置。");
            return path;
        }

        private static void Report(IProgress<int> progress, int value)
        {
            if (progress != null) progress.Report(value);
        }

        private static BitmapSource ReadImage(FileStream source, CancellationToken cancel, out VPetAtlas atlas)
        {
            atlas = null;
            cancel.ThrowIfCancellationRequested();
            var decoder = BitmapDecoder.Create(source, BitmapCreateOptions.PreservePixelFormat |
                BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.IgnoreImageCache,
                BitmapCacheOption.OnDemand);
            if (decoder.Frames.Count != 1)
                throw new InputError("请选择一张静态图片", "多帧动图或多页图片无法作为序列帧图片使用。");
            BitmapSource image = decoder.Frames[0];
            int w = image.PixelWidth, h = image.PixelHeight;
            int side = Math.Min(w, h);
            if (side <= 0) throw new InputError(RatioMessage, "图片尺寸无效。");
            // A packed atlas can have a square or integer aspect ratio by chance.
            InputError metadataError;
            atlas = VPetAtlas.TryLoad(source.Name, image, cancel, out metadataError);
            cancel.ThrowIfCancellationRequested();
            if (atlas != null) return image;
            if (Math.Max(w, h) % side != 0)
                throw metadataError ?? new InputError(RatioMessage, String.Format(
                    "原图 {0} × {1} 像素，未找到匹配的 .meta 文件。\n请将配套文件和图片放在同一文件夹后重试。", w, h));
            if (side > 65535)
                throw new InputError("图片超出 GIF 的尺寸限制", "单格边长不能超过 65535 像素。");
            return image;
        }

        internal static void Validate(string input, CancellationToken cancel = default(CancellationToken))
        {
            VPetAtlas atlas;
            using (var source = File.OpenRead(input)) ReadImage(source, cancel, out atlas);
        }

        public static Conversion ConvertFile(string input, string target, int hold, bool preview,
                                              IProgress<int> progress, CancellationToken cancel, Conversion previous)
        {
            cancel.ThrowIfCancellationRequested();
            var result = new Conversion();
            string temp = null;
            string tempName = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName() + ".tmp");
            try
            {
                if (previous != null && previous.Encoded != null)
                {
                    result = previous.AtSpeed(hold);
                    using (var sink = new FileStream(tempName, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                    {
                        temp = tempName;
                        int start = 0;
                        for (int i = 0; i < result.Count; i++)
                        {
                            cancel.ThrowIfCancellationRequested();
                            int pos = (int)result.DelayPositions[i];
                            sink.Write(result.Encoded, start, pos - start);
                            int delay = result.Timing.Delay(i);
                            sink.WriteByte((byte)delay);
                            sink.WriteByte((byte)(delay >> 8));
                            start = pos + 2;
                        }
                        sink.Write(result.Encoded, start, result.Encoded.Length - start);
                    }
                }
                else
                using (var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    VPetAtlas atlas;
                    BitmapSource image = ReadImage(source, cancel, out atlas);
                    int w = image.PixelWidth, h = image.PixelHeight;
                    int side = atlas == null ? Math.Min(w, h) : atlas.Side;
                    int count = atlas == null ? Math.Max(w, h) / side : atlas.Count;
                    if (atlas != null)
                    {
                        result.MetaFile = atlas.MetaFile;
                        result.Page = atlas.Page;
                        result.Pages = atlas.Pages;
                    }
                    result.Side = side;
                    result.Count = count;
                    result.Timing = new FrameTiming(count, hold);
                    result.DelayPositions = new long[count];
                    Report(progress, 5);
                    if (atlas == null && image.Format != PixelFormats.Bgra32)
                        image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                    // Read normal strips once. For larger images, work in blocks of
                    // whole frames so the intermediate buffer stays bounded.
                    int pixels = checked(side * side);
                    // An atlas stays packed in memory. Reuse one clear canvas for all frames.
                    int batch = atlas == null ? Math.Min(count, Math.Max(1, 16777216 / pixels)) : 1;
                    byte[] data = new byte[checked(batch * pixels * 4)];
                    var table = new ColorTable();
                    for (int i = 0; i < count; i += batch)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int n = Math.Min(count - i, batch);
                        ReadBatch(image, atlas, i, n, side, data);
                        table.Collect(data, n * pixels * 4, cancel);
                        Report(progress, 5 + (int)(25L * (i + n) / count));
                    }
                    Color[] colors = table.Build(cancel);
                    var palette = preview ? new BitmapPalette(colors) : null;
                    Report(progress, 35);
                    cancel.ThrowIfCancellationRequested();
                    using (var sink = new FileStream(tempName, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536))
                    {
                        temp = tempName;
                        var gif = new GifWriter(sink, side, colors, table.Transparent);
                        byte[] indices = new byte[pixels];
                        int last = 35;
                        for (int i = 0; i < count; i += batch)
                        {
                            cancel.ThrowIfCancellationRequested();
                            int n = Math.Min(count - i, batch);
                            if (batch < count) ReadBatch(image, atlas, i, n, side, data);
                            int stride = (w >= h ? side * n : side) * 4;
                            for (int j = 0; j < n; j++)
                            {
                                int start = j * (w >= h ? side : pixels) * 4;
                                table.Map(data, start, stride, side, indices, cancel);
                                result.DelayPositions[i + j] = gif.AddFrame(indices, result.Timing.Delay(i + j), cancel);
                                if (preview) AddPreview(result, indices, palette);
                                int next = 35 + (int)(64L * (i + j + 1) / count);
                                if (next > last) { Report(progress, next); last = next; }
                            }
                        }
                        gif.Finish();
                        // Cache ordinary animations for instant timing-only exports.
                        // For large files reuse the bounded input conversion path.
                        if (preview && sink.Length <= 32L * 1024 * 1024)
                        {
                            sink.Position = 0;
                            using (var reader = new BinaryReader(sink, System.Text.Encoding.UTF8, true))
                                result.Encoded = reader.ReadBytes((int)sink.Length);
                        }
                    }
                }
                cancel.ThrowIfCancellationRequested();
                result.FileName = Publish(temp, target);
                temp = null;
                Report(progress, 100);
                return result;
            }
            finally
            {
                // Only a temporary file created by this invocation is eligible.
                if (temp != null) { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }

        private static void ReadBatch(BitmapSource image, VPetAtlas atlas, int first, int n, int side, byte[] dest)
        {
            if (atlas != null) { atlas.CopyFrame(first, dest); return; }
            bool horizontal = image.PixelWidth >= image.PixelHeight;
            var rect = horizontal ? new Int32Rect(first * side, 0, n * side, side) :
                                    new Int32Rect(0, first * side, side, n * side);
            image.CopyPixels(rect, dest, rect.Width * 4, 0);
        }

        // Do not overwrite other files, even if two conversions finish together.
        private static string Publish(string temp, string target)
        {
            string stem = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target));
            for (int i = 1; ; i++)
            {
                string name = i == 1 ? target : stem + " (" + i + ").gif";
                if (File.Exists(name) || Directory.Exists(name)) continue;
                try { File.Move(temp, name); return name; }
                catch (IOException)
                {
                    if (!File.Exists(name) && !Directory.Exists(name)) throw;
                }
            }
        }

        // Preview uses precisely the indexed colors written into the GIF.
        // Detach small thumbnails so the UI keeps no large strip or file handle.
        private static void AddPreview(Conversion result, byte[] data, BitmapPalette palette)
        {
            int side = result.Side;
            int thumb = Math.Min(360, Math.Max(1, (int)Math.Sqrt(6000000.0 / result.Count)));
            var indexed = BitmapSource.Create(side, side, 96, 96, PixelFormats.Indexed8, palette, data, side);
            BitmapSource src = new FormatConvertedBitmap(indexed, PixelFormats.Pbgra32, null, 0);
            if (side > thumb)
                src = new TransformedBitmap(src, new ScaleTransform((double)thumb / side, (double)thumb / side));
            var copy = new WriteableBitmap(src);
            copy.Freeze();
            result.Preview.Add(copy);
        }
    }
}
