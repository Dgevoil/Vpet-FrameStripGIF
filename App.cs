using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FrameStrip
{
#if !VPET
    internal static class App
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                var app = new Application();
                var ui = new MainWindow();
                if (args.Length > 0)
                    ui.Window.Loaded += delegate { ui.Start(args); };
                app.Run(ui.Window);
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法打开程序。\n" + ex.GetBaseException().Message,
                    "序列帧转 GIF", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
#endif

    internal sealed class MainWindow
    {
        public readonly Window Window;
        private readonly Func<string, bool> askWhereToSave;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch clock = new Stopwatch();
        private CancellationTokenSource active;
        private bool closing;
        private Conversion current;
        private int hold = 3;
        private FrameTiming timing;
        private string sourcePath;
        private readonly Dictionary<int, string> saved = new Dictionary<int, string>();

        private T Part<T>(string name) where T : FrameworkElement
        {
            return (T)Window.FindName(name);
        }

        public MainWindow() : this(null) { }

        internal MainWindow(Func<string, bool> askWhereToSave)
        {
            this.askWhereToSave = askWhereToSave;
            var assembly = Assembly.GetExecutingAssembly();
            using (var stream = assembly.GetManifestResourceStream("FrameStrip.Main.xaml"))
                Window = (Window)XamlReader.Load(stream);
            using (var stream = assembly.GetManifestResourceStream("FrameStrip.ico"))
            {
                var icon = System.Windows.Media.Imaging.BitmapFrame.Create(stream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                Window.Icon = icon;
            }
            // Show the supplied illustration at its native pixel size at 125% DPI.
            // The surrounding labels, background and controls are all live WPF.
            using (var stream = assembly.GetManifestResourceStream("FrameStrip.Artwork.png"))
            {
                var art = new BitmapImage();
                art.BeginInit();
                art.CacheOption = BitmapCacheOption.OnLoad;
                art.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                art.StreamSource = stream;
                art.SourceRect = new Int32Rect(292, 98, 208, 224);
                art.EndInit();
                art.Freeze();
                Part<Image>("Illustration").Source = art;
            }

            timer = new DispatcherTimer(DispatcherPriority.Background, Window.Dispatcher);
            timer.Tick += delegate { Tick(); };
            Window.StateChanged += delegate { Tick(); };
            for (int i = 3; i <= 5; i++)
            {
                int frames = i;
                Part<RadioButton>("Hold" + i).Checked += delegate { SelectHold(frames); };
            }
            SelectHold(3);
            foreach (string button in new[] { "Choose", "Retry", "Again" })
                Part<Button>(button).Click += delegate { Pick(); };
            Part<Grid>("Idle").MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!e.Handled && !Part<Button>("Choose").IsMouseOver) Pick();
            };
            Part<Button>("Reveal").Click += delegate { Reveal(); };
            Part<Button>("SaveSpeed").Click += delegate
            {
                if (current != null) Convert(new[] { sourcePath }, true);
            };
            Part<Button>("Cancel").Click += delegate { if (active != null) active.Cancel(); };
            Window.PreviewDragEnter += DragOver;
            Window.PreviewDragOver += DragOver;
            Window.PreviewDragLeave += delegate { Overlay(false); };
            Window.PreviewDrop += Drop;
            Window.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    if (active != null) active.Cancel();
                    else Show("Idle");
                    e.Handled = true;
                }
                if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control && active == null)
                {
                    e.Handled = true;
                    Pick();
                }
            };
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (active != null)
                {
                    e.Cancel = true;
                    closing = true;
                    active.Cancel();
                }
            };
            Window.Closed += delegate
            {
                timer.Stop();
                if (active != null) active.Cancel();
            };
            Show("Idle");
        }

        private void SelectHold(int frames)
        {
            hold = frames;
            int ms = (1000 * frames + FrameTiming.Fps / 2) / FrameTiming.Fps;
            Part<TextBlock>("DelayNote").Text = (frames == 3 ? "" : "约 ") + ms + " 毫秒/张";
            Part<TextBlock>("DragTiming").Text = "每张播放 " + frames + " 帧  ·  30 帧/秒";
            if (current != null) RefreshPreview();
        }

        // Always reference the elapsed time, even if Windows delivers a tick late.
        private void Tick()
        {
            timer.Stop();
            if (current == null || Window.WindowState == WindowState.Minimized) return;
            long ms = clock.ElapsedMilliseconds;
            int frame = timing.FrameAt(ms);
            Part<Image>("Preview").Source = current.Preview[frame];
            if (current.Count == 1) return;
            timer.Interval = TimeSpan.FromMilliseconds(timing.UntilNext(ms, frame));
            timer.Start();
        }

        private void Overlay(bool shown)
        {
            Part<Grid>("DragPanel").Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DragOver(object sender, DragEventArgs e)
        {
            bool ok = active == null && e.Data.GetDataPresent(DataFormats.FileDrop) &&
                      (e.AllowedEffects & DragDropEffects.Copy) != 0;
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            Overlay(ok);
            e.Handled = true;
        }

        private void Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            Overlay(false);
            if (active != null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            try
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                e.Effects = DragDropEffects.Copy;
                Start(files);
            }
            catch (Exception)
            {
                Problem("未能读取拖入的图片", "请使用“选择图片”按钮打开这张图片。");
            }
        }

        private void Pick()
        {
            if (active != null) return;
            var dialog = new OpenFileDialog
            {
                Title = "选择一张序列帧图片",
                Filter = "图片文件|*.png;*.bmp;*.jpg;*.jpeg;*.jfif;*.gif;*.tif;*.tiff;*.webp|所有文件|*.*",
                Multiselect = false,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog(Window) == true) Start(new[] { dialog.FileName });
        }

        private void Show(string panel)
        {
            Overlay(false);
            timer.Stop();
            clock.Reset();
            current = null;
            Part<Image>("Preview").Source = null;
            foreach (string name in new[] { "Idle", "Busy", "Done", "Problem" })
                Part<FrameworkElement>(name).Visibility = name == panel ? Visibility.Visible : Visibility.Collapsed;
            Part<Grid>("SpeedPanel").IsEnabled = panel != "Busy";
            Part<TextBlock>("LoopNote").Text = "无限循环";
            var folder = Part<TextBlock>("FolderNote");
            folder.Text = "原图同目录";
            folder.ToolTip = null;
            Part<StackPanel>("FolderPanel").ToolTip = askWhereToSave == null
                ? "与原图保存在同一文件夹，重名时自动添加编号"
                : "普通图片保存到原图目录，游戏和工坊目录中的图片会提示另选位置";
            Part<Button>("Choose").IsDefault = panel == "Idle";
            Part<Button>("Retry").IsDefault = panel == "Problem";
            Part<Button>("Again").IsDefault = panel == "Done";
            Part<Button>("SaveSpeed").IsDefault = false;
        }

        private void Problem(string message, string detail)
        {
            Show("Problem");
            Part<TextBlock>("Message").Text = message;
            Part<TextBlock>("Detail").Text = detail;
        }

        private string OutputName(string input)
        {
            string suffix = hold == 3 ? "" : "_" + hold + "帧";
            return Path.GetFileNameWithoutExtension(input) + suffix + ".gif";
        }

        private string AskDestination(string target, string title)
        {
            var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = "GIF 动图|*.gif", FileName = Path.GetFileName(target),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                DefaultExt = ".gif", RestoreDirectory = true, OverwritePrompt = false
            };
            if (dialog.ShowDialog(Window) != true) throw new OperationCanceledException();
            return Path.ChangeExtension(dialog.FileName, ".gif");
        }

        private void Success(Conversion result, string input, bool alternate)
        {
            Show("Done");
            if (!alternate) saved.Clear();
            sourcePath = input;
            saved[result.Timing.Hold] = result.FileName;
            current = result;
            RefreshPreview();
        }

        private void RefreshPreview()
        {
            timing = hold == current.Timing.Hold ? current.Timing : new FrameTiming(current.Count, hold);
            string output;
            bool exists = saved.TryGetValue(hold, out output) && File.Exists(output);
            if (!exists) output = Path.Combine(Path.GetDirectoryName(current.FileName), OutputName(sourcePath));
            Part<Grid>("SavedIcon").Visibility = exists ? Visibility.Visible : Visibility.Collapsed;
            Part<Grid>("PlayIcon").Visibility = exists ? Visibility.Collapsed : Visibility.Visible;
            Part<TextBlock>("Status").Text = exists ? "已保存" : "预览中";
            var name = Part<TextBlock>("SavedName");
            name.Text = Path.GetFileName(output);
            name.ToolTip = exists ? output : "点击“另存此速度”生成新文件，已保存的 GIF 不变。";
            Part<Button>("Reveal").Visibility = exists ? Visibility.Visible : Visibility.Collapsed;
            Part<Button>("SaveSpeed").Visibility = exists ? Visibility.Collapsed : Visibility.Visible;
            Part<Button>("Again").IsDefault = exists;
            Part<Button>("SaveSpeed").IsDefault = !exists;
            var folder = Part<TextBlock>("FolderNote");
            folder.Text = String.Equals(Path.GetDirectoryName(output),
                Path.GetDirectoryName(sourcePath), StringComparison.OrdinalIgnoreCase) ? "原图同目录" : "自选目录";
            Part<StackPanel>("FolderPanel").ToolTip = Path.GetDirectoryName(output);
            var spec = String.Format("{0} × {0} 像素   ·   {1} 张   ·   ", current.Side, current.Count);
            if (current.Count == 1)
            {
                Part<TextBlock>("LoopNote").Text = "单帧图片";
                spec += current.MetaFile == null ? "正方形原图，单帧无动作" : "单帧无动作";
            }
            else
            {
                spec += String.Format(CultureInfo.InvariantCulture, "每轮 {0:0.##} 秒", timing.Cycle / 100.0);
            }
            if (current.MetaFile != null)
                spec += current.Pages == 1 ? "   ·   图集还原" :
                    String.Format("   ·   图集第 {0}/{1} 页", current.Page + 1, current.Pages);
            var details = Part<TextBlock>("Details");
            details.Text = spec;
            details.ToolTip = current.MetaFile == null ? null : "已按配套文件还原每帧位置\n" + current.MetaFile;
            clock.Restart();
            Tick();
        }

        private void Reveal()
        {
            string path;
            if (current == null || !saved.TryGetValue(hold, out path)) return;
            if (!File.Exists(path)) { RefreshPreview(); return; }
            try
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, "/select,\"" + path + "\"")
                    { UseShellExecute = false });
            }
            catch (Exception)
            {
                MessageBox.Show(Window, "GIF 保存在\n" + path, Window.Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        public void Start(string[] files)
        {
            Convert(files, false);
        }

        private async void Convert(string[] files, bool alternate)
        {
            if (active != null) return;
            int selected = hold;
            Conversion previous = alternate ? current : null;
            var job = new CancellationTokenSource();
            active = job;
            try
            {
                string input = alternate && previous.Encoded != null ? sourcePath : Converter.OneFile(files);
                string target = Path.Combine(Path.GetDirectoryName(alternate ? previous.FileName : input), OutputName(input));
                Show("Busy");
                Part<TextBlock>("BusyName").Text = Path.GetFileName(input);
                Part<Border>("Bar").Width = 0;
                if (!alternate && askWhereToSave != null && askWhereToSave(input))
                {
                    // Validate before asking for a destination. Never write to a cache
                    // or subscribed mod as a side effect of dropping a file.
                    Part<TextBlock>("FolderNote").Text = "自选目录";
                    await Task.Run(() => Converter.Validate(input, job.Token), job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    target = AskDestination(target, "建议保存在游戏目录以外，请选择 GIF 保存位置");
                }
                var progress = new Progress<int>(delegate(int percent)
                {
                    if (job == active) Part<Border>("Bar").Width = 2.84 * percent;
                });
                for (int pass = 0; pass < 2; pass++)
                {
                    try
                    {
                        Conversion result = await Task.Run(() =>
                            Converter.ConvertFile(input, target, selected, true, progress, job.Token, previous), job.Token);
                        Success(result, input, alternate);
                        break;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (pass != 0 || closing) throw;
                        target = AskDestination(target, "无法写入当前目录，请选择 GIF 保存位置");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (previous == null) Show("Idle");
                else Success(previous, sourcePath, true);
            }
            catch (InputError ex) { Problem(ex.Message, ex.Detail); }
            catch (UnauthorizedAccessException)
            {
                Problem("没有文件访问权限", "请检查图片能否读取，以及所在文件夹是否可写。");
            }
            catch (PathTooLongException)
            {
                Problem("文件路径过长", "请缩短文件名，或者将图片移到层级较少的文件夹。");
            }
            catch (IOException)
            {
                Problem("无法读取或保存文件", "请确认文件未被占用、磁盘空间充足，并且文件夹可写。");
            }
            catch (Exception ex)
            {
                if (ex is OutOfMemoryException || ex is OverflowException)
                    Problem("图片尺寸过大", "可用内存不足，请缩小原图尺寸后重试。");
                else
                    Problem("无法读取这张图片", "请使用有效的静态图片，例如 PNG、JPG 或 BMP。");
            }
            finally
            {
                active = null;
                job.Dispose();
                if (closing) Window.Close();
            }
        }
    }
}
