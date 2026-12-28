using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using VPet_Simulator.Windows.Interface;

namespace FrameStrip
{
    public sealed class FrameStripPlugin : MainPlugin
    {
        public override string PluginName { get { return "FrameStripGif"; } }
        private MenuItem parent;
        private MenuItem item;
        private Visibility originalVisibility;
        private MainWindow viewer;
        private bool ended;

        // VPet constructs plugins before its toolbar is ready.
        public FrameStripPlugin(IMainWindow host) : base(host) { }

        private void OnUiThread(Action action)
        {
            var dispatcher = MW.Dispatcher;
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }

        public override void LoadPlugin()
        {
            OnUiThread(delegate
            {
                if (item != null || ended) return;
                parent = MW.Main.ToolBar.MenuMODConfig;
                originalVisibility = parent.Visibility;
                item = new MenuItem { Header = "序列帧转 GIF" };
                item.Click += OpenTool;
                parent.Items.Add(item);
                parent.Visibility = Visibility.Visible;
            });
        }

        private void OpenTool(object sender, RoutedEventArgs e) { Setting(); }

        // Only inspect the normalized path of the single file the user selected.
        internal static bool IsManagedPath(string input)
        {
            string game = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
                + Path.DirectorySeparatorChar;
            return input.StartsWith(game, StringComparison.OrdinalIgnoreCase)
                || input.IndexOf(@"\steamapps\workshop\content\1920960\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public override void Setting()
        {
            OnUiThread(delegate
            {
                if (ended) return;
                try
                {
                    if (viewer == null)
                    {
                        var created = new MainWindow(IsManagedPath);
                        created.Window.Closed += delegate { if (viewer == created) viewer = null; };
                        viewer = created;
                    }
                    var window = viewer.Window;
                    if (!window.IsVisible) window.Show();
                    if (window.WindowState == WindowState.Minimized)
                        window.WindowState = WindowState.Normal;
                    window.Activate();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("无法打开序列帧转 GIF。\n" + ex.GetBaseException().Message,
                        "序列帧转 GIF", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            });
        }

        public override void EndGame()
        {
            OnUiThread(delegate
            {
                if (ended) return;
                ended = true;
                if (item != null)
                {
                    item.Click -= OpenTool;
                    parent.Items.Remove(item);
                    if (parent.Items.Count == 0) parent.Visibility = originalVisibility;
                    item = null;
                    parent = null;
                }
                if (viewer != null) viewer.Window.Close();
            });
        }
    }
}
