using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YTdwn
{
    public class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    public class VideoQuality
    {
        public int Lines;          // the "1080" in 1080p, as YouTube labels it
        public int ShortSide;      // real pixel count of the shorter side
        public double Fps;
        public string Selector;    // exact yt-dlp format ids
        public double Bytes;
    }

    public class VideoInfo
    {
        public string Id;
        public string Title;
        public string Channel;
        public double Seconds;
        public List<VideoQuality> Qualities = new List<VideoQuality>();
    }

    public class ProgressInfo
    {
        public string Stage;
        public double Percent;     // negative while the length of the step is unknown
        public string Detail;
    }

    /// <summary>Runs a console tool so that it, and everything it starts, dies with this app.</summary>
    static class Tool
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);
        [DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")]
        static extern bool TerminateJobObject(IntPtr job, uint exitCode);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            string s = Regex.Replace(arg, @"(\\*)""", "$1$1\\\"");
            s = Regex.Replace(s, @"(\\+)$", "$1$1");
            return "\"" + s + "\"";
        }

        public static Task<int> Run(string exe, IEnumerable<string> args, Action<string> output,
                                    Action<string> error, CancellationToken cancel, bool killWithApp)
        {
            return Task.Run(() =>
            {
                cancel.ThrowIfCancellationRequested();
                var start = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                start.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

                IntPtr job = IntPtr.Zero;
                if (killWithApp)
                {
                    job = CreateJobObject(IntPtr.Zero, null);
                    var limits = new ExtendedLimits();
                    limits.Basic.LimitFlags = 0x2000; // kill on job close
                    SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(ExtendedLimits)));
                }
                try
                {
                    using (var p = new Process { StartInfo = start })
                    {
                        p.OutputDataReceived += (s, e) => { if (e.Data != null) output(e.Data); };
                        p.ErrorDataReceived += (s, e) => { if (e.Data != null) error(e.Data); };
                        p.Start();
                        if (job != IntPtr.Zero) AssignProcessToJobObject(job, p.Handle);
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        using (cancel.Register(() => { if (job != IntPtr.Zero) TerminateJobObject(job, 1); }))
                            p.WaitForExit();
                        cancel.ThrowIfCancellationRequested();
                        return p.ExitCode;
                    }
                }
                finally
                {
                    if (job != IntPtr.Zero) CloseHandle(job);
                }
            });
        }
    }

    public static class Engine
    {
        static readonly string Tools = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools");
        static readonly string YtDlp = Path.Combine(Tools, "yt-dlp.exe");
        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "YTdwn");

        static List<string> CommonArgs()
        {
            return new List<string> {
                "--ignore-config", "--no-playlist", "--encoding", "utf-8", "--color", "never",
                "--js-runtimes", "deno:" + Path.Combine(Tools, "deno.exe"),
                "--ffmpeg-location", Tools
            };
        }

        // ---- links -------------------------------------------------------------------------

        /// <summary>Pulls the 11-character video id out of any usual YouTube link, or returns null.</summary>
        public static string ParseVideoId(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return null;
            if (!Regex.IsMatch(text, "^https?://", RegexOptions.IgnoreCase)) text = "https://" + text;
            Uri u;
            if (!Uri.TryCreate(text, UriKind.Absolute, out u)) return null;
            string host = u.Host.ToLowerInvariant();
            string id = null;
            if (host == "youtu.be" || host == "www.youtu.be")
                id = u.AbsolutePath.Trim('/').Split('/')[0];
            else if (IsYouTube(host))
            {
                Match m = Regex.Match(u.AbsolutePath, "^/(?:shorts|live|embed|v)/([^/]+)", RegexOptions.IgnoreCase);
                if (m.Success) id = m.Groups[1].Value;
                else
                {
                    m = Regex.Match(u.Query, "[?&]v=([^&]+)");
                    if (m.Success) id = m.Groups[1].Value;
                }
            }
            return id != null && Regex.IsMatch(id, "^[A-Za-z0-9_-]{11}$") ? id : null;
        }

        static bool IsYouTube(string host)
        {
            return host == "youtube.com" || host.EndsWith(".youtube.com")
                || host == "youtube-nocookie.com" || host.EndsWith(".youtube-nocookie.com");
        }

        public static string ExplainBadLink(string text)
        {
            if (Regex.IsMatch(text, @"youtube\.com/.*[?&]list=", RegexOptions.IgnoreCase))
                return "That link is for a whole playlist. Open one video from it and paste that link.";
            if (Regex.IsMatch(text, @"youtube\.com/(@|channel/|c/|user/)", RegexOptions.IgnoreCase))
                return "That link is for a channel. Open one of its videos and paste that link.";
            return "That doesn't look like a YouTube video link. It should look like youtube.com/watch?v=… or youtu.be/…";
        }

        // ---- looking a video up --------------------------------------------------------------

        public static async Task<VideoInfo> Lookup(string id, CancellationToken cancel)
        {
            var args = CommonArgs();
            args.AddRange(new[] { "-J", "--no-warnings", "https://www.youtube.com/watch?v=" + id });
            var json = new StringBuilder();
            var errors = new List<string>();
            int code = await Tool.Run(YtDlp, args, l => json.AppendLine(l), l => { lock (errors) errors.Add(l); }, cancel, true);
            if (code != 0) throw new UserError(Explain(errors));
            return ParseInfo(id, json.ToString());
        }

        static string Str(IDictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }

        static double Num(IDictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null || v is string || v is bool) return 0;
            return Convert.ToDouble(v, CultureInfo.InvariantCulture);
        }

        static double Size(IDictionary<string, object> f)
        {
            double s = Num(f, "filesize");
            return s > 0 ? s : Num(f, "filesize_approx");
        }

        static VideoInfo ParseInfo(string id, string json)
        {
            var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 }
                .DeserializeObject(json) as IDictionary<string, object>;
            if (root == null) throw new UserError("YouTube sent back something unexpected. Try again in a moment.");

            string live = Str(root, "live_status");
            if (live == "is_live") throw new UserError("This is a live stream that's still running. You can download it once it has ended.");
            if (live == "is_upcoming") throw new UserError("This video hasn't premiered yet.");

            var info = new VideoInfo
            {
                Id = id,
                Title = Compose(Str(root, "title")),
                Channel = Compose(Str(root, "channel")),
                Seconds = Num(root, "duration")
            };

            object raw;
            root.TryGetValue("formats", out raw);
            var formats = ((raw as IEnumerable) ?? new object[0]).OfType<IDictionary<string, object>>()
                .Where(f => Str(f, "has_drm") != "True").ToList();

            // Stereo AAC goes into an MP4 without re-encoding and plays everywhere.
            var audio = formats
                .Where(f => Str(f, "vcodec") == "none" && Str(f, "acodec").StartsWith("mp4a")
                         && Str(f, "protocol") == "https" && Num(f, "audio_channels") <= 2)
                .OrderByDescending(f => Num(f, "language_preference"))
                .ThenBy(f => Str(f, "format_id").Contains("drc") ? 1 : 0)
                .ThenByDescending(f => Num(f, "abr"))
                .FirstOrDefault();

            var video = formats.Where(f => Str(f, "vcodec") != "none" && Str(f, "vcodec") != "" && Str(f, "vcodec") != "images"
                                        && Num(f, "width") > 0 && Num(f, "height") > 0).ToList();
            var direct = video.Where(f => Str(f, "protocol") == "https").ToList();
            if (direct.Count > 0) video = direct;

            foreach (var group in video.GroupBy(Lines).OrderByDescending(g => g.Key))
            {
                var best = group
                    .OrderBy(f => { string r = Str(f, "dynamic_range"); return r == "" || r == "SDR" ? 0 : 1; })
                    .ThenBy(f => CodecRank(Str(f, "vcodec"), group.Key))
                    .ThenByDescending(f => Num(f, "fps"))
                    .ThenByDescending(f => Num(f, "tbr"))
                    .First();
                bool hasSound = Str(best, "acodec") != "none" && Str(best, "acodec") != "";
                if (!hasSound && audio == null)
                {
                    // Let yt-dlp pick the sound track.
                    info.Qualities.Add(MakeQuality(best, group.Key, Str(best, "format_id") + "+ba", Size(best)));
                    continue;
                }
                info.Qualities.Add(MakeQuality(best, group.Key,
                    Str(best, "format_id") + (hasSound ? "" : "+" + Str(audio, "format_id")),
                    Size(best) == 0 ? 0 : Size(best) + (hasSound ? 0 : Size(audio))));
            }
            if (info.Qualities.Count == 0) throw new UserError("YouTube isn't offering any downloadable versions of this video.");
            return info;
        }

        static VideoQuality MakeQuality(IDictionary<string, object> f, int lines, string selector, double bytes)
        {
            return new VideoQuality
            {
                Lines = lines,
                ShortSide = (int)Math.Min(Num(f, "width"), Num(f, "height")),
                Fps = Num(f, "fps"),
                Selector = selector,
                Bytes = bytes
            };
        }

        static int Lines(IDictionary<string, object> f)
        {
            Match m = Regex.Match(Str(f, "format_note"), @"^(\d{3,4})p");
            return m.Success ? int.Parse(m.Groups[1].Value) : (int)Math.Min(Num(f, "width"), Num(f, "height"));
        }

        // H.264 plays on everything, but YouTube only makes it up to 1080p.
        static int CodecRank(string codec, int lines)
        {
            if (codec.StartsWith("avc1")) return lines <= 1080 ? 0 : 1;
            if (codec.StartsWith("av01")) return lines <= 1080 ? 1 : 0;
            return 2;
        }

        // ---- downloading ----------------------------------------------------------------------

        public static async Task<string> Download(VideoInfo video, bool mp3, VideoQuality quality, int kbps,
            string folder, Action<ProgressInfo> report, CancellationToken cancel)
        {
            if (!Directory.Exists(folder)) throw new UserError("The save folder no longer exists. Choose another one.");
            string work = Path.Combine(TempRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                var args = CommonArgs();
                if (mp3)
                    args.AddRange(new[] {
                        "-f", "ba/b", "-S", "lang,channels:2",
                        "-x", "--audio-format", "mp3", "--audio-quality", kbps + "K",
                        "--embed-thumbnail", "--convert-thumbnails", "jpg" });
                else
                    args.AddRange(new[] {
                        // Exact versions first; the rest covers YouTube changing its list in between.
                        "-f", quality.Selector + "/bv*+ba/b",
                        "-S", "lang,res:" + quality.ShortSide + ",hdr:SDR,vcodec:h264,fps,proto,channels:2,acodec:aac",
                        "--merge-output-format", "mp4", "--remux-video", "mp4" });
                args.AddRange(new[] {
                    // U joins Korean letters that were stored in separate parts.
                    "--parse-metadata", "%(title)U:%(meta_title)s",
                    "--parse-metadata", "%(artist,creator,uploader)U:%(meta_artist)s",
                    "--embed-metadata", "--newline", "--progress",
                    "--progress-template", "download:@@D|%(info.vcodec)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s",
                    "--progress-template", "postprocess:@@P",
                    "-P", work, "-o", "media.%(ext)s",
                    "https://www.youtube.com/watch?v=" + video.Id });

                var errors = new List<string>();
                double shown = 0;
                Action<string> onLine = line =>
                {
                    if (line.StartsWith("@@D|"))
                    {
                        ProgressInfo p = ParseProgress(line, mp3);
                        if (p == null) return;
                        shown = p.Percent = Math.Max(shown, p.Percent);
                        report(p);
                    }
                    else if (line.StartsWith("@@P"))
                        report(new ProgressInfo { Stage = mp3 ? "Converting to MP3" : "Putting the file together", Percent = -1 });
                };
                report(new ProgressInfo { Stage = "Starting", Percent = -1 });
                int code = await Tool.Run(YtDlp, args, onLine, l => { onLine(l); lock (errors) errors.Add(l); }, cancel, true);
                if (code != 0) throw new UserError(Explain(errors));

                string ext = mp3 ? ".mp3" : ".mp4";
                string made = Path.Combine(work, "media" + ext);
                if (!File.Exists(made)) throw new UserError("The download finished but no " + ext.Substring(1).ToUpper() + " file was created. Try another quality.");
                if (mp3) RemoveOldTag(made);
                report(new ProgressInfo { Stage = "Saving", Percent = -1 });
                string suffix = mp3 ? kbps + " kbps" : quality.Lines + "p";
                return await Task.Run(() => MoveToFolder(made, folder, CleanName(video.Title), suffix, ext));
            }
            finally
            {
                TryDelete(work);
            }
        }

        static ProgressInfo ParseProgress(string line, bool mp3)
        {
            string[] f = line.Split('|');
            if (f.Length < 7) return null;
            double done = Parse(f[2]), total = Parse(f[3]), speed = Parse(f[5]), eta = Parse(f[6]);
            if (total <= 0) total = Parse(f[4]);
            double part = total > 0 ? Math.Min(1, done / total) : 0;
            bool isVideo = f[1] != "none" && f[1] != "NA";
            var p = new ProgressInfo { Stage = isVideo ? "Downloading video" : "Downloading sound" };
            p.Percent = mp3 ? part * 95 : isVideo ? part * 90 : 90 + part * 8;
            if (speed > 0) p.Detail = FormatSize(speed) + "/s" + (eta > 0 ? ", " + FormatTime(eta) + " left" : "");
            return p;
        }

        static double Parse(string s)
        {
            double d;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        static string MoveToFolder(string made, string folder, string name, string suffix, string ext)
        {
            try
            {
                for (int n = 1; ; n++)
                {
                    string target = Path.Combine(folder, name + " (" + suffix + ")" + (n > 1 ? " " + n : "") + ext);
                    if (File.Exists(target)) continue;
                    File.Move(made, target);
                    return target;
                }
            }
            catch (UnauthorizedAccessException)
            {
                throw new UserError("Windows won't let the app save in that folder. Choose another one.");
            }
            catch (IOException e)
            {
                throw new UserError("Couldn't save the file: " + e.Message);
            }
        }

        /// <summary>
        /// Drops the ID3v1 tag from the end of an MP3. It has no way to say which alphabet it uses, so
        /// programs that read it garble Korean. The main ID3v2 tag holds the same details correctly.
        /// </summary>
        static void RemoveOldTag(string file)
        {
            using (var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite))
            {
                if (f.Length < 128) return;
                var mark = new byte[3];
                f.Seek(-128, SeekOrigin.End);
                if (f.Read(mark, 0, 3) == 3 && mark[0] == 'T' && mark[1] == 'A' && mark[2] == 'G') f.SetLength(f.Length - 128);
            }
        }

        /// <summary>Joins Korean letters stored in separate parts, as Macs do, into whole syllables.</summary>
        static string Compose(string s)
        {
            try { return s.Normalize(NormalizationForm.FormC); }
            catch (ArgumentException) { return s; } // broken Unicode in the title
        }

        /// <summary>For text on screen: lets a line wrap between Korean words but not inside one.</summary>
        public static string KeepWords(string s)
        {
            return Regex.Replace(s, "(?<=[\uAC00-\uD7A3])(?=[\uAC00-\uD7A3])", "\u2060");
        }

        public static string CleanName(string title)
        {
            var sb = new StringBuilder();
            foreach (char c in Compose(title))
                sb.Append(c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0 ? ' ' : c);
            string s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim(' ', '.');
            if (s.Length > 120)
            {
                int cut = char.IsHighSurrogate(s[119]) ? 119 : 120;
                s = s.Substring(0, cut).Trim(' ', '.');
            }
            return s.Length == 0 ? "YouTube video" : s;
        }

        static void TryDelete(string dir)
        {
            for (int i = 0; i < 5; i++)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return; }
                catch (IOException) { Thread.Sleep(150); }
                catch (UnauthorizedAccessException) { Thread.Sleep(150); }
            }
        }

        /// <summary>Clears half-finished files left behind if the app was ever killed.</summary>
        public static void CleanLeftovers()
        {
            try
            {
                if (!Directory.Exists(TempRoot)) return;
                foreach (string d in Directory.GetDirectories(TempRoot))
                    if (Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) TryDelete(d);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---- updating ---------------------------------------------------------------------------

        public static async Task<string> UpdateDownloader()
        {
            var lines = new List<string>();
            Action<string> add = l => { lock (lines) lines.Add(l); };
            int code = await Tool.Run(YtDlp, new[] { "--ignore-config", "--color", "never", "-U" }, add, add, CancellationToken.None, false);
            string all = string.Join("\n", lines);
            if (code != 0) throw new UserError("The update didn't work. Check your internet connection and try again.");
            if (all.Contains("is up to date")) return "The downloader is already up to date.";
            return "Downloader updated.";
        }

        // ---- wording ------------------------------------------------------------------------------

        static string Explain(List<string> errors)
        {
            string e;
            lock (errors) e = errors.LastOrDefault(l => l.StartsWith("ERROR:")) ?? errors.LastOrDefault() ?? "";
            string low = e.ToLowerInvariant();
            if (low.Contains("not a bot")) return "YouTube is asking for proof that you're not a bot. Wait a while and try again.";
            if (low.Contains("private video")) return "This video is private.";
            if (low.Contains("confirm your age") || low.Contains("age-restricted")) return "This video is age-restricted, so it can't be downloaded without a YouTube sign-in.";
            if (low.Contains("members-only") || low.Contains("join this channel")) return "This video is only for members of the channel.";
            if (low.Contains("available in your country") || low.Contains("from your location")) return "This video isn't available in your country.";
            if (low.Contains("video unavailable") || low.Contains("video is unavailable") || low.Contains("has been removed") || low.Contains("is not available")) return "This video isn't available. It may have been removed.";
            if (low.Contains("getaddrinfo") || low.Contains("failed to resolve") || low.Contains("timed out") || low.Contains("connection"))
                return "Couldn't reach YouTube. Check your internet connection and try again.";
            if (low.Contains("no space left")) return "Your disk is full. Free up some space and try again.";
            string detail = Regex.Replace(e, @"^ERROR:\s*(\[[^\]]+\]\s*)?([A-Za-z0-9_-]{11}:\s*)?", "");
            detail = Regex.Replace(detail, @";?\s*please report this issue.*$", "", RegexOptions.IgnoreCase);
            if (detail.Length > 200) detail = detail.Substring(0, 200) + "…";
            return "That didn't work. Click Update downloader below, then try again." + (detail.Length > 0 ? "\nDetails: " + detail : "");
        }

        public static string FormatSize(double bytes)
        {
            if (bytes >= 1e9) return (bytes / 1e9).ToString("0.0") + " GB";
            if (bytes >= 10e6) return (bytes / 1e6).ToString("0") + " MB";
            if (bytes >= 1e6) return (bytes / 1e6).ToString("0.0") + " MB";
            return Math.Max(1, bytes / 1e3).ToString("0") + " KB";
        }

        public static string FormatTime(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Round(seconds));
            return t.TotalHours >= 1
                ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                : string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
        }
    }
}
