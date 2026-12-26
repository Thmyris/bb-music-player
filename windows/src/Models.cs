using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace BBMusicPlayer
{
    public enum PlaybackOrder
    {
        Default = 0,
        RepeatPlaylist = 1,
        RepeatTrack = 2,
        Random = 3,
        ShuffleTracks = 4,
        ShuffleAlbums = 5,
    }

    public enum ReplayGainMode
    {
        Off = 0,
        Track = 1,
        Album = 2,
        Auto = 3,
    }

    public sealed class ReplayGainInfo
    {
        public float? TrackGainDb { get; set; }
        public float? TrackPeak { get; set; }
        public float? AlbumGainDb { get; set; }
        public float? AlbumPeak { get; set; }
        public string Source { get; set; }

        public bool HasAnyGain
        {
            get { return TrackGainDb.HasValue || AlbumGainDb.HasValue; }
        }

        public ReplayGainInfo Clone()
        {
            return new ReplayGainInfo
            {
                TrackGainDb = TrackGainDb,
                TrackPeak = TrackPeak,
                AlbumGainDb = AlbumGainDb,
                AlbumPeak = AlbumPeak,
                Source = Source,
            };
        }
    }

    public sealed class ReplayGainSettings
    {
        public ReplayGainMode Mode { get; set; }
        public float PreampWithRgDb { get; set; }
        public float PreampWithoutRgDb { get; set; }
        public bool PreventClipping { get; set; }
        public bool ScanAlbumGain { get; set; }

        public ReplayGainSettings()
        {
            Mode = ReplayGainMode.Track;
            PreampWithRgDb = 0f;
            PreampWithoutRgDb = 0f;
            PreventClipping = true;
            ScanAlbumGain = false;
        }
    }

    public sealed class Track
    {
        public string Id { get; set; }
        public string FilePath { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Album { get; set; }
        public string Date { get; set; }
        public string Genre { get; set; }
        public string Codec { get; set; }
        public int BitrateKbps { get; set; }
        public int SampleRate { get; set; }
        public int Channels { get; set; }
        public long DurationMs { get; set; }
        public long FileSize { get; set; }
        public long LastWriteTicks { get; set; }
        public ReplayGainInfo ReplayGain { get; set; }

        public Track()
        {
            Id = "";
            FilePath = "";
            Title = "";
            Artist = "";
            Album = "";
            Date = "";
            Genre = "";
            Codec = "";
        }

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Title)) return Title;
                return Path.GetFileNameWithoutExtension(FilePath ?? "") ?? "";
            }
        }

        public string DisplayArtistAlbum
        {
            get
            {
                string a = string.IsNullOrWhiteSpace(Artist) ? "?" : Artist.Trim();
                string b = string.IsNullOrWhiteSpace(Album) ? "?" : Album.Trim();
                return a + " - " + b;
            }
        }
    }

    public sealed class Playlist
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<Track> Tracks { get; set; }

        public Playlist()
        {
            Id = "";
            Name = "New Playlist";
            Tracks = new List<Track>();
        }
    }

    public enum UiLayout
    {
        FoobarDense = 0,
        ModernSidebar = 1,
    }

    public sealed class TrackDelaySettings
    {
        public bool Enabled { get; set; }
        public int DelaySeconds { get; set; }
        public bool RandomEnabled { get; set; }
        public int RandomMinSeconds { get; set; }
        public int RandomMaxSeconds { get; set; }

        public TrackDelaySettings()
        {
            Enabled = false;
            DelaySeconds = 180;
            RandomEnabled = false;
            RandomMinSeconds = 60;
            RandomMaxSeconds = 180;
        }

        public static int ClampSeconds(int value)
        {
            if (value < 0) return 0;
            if (value > 3600) return 3600;
            return value;
        }

        public void Normalize()
        {
            DelaySeconds = ClampSeconds(DelaySeconds);
            RandomMinSeconds = ClampSeconds(RandomMinSeconds);
            RandomMaxSeconds = ClampSeconds(RandomMaxSeconds);
            if (RandomMinSeconds > RandomMaxSeconds)
            {
                int tmp = RandomMinSeconds;
                RandomMinSeconds = RandomMaxSeconds;
                RandomMaxSeconds = tmp;
            }
        }

        public int PickDelaySeconds(Random rng)
        {
            Normalize();
            if (!Enabled) return 0;
            if (!RandomEnabled) return DelaySeconds;
            if (RandomMaxSeconds <= RandomMinSeconds) return RandomMinSeconds;
            return (rng ?? new Random()).Next(RandomMinSeconds, RandomMaxSeconds + 1);
        }

        public static string FormatSeconds(int s)
        {
            s = Math.Max(0, s);
            if (s < 60) return s + "s";
            int m = s / 60;
            int rest = s % 60;
            return rest > 0 ? (m + "m " + rest + "s") : (m + "m");
        }

        public static string FormatCountdown(double remainingSec)
        {
            int s = Math.Max(0, (int)Math.Ceiling(remainingSec));
            int h = s / 3600;
            int m = (s % 3600) / 60;
            int sec = s % 60;
            if (h > 0) return string.Format("{0}:{1:D2}:{2:D2}", h, m, sec);
            return string.Format("{0}:{1:D2}", m, sec);
        }

        public string Summary()
        {
            if (!Enabled) return "Off";
            if (RandomEnabled) return "Random " + FormatSeconds(RandomMinSeconds) + " \u2013 " + FormatSeconds(RandomMaxSeconds);
            return FormatSeconds(DelaySeconds) + " between tracks";
        }

        public string ShortLabel()
        {
            if (!Enabled) return "Delay: Off";
            if (RandomEnabled) return "Delay: " + FormatSeconds(RandomMinSeconds) + "\u2013" + FormatSeconds(RandomMaxSeconds);
            return "Delay: " + FormatSeconds(DelaySeconds);
        }
    }

    public sealed class HotkeyBinding
    {
        public string ActionId { get; set; }
        public bool Ctrl { get; set; }
        public bool Alt { get; set; }
        public bool Shift { get; set; }
        public bool Win { get; set; }
        public int KeyCode { get; set; }
        public string MouseButton { get; set; } // "", "XButton1", "XButton2", "Middle", "WheelUp", "WheelDown"
        public bool Suppress { get; set; }

        public HotkeyBinding()
        {
            ActionId = "";
            MouseButton = "";
            Suppress = true;
        }

        public bool IsBound
        {
            get { return KeyCode != 0 || !string.IsNullOrEmpty(MouseButton); }
        }

        public HotkeyBinding Clone()
        {
            return new HotkeyBinding
            {
                ActionId = ActionId,
                Ctrl = Ctrl,
                Alt = Alt,
                Shift = Shift,
                Win = Win,
                KeyCode = KeyCode,
                MouseButton = MouseButton ?? "",
                Suppress = Suppress,
            };
        }

        public string DisplayText()
        {
            if (!IsBound) return "Not set";
            var parts = new List<string>();
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Win) parts.Add("Win");
            if (!string.IsNullOrEmpty(MouseButton))
            {
                switch (MouseButton)
                {
                    case "XButton1": parts.Add("Mouse4 (Back)"); break;
                    case "XButton2": parts.Add("Mouse5 (Forward)"); break;
                    case "Middle": parts.Add("Middle Click"); break;
                    case "WheelUp": parts.Add("Wheel Up"); break;
                    case "WheelDown": parts.Add("Wheel Down"); break;
                    default: parts.Add(MouseButton); break;
                }
            }
            else if (KeyCode != 0)
            {
                var k = (System.Windows.Forms.Keys)KeyCode;
                switch (k)
                {
                    case System.Windows.Forms.Keys.MediaPlayPause: parts.Add("Media Play/Pause"); break;
                    case System.Windows.Forms.Keys.MediaStop: parts.Add("Media Stop"); break;
                    case System.Windows.Forms.Keys.MediaPreviousTrack: parts.Add("Media Prev"); break;
                    case System.Windows.Forms.Keys.MediaNextTrack: parts.Add("Media Next"); break;
                    case System.Windows.Forms.Keys.VolumeUp: parts.Add("Volume Up"); break;
                    case System.Windows.Forms.Keys.VolumeDown: parts.Add("Volume Down"); break;
                    case System.Windows.Forms.Keys.VolumeMute: parts.Add("Volume Mute"); break;
                    case System.Windows.Forms.Keys.Oemtilde: parts.Add("~"); break;
                    case System.Windows.Forms.Keys.OemMinus: parts.Add("-"); break;
                    case System.Windows.Forms.Keys.Oemplus: parts.Add("+"); break;
                    default: parts.Add(k.ToString()); break;
                }
            }
            return string.Join(" + ", parts);
        }
    }

    public sealed class AppSettings
    {
        public float Volume { get; set; }
        public PlaybackOrder Order { get; set; }
        public ReplayGainSettings ReplayGain { get; set; }
        public List<string> LibraryFolders { get; set; }
        public string MusicFolderPath { get; set; }
        public int ActivePlaylistIndex { get; set; }
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }
        public int SplitterTopDistance { get; set; }
        public int SplitterMidDistance { get; set; }
        public bool CheckUpdatesAuto { get; set; }
        public long LastUpdateCheckUnix { get; set; }
        public string SkippedVersion { get; set; }
        public UiLayout Layout { get; set; }
        public int SpectrumBarCount { get; set; }
        public int VolumeStepPercent { get; set; }
        public bool GlobalHotkeysEnabled { get; set; }
        public List<HotkeyBinding> Hotkeys { get; set; }
        public TrackDelaySettings TrackDelay { get; set; }
        public bool EmbedInTaskbar { get; set; }
        public string LastTrackFilePath { get; set; }
        public string LastTrackId { get; set; }
        public int LastPlaylistIndex { get; set; }
        public long LastPositionMs { get; set; }

        public AppSettings()
        {
            Volume = 0.85f;
            Order = PlaybackOrder.Default;
            ReplayGain = new ReplayGainSettings();
            LibraryFolders = new List<string>();
            MusicFolderPath = "";
            ActivePlaylistIndex = 0;
            WindowWidth = 1040;
            WindowHeight = 720;
            SplitterTopDistance = 195;
            SplitterMidDistance = 480;
            CheckUpdatesAuto = true;
            LastUpdateCheckUnix = 0;
            SkippedVersion = "";
            Layout = UiLayout.FoobarDense;
            SpectrumBarCount = 64;
            VolumeStepPercent = 3;
            GlobalHotkeysEnabled = true;
            Hotkeys = CreateDefaultHotkeys();
            TrackDelay = new TrackDelaySettings();
            EmbedInTaskbar = true;
            LastTrackFilePath = "";
            LastTrackId = "";
            LastPlaylistIndex = -1;
            LastPositionMs = 0;
        }

        public static List<HotkeyBinding> CreateDefaultHotkeys()
        {
            return new List<HotkeyBinding>
            {
                new HotkeyBinding { ActionId = "PlayPause", KeyCode = (int)System.Windows.Forms.Keys.MediaPlayPause, Suppress = true },
                new HotkeyBinding { ActionId = "Stop", KeyCode = (int)System.Windows.Forms.Keys.MediaStop, Suppress = true },
                new HotkeyBinding { ActionId = "Prev", KeyCode = (int)System.Windows.Forms.Keys.MediaPreviousTrack, Suppress = true },
                new HotkeyBinding { ActionId = "Next", KeyCode = (int)System.Windows.Forms.Keys.MediaNextTrack, Suppress = true },
                new HotkeyBinding { ActionId = "VolUp", Ctrl = true, Alt = true, KeyCode = (int)System.Windows.Forms.Keys.Up, Suppress = true },
                new HotkeyBinding { ActionId = "VolDown", Ctrl = true, Alt = true, KeyCode = (int)System.Windows.Forms.Keys.Down, Suppress = true },
                new HotkeyBinding { ActionId = "Mute", Ctrl = true, Alt = true, KeyCode = (int)System.Windows.Forms.Keys.M, Suppress = true },
                new HotkeyBinding { ActionId = "SeekBack", Ctrl = true, Alt = true, KeyCode = (int)System.Windows.Forms.Keys.Left, Suppress = true },
                new HotkeyBinding { ActionId = "SeekForward", Ctrl = true, Alt = true, KeyCode = (int)System.Windows.Forms.Keys.Right, Suppress = true },
                new HotkeyBinding { ActionId = "CycleOrder", Ctrl = true, Alt = true, KeyCode = (int)System.Windows.Forms.Keys.O, Suppress = true },
            };
        }

        public void EnsureHotkeyDefaults()
        {
            var defaults = CreateDefaultHotkeys();
            if (Hotkeys == null)
            {
                Hotkeys = defaults;
                return;
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in Hotkeys)
            {
                if (h != null && !string.IsNullOrEmpty(h.ActionId)) seen.Add(h.ActionId);
                if (h != null && h.MouseButton == null) h.MouseButton = "";
            }
            foreach (var d in defaults)
            {
                if (!seen.Contains(d.ActionId)) Hotkeys.Add(d);
            }
        }
    }

    public sealed class AppStateData
    {
        public List<Playlist> Playlists { get; set; }

        public AppStateData()
        {
            Playlists = new List<Playlist>();
        }
    }

    public static class AppStore
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer
        {
            MaxJsonLength = 64 * 1024 * 1024,
        };

        private static string SettingsPath { get { return Path.Combine(App.DataDir, "settings.json"); } }
        private static string PlaylistsPath { get { return Path.Combine(App.DataDir, "playlists.json"); } }

        public static AppSettings LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var s = Json.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                    if (s != null)
                    {
                        if (s.ReplayGain == null) s.ReplayGain = new ReplayGainSettings();
                        if (s.LibraryFolders == null) s.LibraryFolders = new List<string>();
                        if (s.MusicFolderPath == null) s.MusicFolderPath = "";
                        s.Volume = Math.Max(0f, Math.Min(1f, s.Volume));
                        if (s.SpectrumBarCount < 8 || s.SpectrumBarCount > 256) s.SpectrumBarCount = 64;
                        if (s.TrackDelay == null) s.TrackDelay = new TrackDelaySettings();
                        s.TrackDelay.Normalize();
                        s.EnsureHotkeyDefaults();
                        return s;
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        public static void SaveSettings(AppSettings settings)
        {
            try
            {
                WriteAtomically(SettingsPath, Json.Serialize(settings));
            }
            catch { }
        }

        public static List<Playlist> LoadPlaylists()
        {
            try
            {
                if (File.Exists(PlaylistsPath))
                {
                    var data = Json.Deserialize<AppStateData>(File.ReadAllText(PlaylistsPath));
                    if (data != null && data.Playlists != null && data.Playlists.Count > 0)
                    {
                        foreach (var pl in data.Playlists)
                        {
                            if (pl.Tracks == null) pl.Tracks = new List<Track>();
                        }
                        return data.Playlists;
                    }
                }
            }
            catch { }
            return new List<Playlist>
            {
                new Playlist { Id = "default", Name = "Default" },
            };
        }

        public static void SavePlaylists(List<Playlist> playlists)
        {
            try
            {
                var data = new AppStateData { Playlists = playlists };
                WriteAtomically(PlaylistsPath, Json.Serialize(data));
            }
            catch { }
        }

        private static void WriteAtomically(string path, string content)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, content);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static string FormatDuration(long ms)
        {
            if (ms <= 0) return "0:00";
            long totalSec = ms / 1000;
            long hours = totalSec / 3600;
            long mins = (totalSec % 3600) / 60;
            long secs = totalSec % 60;
            if (hours > 0) return string.Format("{0}:{1:D2}:{2:D2}", hours, mins, secs);
            return string.Format("{0}:{1:D2}", mins, secs);
        }

        public static string OrderLabel(PlaybackOrder order)
        {
            switch (order)
            {
                case PlaybackOrder.RepeatPlaylist: return "Repeat (playlist)";
                case PlaybackOrder.RepeatTrack: return "Repeat (track)";
                case PlaybackOrder.Random: return "Random";
                case PlaybackOrder.ShuffleTracks: return "Shuffle (tracks)";
                case PlaybackOrder.ShuffleAlbums: return "Shuffle (albums)";
                default: return "Default";
            }
        }
    }
}
