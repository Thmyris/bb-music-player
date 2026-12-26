using System;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("BarkBark Music Player")]
[assembly: AssemblyProduct("BarkBark Music Player")]
[assembly: AssemblyMetadata("BarkBark.Name", "BarkBark Music Player")]
[assembly: AssemblyMetadata("BarkBark.Version", "0.1")]
[assembly: AssemblyMetadata("BarkBark.Repo", "Thmyris/bb-music-player-desktop")]
[assembly: AssemblyMetadata("BarkBark.Short", "BBMusicPlayer")]

namespace BBMusicPlayer
{
    public static class App
    {
        public const string Name = "BarkBark Music Player";
        public const string ShortName = "BBMusicPlayer";
        public const string Version = "0.1";
        public const string Repo = "Thmyris/bb-music-player-desktop";

        public static string DataDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    ShortName);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
    }
}
