using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: AssemblyTitle("YTdwn")]
[assembly: AssemblyProduct("YTdwn")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace YTdwn
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            var app = new Application();
            app.DispatcherUnhandledException += (s, e) =>
            {
                MessageBox.Show(e.Exception.Message, "YTdwn", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            app.Run(new MainController().Window);
        }
    }

    /// <summary>Folder, format and quality choices, remembered between runs.</summary>
    class Settings
    {
        static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YTdwn", "settings.txt");

        public string Folder;
        public bool Mp3;
        public int Lines = 1080;
        public int Kbps = 192;

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq < 0) continue;
                        string key = line.Substring(0, eq), value = line.Substring(eq + 1);
                        int n;
                        if (key == "folder") s.Folder = value;
                        else if (key == "mp3") s.Mp3 = value == "1";
                        else if (key == "lines" && int.TryParse(value, out n)) s.Lines = n;
                        else if (key == "kbps" && int.TryParse(value, out n)) s.Kbps = n;
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (string.IsNullOrEmpty(s.Folder) || !Directory.Exists(s.Folder)) s.Folder = Shell.DownloadsFolder();
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[] {
                    "folder=" + Folder, "mp3=" + (Mp3 ? "1" : "0"), "lines=" + Lines, "kbps=" + Kbps });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    class MainController
    {
        public readonly Window Window;
        readonly TextBox url;
        readonly TextBlock urlHint, videoTitle, videoMeta, qualityHint, folder, stage, percent, message, footer;
        readonly Border urlBorder, messagePanel;
        readonly RadioButton mp4, mp3;
        readonly UniformGrid quality;
        readonly Button paste, changeFolder, download, cancel, openFile, showFile, update;
        readonly StackPanel progressPanel, doneActions;
        readonly ProgressBar bar;
        readonly ImageBrush thumb;

        readonly Settings settings = Settings.Load();
        readonly DispatcherTimer typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        VideoInfo video;
        string currentId;
        CancellationTokenSource lookup, running;
        bool busy, updating, closeWhenStopped;
        string savedFile;

        T Find<T>(string name) where T : class
        {
            var found = Window.FindName(name) as T;
            if (found == null) throw new InvalidOperationException("Missing control " + name);
            return found;
        }

        public MainController()
        {
            Assembly self = Assembly.GetExecutingAssembly();
            using (Stream s = self.GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(s);
            using (Stream s = self.GetManifestResourceStream("app.ico"))
                Window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            Theme.Follow(Window);

            url = Find<TextBox>("Url"); urlHint = Find<TextBlock>("UrlHint"); urlBorder = Find<Border>("UrlBorder");
            videoTitle = Find<TextBlock>("VideoTitle"); videoMeta = Find<TextBlock>("VideoMeta");
            qualityHint = Find<TextBlock>("QualityHint"); folder = Find<TextBlock>("Folder");
            stage = Find<TextBlock>("Stage"); percent = Find<TextBlock>("Percent");
            message = Find<TextBlock>("Message"); footer = Find<TextBlock>("Footer");
            messagePanel = Find<Border>("MessagePanel");
            mp4 = Find<RadioButton>("Mp4"); mp3 = Find<RadioButton>("Mp3"); quality = Find<UniformGrid>("Quality");
            paste = Find<Button>("Paste"); changeFolder = Find<Button>("ChangeFolder");
            download = Find<Button>("Download"); cancel = Find<Button>("Cancel");
            openFile = Find<Button>("OpenFile"); showFile = Find<Button>("ShowFile"); update = Find<Button>("Update");
            progressPanel = Find<StackPanel>("ProgressPanel"); doneActions = Find<StackPanel>("DoneActions");
            bar = Find<ProgressBar>("Bar"); thumb = Find<ImageBrush>("Thumb");

            (settings.Mp3 ? mp3 : mp4).IsChecked = true;
            ShowFolder();
            ShowQualities();
            Refresh();

            url.TextChanged += (s, e) =>
            {
                urlHint.Visibility = url.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
                typing.Stop();
                typing.Start();
            };
            url.GotKeyboardFocus += (s, e) => urlBorder.SetResourceReference(Border.BorderBrushProperty, "Accent");
            url.LostKeyboardFocus += (s, e) => urlBorder.SetResourceReference(Border.BorderBrushProperty, "Line");
            typing.Tick += async (s, e) => { typing.Stop(); await LinkChanged(); };
            paste.Click += (s, e) => PasteLink();
            RoutedEventHandler formatChanged = (s, e) =>
            {
                settings.Mp3 = mp3.IsChecked == true;
                settings.Save();
                ShowQualities();
            };
            mp4.Checked += formatChanged;
            mp3.Checked += formatChanged;
            changeFolder.Click += (s, e) => PickFolder();
            download.Click += async (s, e) => await StartDownload();
            cancel.Click += (s, e) => { if (running != null) { cancel.IsEnabled = false; running.Cancel(); } };
            openFile.Click += (s, e) => Shell.Open(savedFile);
            showFile.Click += (s, e) => Shell.ShowInFolder(savedFile);
            update.Click += async (s, e) => await UpdateDownloader();
            Window.SizeChanged += (s, e) => KeepOnScreen();
            Window.LocationChanged += (s, e) => LimitHeight();
            Window.Closing += OnClosing;
            Window.Loaded += (s, e) => { url.Focus(); Task.Run((Action)Engine.CleanLeftovers); };
        }

        // ---- staying on screen ------------------------------------------------------------

        void LimitHeight()
        {
            Rect area = Shell.WorkArea(Window);
            if (!area.IsEmpty && Math.Abs(Window.MaxHeight - area.Height) > 1) Window.MaxHeight = area.Height;
        }

        /// <summary>The window grows as qualities and messages appear; slide it up rather than off the screen.</summary>
        void KeepOnScreen()
        {
            LimitHeight();
            Rect area = Shell.WorkArea(Window);
            if (area.IsEmpty || Window.WindowState != WindowState.Normal) return;
            double over = Window.Top + Window.ActualHeight - area.Bottom;
            if (over > 0) Window.Top = Math.Max(area.Top, Window.Top - over);
        }

        // ---- the link ---------------------------------------------------------------------

        void PasteLink()
        {
            string text = "";
            try { text = Clipboard.GetText().Trim(); }
            catch (COMException) { } // another program is holding the clipboard
            if (text.Length == 0) { ShowMessage("There's no text on your clipboard. Copy the video's link first.", false); return; }
            url.Text = text;
            url.CaretIndex = text.Length;
        }

        async Task LinkChanged()
        {
            string text = url.Text.Trim();
            string id = Engine.ParseVideoId(text);
            if (id != null && id == currentId && (video != null || lookup != null)) return;

            if (lookup != null) { lookup.Cancel(); lookup = null; }
            currentId = id;
            video = null;
            thumb.ImageSource = null;
            HideMessage();
            if (id == null)
            {
                videoTitle.Text = "No video yet";
                videoMeta.Text = "Its title and available qualities will show up here.";
                if (text.Length > 0) ShowMessage(Engine.ExplainBadLink(text), true);
                ShowQualities();
                Refresh();
                return;
            }

            var mine = lookup = new CancellationTokenSource();
            videoTitle.Text = "Looking up the video…";
            videoMeta.Text = "This takes a few seconds.";
            ShowQualities();
            Refresh();
            LoadThumbnail(id);
            try
            {
                VideoInfo found = await Engine.Lookup(id, mine.Token);
                if (mine != lookup) return;
                video = found;
                videoTitle.Text = Engine.KeepWords(found.Title);
                videoMeta.Text = Engine.KeepWords(found.Channel) + (found.Seconds > 0 ? "  ·  " + Engine.FormatTime(found.Seconds) : "");
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                if (mine != lookup) return;
                currentId = null; // so pasting the same link tries again
                videoTitle.Text = "Couldn't load this video";
                videoMeta.Text = "Paste the link again to retry.";
                ShowMessage(FriendlyError(e), true);
            }
            lookup = null;
            ShowQualities();
            Refresh();
        }

        async void LoadThumbnail(string id)
        {
            try
            {
                byte[] data;
                using (var web = new WebClient())
                    data = await web.DownloadDataTaskAsync("https://i.ytimg.com/vi/" + id + "/mqdefault.jpg");
                if (id != currentId) return;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(data);
                image.EndInit();
                thumb.ImageSource = image;
            }
            catch (WebException) { }          // the picture is optional
            catch (NotSupportedException) { }
        }

        // ---- quality ------------------------------------------------------------------------

        void ShowQualities()
        {
            quality.Children.Clear();
            if (settings.Mp3)
            {
                foreach (int kbps in new[] { 320, 256, 192, 128 })
                {
                    int k = kbps;
                    string size = video != null && video.Seconds > 0
                        ? "about " + Engine.FormatSize(video.Seconds * k * 1000 / 8) : "kbps";
                    AddTile(k + (video != null ? " kbps" : ""), size, k == settings.Kbps, true, () => { settings.Kbps = k; settings.Save(); });
                }
                qualityHint.Text = "YouTube's own sound is usually around 130 kbps, so going above 192 makes a bigger file, not a better one.";
                return;
            }

            if (video == null)
            {
                foreach (int lines in new[] { 2160, 1440, 1080, 720 })
                    AddTile(lines + "p", "–", false, false, null);
                qualityHint.Text = "Paste a link to see which qualities this video has.";
                return;
            }
            // Keep the last choice; if this video doesn't go that high, take its best.
            VideoQuality chosen = video.Qualities.FirstOrDefault(q => q.Lines <= settings.Lines) ?? video.Qualities.Last();
            foreach (VideoQuality q in video.Qualities)
            {
                VideoQuality item = q;
                string name = q.Lines + "p" + (q.Fps > 31 ? Math.Round(q.Fps).ToString() : "") + (q.Lines == 2160 ? " 4K" : "");
                AddTile(name, q.Bytes > 0 ? Engine.FormatSize(q.Bytes) : "size unknown", q == chosen, true, () =>
                {
                    settings.Lines = item.Lines;
                    settings.Save();
                    HintFor(item);
                });
            }
            HintFor(chosen);
        }

        void HintFor(VideoQuality q)
        {
            qualityHint.Text = q.Lines > 1080
                ? "Files above 1080p may not play on older computers, phones and TVs."
                : "Plays on practically any computer, phone or TV.";
        }

        void AddTile(string name, string detail, bool selected, bool enabled, Action choose)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
            var small = new TextBlock { Text = detail, FontSize = 13 };
            small.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            text.Children.Add(small);
            var tile = new RadioButton
            {
                Style = (Style)Window.FindResource("Tile"),
                GroupName = "quality",
                Margin = new Thickness(4),
                Content = text,
                IsChecked = selected,
                IsEnabled = enabled
            };
            tile.Tag = choose;
            AutomationProperties.SetName(tile, name + ", " + detail);
            if (choose != null) tile.Checked += (s, e) => choose();
            quality.Children.Add(tile);
        }

        VideoQuality ChosenQuality()
        {
            for (int i = 0; i < quality.Children.Count; i++)
                if (((RadioButton)quality.Children[i]).IsChecked == true) return video.Qualities[i];
            return video.Qualities[0];
        }

        // ---- folder ---------------------------------------------------------------------------

        void PickFolder()
        {
            string picked = Shell.PickFolder(new WindowInteropHelper(Window).Handle, settings.Folder);
            if (picked == null) return;
            settings.Folder = picked;
            settings.Save();
            ShowFolder();
        }

        void ShowFolder()
        {
            folder.Text = settings.Folder;
            folder.ToolTip = settings.Folder;
        }

        // ---- download ---------------------------------------------------------------------------

        async Task StartDownload()
        {
            if (busy || updating || video == null) return;
            VideoInfo what = video;
            bool asMp3 = settings.Mp3;
            VideoQuality q = asMp3 ? null : ChosenQuality();
            busy = true;
            running = new CancellationTokenSource();
            cancel.IsEnabled = true;
            HideMessage();
            ShowProgress(new ProgressInfo { Stage = "Starting", Percent = -1 });
            Refresh();
            var ui = new Progress<ProgressInfo>(p => { if (busy) ShowProgress(p); });
            try
            {
                savedFile = await Engine.Download(what, asMp3, q, settings.Kbps, settings.Folder,
                    p => ((IProgress<ProgressInfo>)ui).Report(p), running.Token);
                ShowMessage("Saved " + Path.GetFileName(savedFile), false);
                doneActions.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) { ShowMessage("Download canceled.", false); }
            catch (Exception e) { ShowMessage(FriendlyError(e), true); }
            busy = false;
            running = null;
            if (closeWhenStopped) { Window.Close(); return; }
            Refresh();
        }

        void ShowProgress(ProgressInfo p)
        {
            stage.Text = p.Stage + (p.Detail != null ? "  ·  " + p.Detail : "");
            bar.IsIndeterminate = p.Percent < 0;
            if (p.Percent >= 0) bar.Value = p.Percent;
            percent.Text = p.Percent >= 0 ? Math.Floor(p.Percent) + "%" : "";
        }

        // ---- updating -----------------------------------------------------------------------------

        async Task UpdateDownloader()
        {
            if (busy || updating) return;
            updating = true;
            footer.Text = "Checking for a newer downloader…";
            Refresh();
            try { footer.Text = await Engine.UpdateDownloader(); }
            catch (Exception e) { footer.Text = FriendlyError(e); }
            updating = false;
            Refresh();
        }

        // ---- shared ---------------------------------------------------------------------------------

        static string FriendlyError(Exception e)
        {
            if (e is UserError) return e.Message;
            if (e is Win32Exception) return "Part of the app is missing or was blocked, possibly by antivirus. Reinstall YTdwn.";
            return "Something went wrong: " + e.Message;
        }

        void Refresh()
        {
            url.IsEnabled = paste.IsEnabled = mp4.IsEnabled = mp3.IsEnabled = changeFolder.IsEnabled = !busy;
            foreach (RadioButton r in quality.Children) r.IsEnabled = !busy && r.Tag != null;
            download.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            progressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            download.IsEnabled = video != null && !updating;
            update.IsEnabled = !busy && !updating && lookup == null;
        }

        void ShowMessage(string text, bool error)
        {
            message.Text = Engine.KeepWords(text);
            message.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "Ink");
            doneActions.Visibility = Visibility.Collapsed;
            messagePanel.Visibility = Visibility.Visible;
        }

        void HideMessage() { messagePanel.Visibility = Visibility.Collapsed; }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (busy)
            {
                var answer = MessageBox.Show(Window, "A download is still running. Stop it and close YTdwn?",
                    "YTdwn", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
                if (busy)
                {
                    // Stay open just long enough for the download to stop and remove its temporary files.
                    e.Cancel = true;
                    closeWhenStopped = true;
                    cancel.IsEnabled = false;
                    ShowProgress(new ProgressInfo { Stage = "Stopping", Percent = -1 });
                    running.Cancel();
                    return;
                }
            }
            if (lookup != null) lookup.Cancel();
        }
    }

    static class Shell
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Box { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public Box Monitor, Work; public uint Flags; }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        /// <summary>The usable part of the monitor the window is on, in WPF units.</summary>
        public static Rect WorkArea(Window window)
        {
            var source = PresentationSource.FromVisual(window) as HwndSource;
            if (source == null || source.CompositionTarget == null) return Rect.Empty;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(source.Handle, 2), ref info)) return Rect.Empty;
            Matrix m = source.CompositionTarget.TransformFromDevice;
            return new Rect(m.Transform(new Point(info.Work.Left, info.Work.Top)),
                            m.Transform(new Point(info.Work.Right, info.Work.Bottom)));
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr context,
            [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        public static string DownloadsFolder()
        {
            IntPtr p;
            string path = null;
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
                path = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return path != null && Directory.Exists(path) ? path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        public static void Open(string file)
        {
            if (!File.Exists(file)) { MessageBox.Show("That file has been moved or deleted.", "YTdwn"); return; }
            try { Process.Start(file); }
            catch (Win32Exception) { ShowInFolder(file); } // no player set up for this type
        }

        public static void ShowInFolder(string file)
        {
            Process.Start("explorer.exe", File.Exists(file) ? "/select,\"" + file + "\"" : "\"" + Path.GetDirectoryName(file) + "\"");
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr bc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr v);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr types);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        public static string PickFolder(IntPtr owner, string start)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            uint options;
            dialog.GetOptions(out options);
            dialog.SetOptions(options | 0x20 | 0x40); // pick folders, real file-system folders only
            dialog.SetTitle("Choose where to save downloads");
            try
            {
                IShellItem from;
                SHCreateItemFromParsingName(start, IntPtr.Zero, typeof(IShellItem).GUID, out from);
                dialog.SetFolder(from);
            }
            catch (COMException) { }
            catch (IOException) { }
            if (dialog.Show(owner) != 0) return null;
            IShellItem chosen;
            dialog.GetResult(out chosen);
            string path;
            chosen.GetDisplayName(0x80058000, out path);
            return path;
        }
    }
}
