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

    public sealed class AppSettings
    {
        public float Volume { get; set; }
        public PlaybackOrder Order { get; set; }
        public ReplayGainSettings ReplayGain { get; set; }
        public List<string> LibraryFolders { get; set; }
        public int ActivePlaylistIndex { get; set; }
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }
        public int SplitterTopDistance { get; set; }
        public int SplitterMidDistance { get; set; }
        public bool CheckUpdatesAuto { get; set; }
        public long LastUpdateCheckUnix { get; set; }
        public string SkippedVersion { get; set; }

        public AppSettings()
        {
            Volume = 0.85f;
            Order = PlaybackOrder.Default;
            ReplayGain = new ReplayGainSettings();
            LibraryFolders = new List<string>();
            ActivePlaylistIndex = 0;
            WindowWidth = 1040;
            WindowHeight = 720;
            SplitterTopDistance = 195;
            SplitterMidDistance = 480;
            CheckUpdatesAuto = true;
            LastUpdateCheckUnix = 0;
            SkippedVersion = "";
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
                        s.Volume = Math.Max(0f, Math.Min(1f, s.Volume));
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
