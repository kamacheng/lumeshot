using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Dapplo.Ini;
using Dapplo.Windows.Common.Structs;
using Greenshot.Base.Core;

namespace Greenshot.Capturing
{
    /// <summary>
    /// Tracks the 10 most recent interactive capture regions (in virtual screen coordinates)
    /// so pressing R during capture restores the last region and repeated R presses cycle older regions.
    /// </summary>
    public static class CaptureRegionHistory
    {
        public const int MaxEntries = 10;

        private static readonly object SyncLock = new object();
        private static readonly object FileWriteLock = new object();
        private static readonly List<NativeRect> Entries = new List<NativeRect>();
        private static bool _loaded;

        private static string PersistencePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumeShot",
            "recent_regions.txt");

        public static void Record(NativeRect screenRect)
        {
            if (screenRect.Width < 2 || screenRect.Height < 2)
            {
                return;
            }

            string[] linesToSave;
            lock (SyncLock)
            {
                EnsureLoadedLocked();
                Entries.RemoveAll(r => r.X == screenRect.X && r.Y == screenRect.Y && r.Width == screenRect.Width && r.Height == screenRect.Height);
                Entries.Insert(0, screenRect);
                if (Entries.Count > MaxEntries)
                {
                    Entries.RemoveRange(MaxEntries, Entries.Count - MaxEntries);
                }
                linesToSave = BuildLinesLocked();
            }

            // PARALLEL: disk persistence of recent regions runs off the UI thread so confirming a screenshot never stalls on file I/O
#pragma warning disable RS0030 // R10: documented parallel branch
            _ = Task.Run(() => WriteLinesSafe(linesToSave));
#pragma warning restore RS0030
        }

        public static IReadOnlyList<NativeRect> GetSnapshot()
        {
            lock (SyncLock)
            {
                EnsureLoadedLocked();
                if (Entries.Count == 0)
                {
                    try
                    {
                        var conf = IniConfigRegistry.GetSection<ICoreConfiguration>();
                        if (conf != null && conf.LastCapturedRegion.Width >= 2 && conf.LastCapturedRegion.Height >= 2)
                        {
                            Entries.Add(conf.LastCapturedRegion);
                        }
                    }
                    catch
                    {
                        // Optional fallback
                    }
                }
                return Entries.ToArray();
            }
        }

        public static void Clear(bool deleteFile = false)
        {
            lock (SyncLock)
            {
                Entries.Clear();
                _loaded = true;
                if (deleteFile)
                {
                    try
                    {
                        if (File.Exists(PersistencePath))
                        {
                            File.Delete(PersistencePath);
                        }
                    }
                    catch
                    {
                        // Ignore cleanup errors
                    }
                }
            }
        }

        private static void EnsureLoadedLocked()
        {
            if (_loaded)
            {
                return;
            }
            _loaded = true;

            try
            {
                string path = PersistencePath;
                if (!File.Exists(path))
                {
                    return;
                }

                foreach (string line in File.ReadAllLines(path))
                {
                    if (Entries.Count >= MaxEntries) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var parts = line.Trim().Split(',');
                    if (parts.Length != 4) continue;

                    if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) &&
                        int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) &&
                        int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) &&
                        w >= 2 && h >= 2)
                    {
                        var rect = new NativeRect(x, y, w, h);
                        if (!Entries.Exists(r => r.X == x && r.Y == y && r.Width == w && r.Height == h))
                        {
                            Entries.Add(rect);
                        }
                    }
                }
            }
            catch
            {
                // Ignore corrupt or inaccessible persistence file
            }
        }

        private static string[] BuildLinesLocked()
        {
            var lines = new string[Entries.Count];
            for (int i = 0; i < Entries.Count; i++)
            {
                var r = Entries[i];
                lines[i] = string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}", r.X, r.Y, r.Width, r.Height);
            }
            return lines;
        }

        private static void WriteLinesSafe(string[] lines)
        {
            lock (FileWriteLock)
            {
                try
                {
                    string path = PersistencePath;
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.WriteAllLines(path, lines);
                }
                catch
                {
                    // Best-effort persistence (e.g. sandboxed test environments)
                }
            }
        }
    }
}
