using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace RareOrganizer
{
    public sealed class Location
    {
        public string Name { get; set; }
        public string Root { get; set; }
        public bool Enabled { get; set; }
        public bool Custom { get; set; }
    }

    public sealed class Settings
    {
        public List<Location> Locations { get; set; }

        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rare Organizer");

        internal static Settings Load()
        {
            return ResolveLocations(ReadSaved());
        }

        internal static HashSet<string> EnabledRoots()
        {
            var saved = ReadSaved();
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!saved.Any(item => item != null && item.Enabled)) return roots;
            foreach (var item in ResolveLocations(saved).Locations)
                if (item.Enabled) roots.Add(NormalizeRoot(item.Root));
            roots.Remove(null);
            return roots;
        }

        private static List<Location> ReadSaved()
        {
            string file = Path.Combine(DirectoryPath, "settings.json");
            if (!File.Exists(file)) return new List<Location>();
            Settings settings;
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var reader = new StreamReader(input))
                settings = new JavaScriptSerializer().Deserialize<Settings>(reader.ReadToEnd());
            if (settings == null) throw new InvalidDataException("Settings file is empty.");
            return settings.Locations ?? new List<Location>();
        }

        private static Settings ResolveLocations(List<Location> saved)
        {
            var settings = CreateDefault();
            foreach (var item in saved)
            {
                if (item == null) continue;
                if (item.Custom)
                {
                    item.Root = NormalizeRoot(item.Root);
                    if (item.Root == null) continue;
                    if (String.IsNullOrWhiteSpace(item.Name)) item.Name = new DirectoryInfo(item.Root).Name;
                    if (!settings.Locations.Exists(location => SamePath(location.Root, item.Root))) settings.Locations.Add(item);
                }
                else
                {
                    var matched = settings.Locations.Find(location => location.Name == item.Name);
                    if (matched != null) matched.Enabled = item.Enabled;
                }
            }
            return settings;
        }

        internal void Save()
        {
            Directory.CreateDirectory(DirectoryPath);
            string file = Path.Combine(DirectoryPath, "settings.json");
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".new";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this));
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static Settings CreateDefault()
        {
            return new Settings { Locations = Defaults() };
        }

        internal void BackupUnreadableFile()
        {
            string file = Path.Combine(DirectoryPath, "settings.json");
            if (File.Exists(file)) File.Copy(file, file + ".backup-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
        }

        internal static bool SamePath(string left, string right)
        {
            return String.Equals(left.TrimEnd('\\', '/'), right.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeRoot(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            try
            {
                string root = Path.GetPathRoot(path);
                if (String.IsNullOrEmpty(root) || root.Length < 3) return null;
                string full = Path.GetFullPath(path);
                return full.Length > root.Length ? full.TrimEnd('\\', '/') : full;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        private static List<Location> Defaults()
        {
            return new List<Location>
            {
                KnownFolder("Downloads", "374DE290-123F-4565-9164-39C4925E467B", null),
                KnownFolder("Desktop", "B4BFCC3A-DB2C-424C-B029-7FE99A87C641", Environment.SpecialFolder.DesktopDirectory),
                KnownFolder("Videos", "18989B1D-99B5-455B-841C-AB7C74E4DDFC", Environment.SpecialFolder.MyVideos),
                KnownFolder("Pictures", "33E28130-4E1E-4676-835A-98395C3BC3BB", Environment.SpecialFolder.MyPictures),
                KnownFolder("Music", "4BD8D571-6D19-48D3-BE97-422220080E43", Environment.SpecialFolder.MyMusic),
                KnownFolder("Documents", "FDD39AD0-238F-46AF-ADB4-6C85480369C7", Environment.SpecialFolder.MyDocuments)
            };
        }

        private static Location KnownFolder(string name, string id, Environment.SpecialFolder? fallback)
        {
            Guid guid = new Guid(id);
            IntPtr address;
            string root;
            try
            {
                root = SHGetKnownFolderPath(ref guid, 0x4000, IntPtr.Zero, out address) == 0
                    ? Marshal.PtrToStringUni(address) : null;
                Marshal.FreeCoTaskMem(address);
            }
            catch (ExternalException) { root = null; }
            if (String.IsNullOrWhiteSpace(root) && fallback.HasValue) root = Environment.GetFolderPath(fallback.Value);
            if (String.IsNullOrWhiteSpace(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name);
            return new Location { Name = name, Root = root };
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }
}
