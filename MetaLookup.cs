using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace FrameStrip
{
    // Direct file lookups only. Never enumerate the image folder or game cache.
    internal sealed class MetaLookup
    {
        internal readonly string FileName;
        internal readonly int Page;

        private MetaLookup(string fileName, int page)
        {
            FileName = fileName;
            Page = page;
        }

        // Stop as soon as the caller validates one candidate. A stale file must
        // not prevent trying the other supported names or the verified cache.
        internal static IEnumerable<MetaLookup> Candidates(string input, CancellationToken cancel)
        {
            string directory = Path.GetDirectoryName(input);
            string name = Path.GetFileNameWithoutExtension(input);
            string shared = null;
            int page = 0;
            int separator = name.LastIndexOf('_');
            if (separator > 0 && Int32.TryParse(name.Substring(separator + 1), NumberStyles.None,
                CultureInfo.InvariantCulture, out page))
                shared = name.Substring(0, separator);

            // Accept both VPet's name_0.png + name.meta and a manually renamed
            // pair such as walking.png + walking.meta.
            string sidecar = null;
            if (shared != null)
            {
                sidecar = Path.Combine(directory, shared + ".meta");
                if (File.Exists(sidecar)) yield return new MetaLookup(sidecar, page);
            }
            string direct = Path.Combine(directory, name + ".meta");
            if (File.Exists(direct)) yield return new MetaLookup(direct, 0);
            if (File.Exists(input + ".meta")) yield return new MetaLookup(input + ".meta", 0);

            // Only a VPet travel sheet keeping its original filename can cause
            // a lookup outside the directory selected by the user.
            if (shared == null || !name.StartsWith("travel_", StringComparison.OrdinalIgnoreCase)
                || !String.Equals(Path.GetExtension(input), ".png", StringComparison.OrdinalIgnoreCase))
                yield break;
            var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sidecar };
            foreach (string cache in CacheFolders())
            {
                cancel.ThrowIfCancellationRequested();
                string config = Path.Combine(cache, shared + ".meta");
                if (!checkedPaths.Add(config) || !File.Exists(config)) continue;
                string original = Path.Combine(cache, Path.GetFileName(input));
                if (!File.Exists(original)) continue;
                bool same;
                try { same = SameImage(input, original, cancel); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                catch (System.Security.SecurityException) { continue; }
                if (same) yield return new MetaLookup(config, page);
            }
        }

        private static bool SameImage(string input, string original, CancellationToken cancel)
        {
            using (var a = File.OpenRead(input))
            using (var b = File.OpenRead(original))
            {
                if (a.Length != b.Length) return false;
                byte[] x = new byte[65536], y = new byte[x.Length];
                for (;;)
                {
                    cancel.ThrowIfCancellationRequested();
                    int n = a.Read(x, 0, x.Length);
                    if (n == 0) return b.ReadByte() < 0;
                    int got = 0;
                    while (got < n)
                    {
                        int part = b.Read(y, got, n - got);
                        if (part == 0) return false;
                        got += part;
                    }
                    for (int i = 0; i < n; i++) if (x[i] != y[i]) return false;
                }
            }
        }

        private static IEnumerable<string> CacheFolders()
        {
#if VPET
            // The plugin uses only the current host's installation.
            string home = AppContext.BaseDirectory;
            yield return Path.Combine(home, "cache");
            string library = Path.GetDirectoryName(typeof(VPet_Simulator.Windows.Interface.MainPlugin).Assembly.Location);
            if (!String.IsNullOrEmpty(library) && !String.Equals(
                library, Path.TrimEndingDirectorySeparator(home), StringComparison.OrdinalIgnoreCase))
                yield return Path.Combine(library, "cache");
#else
            // The EXE may run outside Steam. Read only installation paths.
            string direct = InstallPath(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1920960", "InstallLocation");
            if (IsDrivePath(direct)) yield return Path.Combine(direct, "cache");

            string steam = InstallPath(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath");
            if (!IsDrivePath(steam)) steam = InstallPath(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            if (!IsDrivePath(steam)) steam = InstallPath(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath");
            if (!IsDrivePath(steam)) yield break;
            steam = steam.Replace('/', '\\').TrimEnd('\\');
            yield return Path.Combine(steam, @"steamapps\common\VPet\cache");
            string index = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            if (!File.Exists(index)) yield break;
            using (var file = new FileStream(index, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(file))
            {
                if (file.Length > 2 * 1024 * 1024) yield break;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.TrimStart().StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase)) continue;
                    string[] fields = line.Split('"');
                    if (fields.Length < 5) continue;
                    string library = fields[3].Replace(@"\\", @"\").Replace('/', '\\').TrimEnd('\\');
                    if (!IsDrivePath(library) || String.Equals(library, steam, StringComparison.OrdinalIgnoreCase)) continue;
                    yield return Path.Combine(library, @"steamapps\common\VPet\cache");
                }
            }
#endif
        }

#if !VPET
        private static string InstallPath(string key, string value)
        {
            try { return Microsoft.Win32.Registry.GetValue(key, value, null) as string; }
            catch (System.Security.SecurityException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { return null; }
        }

        private static bool IsDrivePath(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length >= 3 && Char.IsLetter(path[0])
                && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
        }
#endif
    }
}
