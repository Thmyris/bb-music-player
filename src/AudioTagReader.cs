using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BBMusicPlayer
{
    public static class AudioTagReader
    {
        public static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".flac", ".opus", ".ogg", ".oga", ".m4a", ".aac", ".wav", ".wma", ".webm", ".mka", ".wv", ".ape"
        };

        private static string _ffmpegPath;
        private static string _ffprobePath;
        private static bool _toolsResolved;

        public static string FindFfmpeg()
        {
            ResolveTools();
            return _ffmpegPath;
        }

        public static string FindFfprobe()
        {
            ResolveTools();
            return _ffprobePath;
        }

        private static void ResolveTools()
        {
            if (_toolsResolved) return;
            _toolsResolved = true;
            _ffmpegPath = FindExecutable("ffmpeg.exe");
            _ffprobePath = FindExecutable("ffprobe.exe");
        }

        private static string FindExecutable(string exeName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string rawDir in pathEnv.Split(';'))
            {
                string dir = (rawDir ?? "").Trim().Trim('"');
                if (string.IsNullOrEmpty(dir)) continue;
                try
                {
                    string candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            string[] commonDirs =
            {
                @"C:\bins\ffmpeg-master-latest-win64-gpl\bin",
                @"C:\ffmpeg\bin",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ffmpeg", "bin"),
            };
            foreach (string d in commonDirs)
            {
                try
                {
                    string candidate = Path.Combine(d, exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        public static bool IsAudioFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string ext = Path.GetExtension(path);
            return !string.IsNullOrEmpty(ext) && SupportedExtensions.Contains(ext);
        }

        public static Track ReadTrack(string filePath, bool probeFullMetadata = true)
        {
            var fi = new FileInfo(filePath);
            var track = new Track
            {
                Id = ComputeTrackId(filePath),
                FilePath = filePath,
                Title = Path.GetFileNameWithoutExtension(filePath) ?? "",
                Codec = (Path.GetExtension(filePath) ?? "").TrimStart('.').ToUpperInvariant(),
                FileSize = fi.Exists ? fi.Length : 0,
                LastWriteTicks = fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0,
            };

            if (!fi.Exists) return track;

            // Fast pure-C# embedded ReplayGain tag parse (Ogg/Opus/FLAC/ID3v2)
            var rg = TryParseEmbeddedReplayGain(filePath);
            if (rg != null && rg.HasAnyGain)
            {
                track.ReplayGain = rg;
            }

            if (probeFullMetadata)
            {
                TryProbeWithFfprobe(filePath, track);
            }

            return track;
        }

        public static string ComputeTrackId(string filePath)
        {
            string norm = (filePath ?? "").Replace('\\', '/').ToLowerInvariant();
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                for (int i = 0; i < norm.Length; i++)
                {
                    hash ^= norm[i];
                    hash *= 1099511628211UL;
                }
                return hash.ToString("x16");
            }
        }

        private static void TryProbeWithFfprobe(string filePath, Track track)
        {
            string ffprobe = FindFfprobe();
            if (string.IsNullOrEmpty(ffprobe)) return;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffprobe,
                    Arguments = "-v quiet -print_format json -show_format -show_streams \"" + filePath + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) return;
                    string json = proc.StandardOutput.ReadToEnd();
                    if (!proc.WaitForExit(5000))
                    {
                        try { proc.Kill(); } catch { }
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(json)) return;

                    var ser = new JavaScriptSerializer();
                    var root = ser.DeserializeObject(json) as Dictionary<string, object>;
                    if (root == null) return;

                    var allTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    if (root.ContainsKey("format"))
                    {
                        var fmt = root["format"] as Dictionary<string, object>;
                        if (fmt != null)
                        {
                            double durSec;
                            if (fmt.ContainsKey("duration") && double.TryParse(Convert.ToString(fmt["duration"], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out durSec))
                            {
                                track.DurationMs = (long)Math.Round(durSec * 1000.0);
                            }
                            long bitRate;
                            if (fmt.ContainsKey("bit_rate") && long.TryParse(Convert.ToString(fmt["bit_rate"], CultureInfo.InvariantCulture), out bitRate))
                            {
                                track.BitrateKbps = (int)Math.Round(bitRate / 1000.0);
                            }
                            if (fmt.ContainsKey("tags"))
                            {
                                MergeTags(fmt["tags"] as Dictionary<string, object>, allTags);
                            }
                        }
                    }

                    if (root.ContainsKey("streams"))
                    {
                        var streams = root["streams"] as object[];
                        if (streams != null)
                        {
                            foreach (var sObj in streams)
                            {
                                var s = sObj as Dictionary<string, object>;
                                if (s == null) continue;
                                if (!string.Equals(Convert.ToString(s.ContainsKey("codec_type") ? s["codec_type"] : ""), "audio", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                if (s.ContainsKey("codec_name"))
                                {
                                    string c = Convert.ToString(s["codec_name"]) ?? "";
                                    if (!string.IsNullOrWhiteSpace(c))
                                        track.Codec = char.ToUpperInvariant(c[0]) + c.Substring(1);
                                }
                                int sr;
                                if (s.ContainsKey("sample_rate") && int.TryParse(Convert.ToString(s["sample_rate"], CultureInfo.InvariantCulture), out sr))
                                    track.SampleRate = sr;
                                int ch;
                                if (s.ContainsKey("channels") && int.TryParse(Convert.ToString(s["channels"], CultureInfo.InvariantCulture), out ch))
                                    track.Channels = ch;
                                if (track.BitrateKbps <= 0 && s.ContainsKey("bit_rate"))
                                {
                                    long br;
                                    if (long.TryParse(Convert.ToString(s["bit_rate"], CultureInfo.InvariantCulture), out br))
                                        track.BitrateKbps = (int)Math.Round(br / 1000.0);
                                }
                                if (s.ContainsKey("tags"))
                                {
                                    MergeTags(s["tags"] as Dictionary<string, object>, allTags);
                                }
                                break;
                            }
                        }
                    }

                    ApplyTagDictionary(allTags, track);
                }
            }
            catch { }
        }

        private static void MergeTags(Dictionary<string, object> src, Dictionary<string, string> dst)
        {
            if (src == null) return;
            foreach (var kv in src)
            {
                string val = Convert.ToString(kv.Value);
                if (!string.IsNullOrWhiteSpace(val))
                    dst[kv.Key] = val.Trim();
            }
        }

        private static void ApplyTagDictionary(Dictionary<string, string> tags, Track track)
        {
            string v;
            if (tags.TryGetValue("title", out v) && !string.IsNullOrWhiteSpace(v)) track.Title = v;
            if (tags.TryGetValue("artist", out v) && !string.IsNullOrWhiteSpace(v)) track.Artist = v;
            else if (tags.TryGetValue("album_artist", out v) && !string.IsNullOrWhiteSpace(v)) track.Artist = v;
            if (tags.TryGetValue("album", out v) && !string.IsNullOrWhiteSpace(v)) track.Album = v;
            if (tags.TryGetValue("date", out v) && !string.IsNullOrWhiteSpace(v)) track.Date = v;
            else if (tags.TryGetValue("year", out v) && !string.IsNullOrWhiteSpace(v)) track.Date = v;
            if (tags.TryGetValue("genre", out v) && !string.IsNullOrWhiteSpace(v)) track.Genre = v;

            float? tg = ParseDbTag(tags, "REPLAYGAIN_TRACK_GAIN");
            float? tp = ParsePeakTag(tags, "REPLAYGAIN_TRACK_PEAK");
            float? ag = ParseDbTag(tags, "REPLAYGAIN_ALBUM_GAIN");
            float? ap = ParsePeakTag(tags, "REPLAYGAIN_ALBUM_PEAK");

            // Opus R128_TRACK_GAIN / R128_ALBUM_GAIN (Q7.8 fixed-point dB relative to -23 LUFS -> +5 dB to -18 LUFS).
            // Encoders write 0 as an un-normalized placeholder, so ignore q78 == 0 to avoid a bogus +5 dB boost.
            bool usedR128 = false;
            if (!tg.HasValue && tags.TryGetValue("R128_TRACK_GAIN", out v))
            {
                int q78;
                if (int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out q78) && q78 != 0)
                {
                    tg = (q78 / 256.0f) + 5.0f;
                    usedR128 = true;
                }
            }
            if (!ag.HasValue && tags.TryGetValue("R128_ALBUM_GAIN", out v))
            {
                int q78;
                if (int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out q78) && q78 != 0)
                {
                    ag = (q78 / 256.0f) + 5.0f;
                    usedR128 = true;
                }
            }

            if (tg.HasValue || ag.HasValue)
            {
                track.ReplayGain = new ReplayGainInfo
                {
                    TrackGainDb = tg,
                    TrackPeak = tp,
                    AlbumGainDb = ag,
                    AlbumPeak = ap,
                    Source = usedR128 ? "r128" : "tag",
                };
            }
        }

        private static float? ParseDbTag(Dictionary<string, string> tags, string key)
        {
            string raw;
            if (!tags.TryGetValue(key, out raw) || string.IsNullOrWhiteSpace(raw)) return null;
            string cleaned = raw.Replace("dB", "").Replace("db", "").Replace("DB", "").Trim();
            float f;
            return float.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? (float?)f : null;
        }

        private static float? ParsePeakTag(Dictionary<string, string> tags, string key)
        {
            string raw;
            if (!tags.TryGetValue(key, out raw) || string.IsNullOrWhiteSpace(raw)) return null;
            float f;
            return float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? (float?)f : null;
        }

        /// <summary>
        /// Scans a single audio file with ffmpeg's ebur128 filter (-18 LUFS ReplayGain 2.0 target).
        /// </summary>
        public static ReplayGainInfo ScanTrackReplayGain(string filePath)
        {
            string ffmpeg = FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(filePath)) return null;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = "-nostdin -hide_banner -i \"" + filePath + "\" -filter_complex ebur128=peak=true -f null -",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) return null;
                    string stderr = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(120000))
                    {
                        try { proc.Kill(); } catch { }
                        return null;
                    }

                    // Parse Integrated loudness (I: -14.2 LUFS) and True Peak (Peak: -0.3 dBFS)
                    var iMatches = Regex.Matches(stderr, @"I:\s*(-?\d+(?:\.\d+)?)\s*LUFS");
                    var pMatches = Regex.Matches(stderr, @"Peak:\s*(-?\d+(?:\.\d+)?)\s*dBFS");
                    if (iMatches.Count == 0) return null;

                    float lufs;
                    if (!float.TryParse(iMatches[iMatches.Count - 1].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lufs))
                        return null;

                    float gainDb = -18.0f - lufs;
                    float? peakLinear = null;
                    if (pMatches.Count > 0)
                    {
                        float peakDbfs;
                        if (float.TryParse(pMatches[pMatches.Count - 1].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out peakDbfs))
                            peakLinear = (float)Math.Pow(10.0, peakDbfs / 20.0);
                    }

                    return new ReplayGainInfo
                    {
                        TrackGainDb = (float)Math.Round(gainDb, 2),
                        TrackPeak = peakLinear.HasValue ? (float?)Math.Round(peakLinear.Value, 6) : null,
                        Source = "ffmpeg-ebur128",
                    };
                }
            }
            catch
            {
                return null;
            }
        }

        private static ReplayGainInfo TryParseEmbeddedReplayGain(string filePath)
        {
            // Lightweight fast scan of first 64 KB for Vorbis/Opus/FLAC/ID3v2 ReplayGain text pairs
            try
            {
                byte[] buf = new byte[65536];
                int read;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    read = fs.Read(buf, 0, buf.Length);
                }
                if (read <= 0) return null;
                string latin = Encoding.GetEncoding(28591).GetString(buf, 0, read);

                float? tg = MatchFloat(latin, @"REPLAYGAIN_TRACK_GAIN[=\0\s]+([+-]?\d+(?:\.\d+)?)\s*(?:dB)?");
                float? tp = MatchFloat(latin, @"REPLAYGAIN_TRACK_PEAK[=\0\s]+(\d+(?:\.\d+)?)");
                float? ag = MatchFloat(latin, @"REPLAYGAIN_ALBUM_GAIN[=\0\s]+([+-]?\d+(?:\.\d+)?)\s*(?:dB)?");
                float? ap = MatchFloat(latin, @"REPLAYGAIN_ALBUM_PEAK[=\0\s]+(\d+(?:\.\d+)?)");

                bool usedR128 = false;
                if (!tg.HasValue)
                {
                    float? r128 = MatchFloat(latin, @"R128_TRACK_GAIN[=\0\s]+([+-]?\d+)");
                    if (r128.HasValue && Math.Abs(r128.Value) > 0.5f)
                    {
                        tg = (r128.Value / 256.0f) + 5.0f;
                        usedR128 = true;
                    }
                }
                if (!ag.HasValue)
                {
                    float? r128 = MatchFloat(latin, @"R128_ALBUM_GAIN[=\0\s]+([+-]?\d+)");
                    if (r128.HasValue && Math.Abs(r128.Value) > 0.5f)
                    {
                        ag = (r128.Value / 256.0f) + 5.0f;
                        usedR128 = true;
                    }
                }

                if (tg.HasValue || ag.HasValue)
                {
                    return new ReplayGainInfo
                    {
                        TrackGainDb = tg,
                        TrackPeak = tp,
                        AlbumGainDb = ag,
                        AlbumPeak = ap,
                        Source = usedR128 ? "r128" : "tag",
                    };
                }
            }
            catch { }
            return null;
        }

        private static float? MatchFloat(string text, string pattern)
        {
            var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            float f;
            return float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? (float?)f : null;
        }
    }
}
