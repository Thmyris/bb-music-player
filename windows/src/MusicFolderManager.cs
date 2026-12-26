using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace BBMusicPlayer
{
    public sealed class MusicFolderException : IOException
    {
        public MusicFolderException(string message, Exception inner = null) : base(message, inner) { }
    }

    public sealed class FolderStats
    {
        public int TrackCount { get; set; }
        public long TotalBytes { get; set; }
    }

    public sealed class FolderScanResult
    {
        public string FolderPath { get; set; }
        public int TrackCount { get; set; }
        public int PlaylistCount { get; set; }
        public int ReusedCount { get; set; }
        public List<Playlist> Playlists { get; set; }
        public string ActivePlaylistId { get; set; }

        public FolderScanResult()
        {
            FolderPath = "";
            Playlists = new List<Playlist>();
            ActivePlaylistId = "";
        }
    }

    public sealed class FolderMoveResult
    {
        public string SourceFolder { get; set; }
        public string DestFolder { get; set; }
        public int MovedTracks { get; set; }
        public int MovedExtraFiles { get; set; }
        public long TotalBytesMoved { get; set; }
        public Dictionary<string, string> PathMap { get; set; }
        public string UpdatedLastTrackPath { get; set; }

        public FolderMoveResult()
        {
            SourceFolder = "";
            DestFolder = "";
            PathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            UpdatedLastTrackPath = "";
        }
    }

    internal sealed class MoveJournalData
    {
        public string Phase { get; set; }
        public string SourceFolder { get; set; }
        public string DestFolder { get; set; }
        public List<string> CreatedDestPaths { get; set; }
        public List<string> SourcePaths { get; set; }

        public MoveJournalData()
        {
            Phase = "COPYING";
            SourceFolder = "";
            DestFolder = "";
            CreatedDestPaths = new List<string>();
            SourcePaths = new List<string>();
        }
    }

    /// <summary>
    /// Manages a single configurable PC Music Folder mirroring the Android app:
    /// recursive indexing (skipping symlinks/junctions), .m3u/.m3u8 and subfolder playlists,
    /// metadata/ReplayGain caching on rescan, and crash-safe journaled moving with rollback.
    /// </summary>
    public static class MusicFolderManager
    {
        public const string ManagedPlaylistPrefix = "music-folder:";
        public const string AllMusicPlaylistId = "music-folder:all";
        public const string MoveJournalFileName = "move_journal.json";

        private static readonly HashSet<string> PlaylistExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".m3u", ".m3u8"
        };

        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer
        {
            MaxJsonLength = 16 * 1024 * 1024,
        };

        public static string DefaultJournalPath
        {
            get { return Path.Combine(App.DataDir, MoveJournalFileName); }
        }

        public static string SuggestedDefaultFolder
        {
            get
            {
                string myMusic = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
                return string.IsNullOrWhiteSpace(myMusic) ? "" : myMusic;
            }
        }

        public static string NormalizeDir(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string full = Path.GetFullPath(path.Trim());
                string root = Path.GetPathRoot(full);
                if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                    return full;
                return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        public static bool IsSameFolder(string a, string b)
        {
            string na = NormalizeDir(a);
            string nb = NormalizeDir(b);
            if (na.Length == 0 || nb.Length == 0) return false;
            return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSameOrInside(string candidatePath, string rootPath)
        {
            string cand = NormalizeDir(candidatePath);
            string root = NormalizeDir(rootPath);
            if (cand.Length == 0 || root.Length == 0) return false;
            if (string.Equals(cand, root, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString())
                ? root
                : (root + Path.DirectorySeparatorChar);
            return cand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        public static string MakeRelativePath(string rootDir, string filePath)
        {
            string normRoot = NormalizeDir(rootDir);
            string fullFile = Path.GetFullPath(filePath);
            if (normRoot.Length == 0) return Path.GetFileName(fullFile);
            string prefix = normRoot.EndsWith(Path.DirectorySeparatorChar.ToString())
                ? normRoot
                : (normRoot + Path.DirectorySeparatorChar);
            if (fullFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return fullFile.Substring(prefix.Length);
            return Path.GetFileName(fullFile);
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return kb.ToString("0.#") + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024.0) return mb.ToString("0.#") + " MB";
            double gb = mb / 1024.0;
            return gb.ToString("0.00") + " GB";
        }

        public static FolderStats ComputeStats(string musicFolderPath, List<Playlist> playlists)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int count = 0;
            long total = 0;
            if (playlists != null)
            {
                foreach (var pl in playlists)
                {
                    if (pl == null || pl.Tracks == null) continue;
                    foreach (var tr in pl.Tracks)
                    {
                        if (tr == null || string.IsNullOrWhiteSpace(tr.FilePath)) continue;
                        if (!seen.Add(tr.FilePath)) continue;
                        count++;
                        total += tr.FileSize > 0 ? tr.FileSize : SafeFileLength(tr.FilePath);
                    }
                }
            }
            if (count == 0 && !string.IsNullOrWhiteSpace(musicFolderPath) && Directory.Exists(musicFolderPath))
            {
                var audio = new List<string>();
                var m3u = new List<string>();
                CollectEntries(musicFolderPath, audio, m3u);
                count = audio.Count;
                foreach (var f in audio) total += SafeFileLength(f);
            }
            return new FolderStats { TrackCount = count, TotalBytes = total };
        }

        private static long SafeFileLength(string path)
        {
            try { return new FileInfo(path).Length; } catch { return 0; }
        }

        public static void CollectEntries(string rootDir, List<string> audioFiles, List<string> playlistFiles)
        {
            string normRoot = NormalizeDir(rootDir);
            if (normRoot.Length == 0 || !Directory.Exists(normRoot)) return;
            CollectRecursive(new DirectoryInfo(normRoot), audioFiles, playlistFiles);
            audioFiles.Sort(StringComparer.OrdinalIgnoreCase);
            playlistFiles.Sort(StringComparer.OrdinalIgnoreCase);
        }

        private static void CollectRecursive(DirectoryInfo dir, List<string> audioFiles, List<string> playlistFiles)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;

            FileInfo[] files;
            try { files = dir.GetFiles(); } catch { return; }
            Array.Sort(files, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            foreach (var f in files)
            {
                if (f.Name.StartsWith(".") || f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                string ext = f.Extension;
                if (AudioTagReader.IsAudioFile(f.FullName)) audioFiles.Add(f.FullName);
                else if (!string.IsNullOrEmpty(ext) && PlaylistExtensions.Contains(ext)) playlistFiles.Add(f.FullName);
            }

            DirectoryInfo[] subs;
            try { subs = dir.GetDirectories(); } catch { return; }
            Array.Sort(subs, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            foreach (var sub in subs)
            {
                if (sub.Name.StartsWith(".")) continue;
                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                CollectRecursive(sub, audioFiles, playlistFiles);
            }
        }

        /// <summary>
        /// Indexes [folderPath] into managed playlists ("All Music", .m3u/.m3u8 playlists, and top-level subfolder playlists)
        /// while preserving unrelated manual playlists and reusing cached tags/ReplayGain for unchanged files.
        /// </summary>
        public static FolderScanResult ScanFolder(
            string folderPath,
            List<Playlist> existingPlaylists,
            bool probeMetadata = true,
            Action<int, int, string> onProgress = null,
            Func<bool> cancelled = null)
        {
            string normRoot = NormalizeDir(folderPath);
            if (normRoot.Length == 0 || !Directory.Exists(normRoot))
                throw new MusicFolderException("Music folder does not exist: " + folderPath);

            var audioFiles = new List<string>();
            var m3uFiles = new List<string>();
            CollectEntries(normRoot, audioFiles, m3uFiles);

            // Cache existing tracks by normalized full path so unchanged files keep ReplayGain & metadata instantly.
            var cache = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            if (existingPlaylists != null)
            {
                foreach (var pl in existingPlaylists)
                {
                    if (pl == null || pl.Tracks == null) continue;
                    foreach (var tr in pl.Tracks)
                    {
                        if (tr == null || string.IsNullOrWhiteSpace(tr.FilePath)) continue;
                        string key;
                        try { key = Path.GetFullPath(tr.FilePath); } catch { key = tr.FilePath; }
                        if (!cache.ContainsKey(key)) cache[key] = tr;
                    }
                }
            }

            var tracks = new List<Track>(audioFiles.Count);
            var byFullPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            var byRelPosix = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            int reused = 0;

            for (int i = 0; i < audioFiles.Count; i++)
            {
                if (cancelled != null && cancelled())
                    throw new MusicFolderException("Folder scan cancelled.");

                string full = Path.GetFullPath(audioFiles[i]);
                if (onProgress != null && (i == 0 || i == audioFiles.Count - 1 || (i % 10) == 0))
                    onProgress(i, audioFiles.Count, Path.GetFileName(full));

                Track track = null;
                Track prev;
                if (cache.TryGetValue(full, out prev))
                {
                    var fi = new FileInfo(full);
                    if (fi.Exists && fi.Length == prev.FileSize && fi.LastWriteTimeUtc.Ticks == prev.LastWriteTicks)
                    {
                        track = prev;
                        reused++;
                    }
                }
                if (track == null)
                {
                    track = AudioTagReader.ReadTrack(full, probeMetadata);
                }

                tracks.Add(track);
                byFullPath[full] = track;
                string relPosix = MakeRelativePath(normRoot, full).Replace('\\', '/');
                byRelPosix[relPosix] = track;
            }
            if (onProgress != null) onProgress(audioFiles.Count, audioFiles.Count, "");

            // Build managed playlists for this folder
            var managed = new List<Playlist>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var allMusic = new Playlist
            {
                Id = AllMusicPlaylistId,
                Name = "All Music",
                Tracks = new List<Track>(tracks),
            };
            managed.Add(allMusic);
            seenNames.Add(allMusic.Name);

            foreach (var m3uPath in m3uFiles)
            {
                string plName = Path.GetFileNameWithoutExtension(m3uPath);
                if (string.IsNullOrWhiteSpace(plName)) continue;
                var plTracks = ParseM3uTracks(m3uPath, normRoot, byFullPath, byRelPosix);
                if (plTracks.Count == 0) continue;
                managed.Add(new Playlist
                {
                    Id = ManagedPlaylistPrefix + "m3u:" + plName.Trim().ToLowerInvariant(),
                    Name = plName.Trim(),
                    Tracks = plTracks,
                });
                seenNames.Add(plName.Trim());
            }

            var folderGroups = new SortedDictionary<string, List<Track>>(StringComparer.OrdinalIgnoreCase);
            foreach (var tr in tracks)
            {
                string rel = MakeRelativePath(normRoot, tr.FilePath).Replace('\\', '/');
                int slash = rel.IndexOf('/');
                if (slash > 0)
                {
                    string top = rel.Substring(0, slash);
                    List<Track> list;
                    if (!folderGroups.TryGetValue(top, out list))
                    {
                        list = new List<Track>();
                        folderGroups[top] = list;
                    }
                    list.Add(tr);
                }
            }
            foreach (var kv in folderGroups)
            {
                if (seenNames.Contains(kv.Key) || kv.Value.Count == 0) continue;
                managed.Add(new Playlist
                {
                    Id = ManagedPlaylistPrefix + "dir:" + kv.Key.Trim().ToLowerInvariant(),
                    Name = kv.Key,
                    Tracks = kv.Value,
                });
                seenNames.Add(kv.Key);
            }

            // Preserve user's manual playlists (non-managed IDs), keeping empty "Default" only if there are tracks in it
            var combined = new List<Playlist>(managed.Count + (existingPlaylists != null ? existingPlaylists.Count : 0));
            combined.AddRange(managed);
            if (existingPlaylists != null)
            {
                foreach (var pl in existingPlaylists)
                {
                    if (pl == null) continue;
                    string id = pl.Id ?? "";
                    if (id.StartsWith(ManagedPlaylistPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(id, "default", StringComparison.OrdinalIgnoreCase) && (pl.Tracks == null || pl.Tracks.Count == 0))
                        continue;
                    combined.Add(pl);
                }
            }

            return new FolderScanResult
            {
                FolderPath = normRoot,
                TrackCount = tracks.Count,
                PlaylistCount = managed.Count,
                ReusedCount = reused,
                Playlists = combined,
                ActivePlaylistId = allMusic.Id,
            };
        }

        private static List<Track> ParseM3uTracks(
            string m3uPath,
            string normRoot,
            Dictionary<string, Track> byFullPath,
            Dictionary<string, Track> byRelPosix)
        {
            var result = new List<Track>();
            string m3uDir = Path.GetDirectoryName(Path.GetFullPath(m3uPath)) ?? normRoot;
            string[] lines;
            try { lines = File.ReadAllLines(m3uPath); } catch { return result; }

            foreach (string raw in lines)
            {
                string line = (raw ?? "").Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string posix = line.Replace('\\', '/');
                while (posix.StartsWith("./")) posix = posix.Substring(2);

                Track match;
                if (byRelPosix.TryGetValue(posix, out match))
                {
                    result.Add(match);
                    continue;
                }
                try
                {
                    string candidate = Path.IsPathRooted(line) ? Path.GetFullPath(line) : Path.GetFullPath(Path.Combine(m3uDir, line));
                    if (byFullPath.TryGetValue(candidate, out match))
                        result.Add(match);
                }
                catch { }
            }
            return result;
        }

        public static string DisambiguateRelativePath(string relativePath, string token)
        {
            string dir = Path.GetDirectoryName(relativePath) ?? "";
            string file = Path.GetFileNameWithoutExtension(relativePath) ?? "track";
            string ext = Path.GetExtension(relativePath) ?? "";
            string cleanTok = new string((token ?? "dup").Where(char.IsLetterOrDigit).Take(8).ToArray());
            if (cleanTok.Length == 0) cleanTok = "dup";
            string newName = file + "_" + cleanTok + ext;
            return dir.Length > 0 ? Path.Combine(dir, newName) : newName;
        }

        public static string SanitizeRelativePath(string relPath)
        {
            var parts = (relPath ?? "").Replace('/', Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar);
            var clean = new List<string>(parts.Length);
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (string raw in parts)
            {
                string seg = (raw ?? "").Trim();
                if (seg.Length == 0 || seg == "." || seg == "..") continue;
                var chars = seg.ToCharArray();
                for (int i = 0; i < chars.Length; i++)
                {
                    if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
                }
                string s = new string(chars).Trim().TrimEnd('.');
                if (s.Length > 0 && s != "." && s != "..") clean.Add(s);
            }
            return clean.Count > 0 ? string.Join(Path.DirectorySeparatorChar.ToString(), clean) : "track.audio";
        }

        private sealed class MovePlanItem
        {
            public string SourcePath;
            public long SourceSize;
            public string DestRelPath;
            public string DestPath;
            public string DisplayName;
            public bool IsTracked;
            public bool ReuseExisting;
        }

        /// <summary>
        /// Moves all tracked songs (and any remaining audio/playlist files inside [sourceFolder]) into [destFolder].
        /// Uses a crash-recovery journal, temp-file atomic copy + byte-size verification, collision disambiguation,
        /// and automatic rollback on cancel or I/O failure so original files are never lost.
        /// </summary>
        public static FolderMoveResult MoveMusicFolder(
            string sourceFolder,
            string destFolder,
            List<Playlist> playlists,
            string lastTrackPath = "",
            Action<int, int, string> onProgress = null,
            Func<bool> cancelled = null,
            string journalPath = null)
        {
            string normSrc = NormalizeDir(sourceFolder);
            string normDst = NormalizeDir(destFolder);
            if (normDst.Length == 0)
                throw new MusicFolderException("Choose a valid destination folder.");

            if (normSrc.Length > 0)
            {
                if (IsSameFolder(normSrc, normDst))
                    throw new MusicFolderException("Music folder is already at that location.");
                if (IsSameOrInside(normDst, normSrc) || IsSameOrInside(normSrc, normDst))
                    throw new MusicFolderException("Choose a separate folder outside the current music folder.");
            }

            try
            {
                Directory.CreateDirectory(normDst);
                if (!Directory.Exists(normDst))
                    throw new MusicFolderException("Could not create destination folder: " + normDst);
            }
            catch (MusicFolderException) { throw; }
            catch (Exception ex)
            {
                throw new MusicFolderException("Could not access destination folder: " + ex.Message, ex);
            }

            // Collect pre-existing destination files so we never overwrite or roll back user files
            var existingDstAudio = new List<string>();
            var existingDstM3u = new List<string>();
            CollectEntries(normDst, existingDstAudio, existingDstM3u);
            var preExistingDstPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var preExistingByRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in existingDstAudio.Concat(existingDstM3u))
            {
                string fp = Path.GetFullPath(p);
                preExistingDstPaths.Add(fp);
                preExistingByRel[MakeRelativePath(normDst, fp)] = fp;
            }

            var plan = new List<MovePlanItem>();
            var plannedSrcPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var claimedRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Func<string, string, long, Tuple<string, bool>> resolveDest = (baseRel, token, srcSize) =>
            {
                string rel = SanitizeRelativePath(baseRel);
                string existingPath;
                if (preExistingByRel.TryGetValue(rel, out existingPath))
                {
                    if (srcSize > 0 && SafeFileLength(existingPath) == srcSize && claimedRelPaths.Add(rel))
                        return Tuple.Create(rel, true);
                    rel = DisambiguateRelativePath(rel, token);
                }
                if (!claimedRelPaths.Add(rel))
                {
                    rel = DisambiguateRelativePath(rel, token);
                    claimedRelPaths.Add(rel);
                }
                return Tuple.Create(rel, false);
            };

            // 1. Add all unique existing tracks referenced in playlists
            if (playlists != null)
            {
                foreach (var pl in playlists)
                {
                    if (pl == null || pl.Tracks == null) continue;
                    foreach (var tr in pl.Tracks)
                    {
                        if (tr == null || string.IsNullOrWhiteSpace(tr.FilePath)) continue;
                        string full;
                        try { full = Path.GetFullPath(tr.FilePath); } catch { continue; }
                        if (!File.Exists(full)) continue;
                        if (IsSameOrInside(full, normDst)) continue; // already inside destination
                        if (!plannedSrcPaths.Add(full)) continue;

                        long srcSize = SafeFileLength(full);
                        string baseRel = (normSrc.Length > 0 && IsSameOrInside(full, normSrc))
                            ? MakeRelativePath(normSrc, full)
                            : Path.GetFileName(full);
                        string token = !string.IsNullOrEmpty(tr.Id) ? tr.Id : AudioTagReader.ComputeTrackId(full);
                        var resolved = resolveDest(baseRel, token, srcSize);
                        plan.Add(new MovePlanItem
                        {
                            SourcePath = full,
                            SourceSize = srcSize,
                            DestRelPath = resolved.Item1,
                            DestPath = Path.Combine(normDst, resolved.Item1),
                            DisplayName = tr.DisplayTitle,
                            IsTracked = true,
                            ReuseExisting = resolved.Item2,
                        });
                    }
                }
            }

            // 2. Include any remaining audio/playlist files inside sourceFolder
            if (normSrc.Length > 0 && Directory.Exists(normSrc))
            {
                var srcAudio = new List<string>();
                var srcM3u = new List<string>();
                CollectEntries(normSrc, srcAudio, srcM3u);
                foreach (var raw in srcAudio.Concat(srcM3u))
                {
                    string full = Path.GetFullPath(raw);
                    if (!plannedSrcPaths.Add(full)) continue;
                    long srcSize = SafeFileLength(full);
                    string baseRel = MakeRelativePath(normSrc, full);
                    var resolved = resolveDest(baseRel, AudioTagReader.ComputeTrackId(full), srcSize);
                    plan.Add(new MovePlanItem
                    {
                        SourcePath = full,
                        SourceSize = srcSize,
                        DestRelPath = resolved.Item1,
                        DestPath = Path.Combine(normDst, resolved.Item1),
                        DisplayName = Path.GetFileName(full),
                        IsTracked = false,
                        ReuseExisting = resolved.Item2,
                    });
                }
            }

            if (plan.Count == 0)
            {
                return new FolderMoveResult
                {
                    SourceFolder = normSrc,
                    DestFolder = normDst,
                    UpdatedLastTrackPath = lastTrackPath ?? "",
                };
            }

            string jPath = string.IsNullOrEmpty(journalPath) ? DefaultJournalPath : journalPath;
            var createdDestPaths = new List<string>(plan.Count);
            var sourcePaths = plan.Select(p => p.SourcePath).ToList();
            var pathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int movedTracks = 0;
            int movedExtra = 0;
            long bytesMoved = 0;

            WriteJournal(jPath, new MoveJournalData
            {
                Phase = "COPYING",
                SourceFolder = normSrc,
                DestFolder = normDst,
                CreatedDestPaths = createdDestPaths,
                SourcePaths = sourcePaths,
            });

            try
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    if (cancelled != null && cancelled())
                        throw new MusicFolderException("Move cancelled (kept original music files intact).");

                    var item = plan[i];
                    if (onProgress != null) onProgress(i, plan.Count, item.DisplayName);

                    string destFull = Path.GetFullPath(item.DestPath);
                    if (!item.ReuseExisting || !File.Exists(destFull))
                    {
                        string destDir = Path.GetDirectoryName(destFull);
                        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                        string tmp = destFull + ".tmp";
                        try
                        {
                            CopyFileWithCancel(item.SourcePath, tmp, cancelled);
                            if (File.Exists(destFull)) File.Delete(destFull);
                            File.Move(tmp, destFull);
                        }
                        catch
                        {
                            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                            throw;
                        }
                    }

                    if (!preExistingDstPaths.Contains(destFull))
                    {
                        createdDestPaths.Add(destFull);
                        WriteJournal(jPath, new MoveJournalData
                        {
                            Phase = "COPYING",
                            SourceFolder = normSrc,
                            DestFolder = normDst,
                            CreatedDestPaths = createdDestPaths,
                            SourcePaths = sourcePaths,
                        });
                    }

                    if (!File.Exists(destFull))
                        throw new MusicFolderException("Destination could not verify '" + item.DisplayName + "'.");
                    long destSize = SafeFileLength(destFull);
                    if (item.SourceSize > 0 && destSize != item.SourceSize)
                        throw new MusicFolderException("Size mismatch after copying '" + item.DisplayName + "' (" + destSize + " vs " + item.SourceSize + " bytes).");

                    pathMap[item.SourcePath] = destFull;
                    bytesMoved += destSize;
                    if (item.IsTracked) movedTracks++;
                    else movedExtra++;
                }
                if (onProgress != null) onProgress(plan.Count, plan.Count, "");
            }
            catch (Exception ex)
            {
                // Automatic rollback: remove ONLY files created during this move; keep source files untouched.
                foreach (var created in createdDestPaths)
                {
                    try { if (File.Exists(created)) File.Delete(created); } catch { }
                }
                PruneEmptyDirs(normDst, false);
                TryDeleteFile(jPath);
                if (ex is MusicFolderException && ex.Message.IndexOf("kept original", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw;
                throw new MusicFolderException("Move failed (" + ex.Message + "). Kept original music files intact.", ex);
            }

            // All files verified in destination -> commit journal, update playlists in memory, then clean source.
            WriteJournal(jPath, new MoveJournalData
            {
                Phase = "COMMITTED",
                SourceFolder = normSrc,
                DestFolder = normDst,
                CreatedDestPaths = createdDestPaths,
                SourcePaths = sourcePaths,
            });

            if (playlists != null)
            {
                foreach (var pl in playlists)
                {
                    if (pl == null || pl.Tracks == null) continue;
                    foreach (var tr in pl.Tracks)
                    {
                        if (tr == null || string.IsNullOrWhiteSpace(tr.FilePath)) continue;
                        string mapped;
                        if (pathMap.TryGetValue(tr.FilePath, out mapped))
                            tr.FilePath = mapped;
                    }
                }
            }

            string updatedLast = lastTrackPath ?? "";
            if (updatedLast.Length > 0)
            {
                string mappedLast;
                if (pathMap.TryGetValue(updatedLast, out mappedLast))
                    updatedLast = mappedLast;
            }

            foreach (var item in plan)
            {
                string mapped;
                if (pathMap.TryGetValue(item.SourcePath, out mapped) &&
                    !string.Equals(Path.GetFullPath(item.SourcePath), Path.GetFullPath(mapped), StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(item.SourcePath);
                }
            }
            if (normSrc.Length > 0) PruneEmptyDirs(normSrc, false);
            TryDeleteFile(jPath);

            return new FolderMoveResult
            {
                SourceFolder = normSrc,
                DestFolder = normDst,
                MovedTracks = movedTracks,
                MovedExtraFiles = movedExtra,
                TotalBytesMoved = bytesMoved,
                PathMap = pathMap,
                UpdatedLastTrackPath = updatedLast,
            };
        }

        private static void CopyFileWithCancel(string src, string dst, Func<bool> cancelled)
        {
            var buf = new byte[64 * 1024];
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancelled != null && cancelled())
                        throw new MusicFolderException("Move cancelled (kept original music files intact).");
                    output.Write(buf, 0, n);
                }
                output.Flush();
            }
        }

        /// <summary>
        /// Crash-recovery fallback on startup: cleans partial copies if killed mid-COPYING,
        /// or finishes source cleanup and promotes destination if killed after COMMITTED.
        /// </summary>
        public static string RecoverInterruptedMove(string journalPath, Action<string> setMusicFolderSetting)
        {
            string jPath = string.IsNullOrEmpty(journalPath) ? DefaultJournalPath : journalPath;
            if (!File.Exists(jPath)) return null;
            try
            {
                var data = Json.Deserialize<MoveJournalData>(File.ReadAllText(jPath));
                if (data == null)
                {
                    TryDeleteFile(jPath);
                    return null;
                }
                if (string.Equals(data.Phase, "COMMITTED", StringComparison.OrdinalIgnoreCase))
                {
                    if (setMusicFolderSetting != null && !string.IsNullOrWhiteSpace(data.DestFolder))
                        setMusicFolderSetting(data.DestFolder);
                    if (data.SourcePaths != null)
                    {
                        foreach (var sp in data.SourcePaths) TryDeleteFile(sp);
                    }
                    if (!string.IsNullOrWhiteSpace(data.SourceFolder))
                        PruneEmptyDirs(data.SourceFolder, false);
                    TryDeleteFile(jPath);
                    return "Finished cleanup from previous music folder move.";
                }
                else
                {
                    if (setMusicFolderSetting != null && data.SourceFolder != null)
                        setMusicFolderSetting(data.SourceFolder);
                    if (data.CreatedDestPaths != null)
                    {
                        foreach (var dp in data.CreatedDestPaths) TryDeleteFile(dp);
                    }
                    if (!string.IsNullOrWhiteSpace(data.DestFolder))
                        PruneEmptyDirs(data.DestFolder, false);
                    TryDeleteFile(jPath);
                    return "Recovered from interrupted folder move (original music folder restored intact).";
                }
            }
            catch
            {
                TryDeleteFile(jPath);
                return null;
            }
        }

        private static void WriteJournal(string jPath, MoveJournalData data)
        {
            try
            {
                string dir = Path.GetDirectoryName(jPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = jPath + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(data));
                if (File.Exists(jPath)) File.Delete(jPath);
                File.Move(tmp, jPath);
            }
            catch { }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }

        private static void PruneEmptyDirs(string rootDir, bool deleteRoot)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir)) return;
            try
            {
                var root = new DirectoryInfo(rootDir);
                PruneRecursive(root, deleteRoot);
            }
            catch { }
        }

        private static void PruneRecursive(DirectoryInfo dir, bool canDeleteSelf)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;
            DirectoryInfo[] subs;
            try { subs = dir.GetDirectories(); } catch { return; }
            foreach (var sub in subs)
            {
                PruneRecursive(sub, true);
            }
            if (canDeleteSelf)
            {
                try
                {
                    if (!dir.EnumerateFileSystemInfos().Any())
                        dir.Delete(false);
                }
                catch { }
            }
        }
    }
}
