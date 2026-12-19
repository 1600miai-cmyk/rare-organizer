using System;
using System.Collections.Generic;
using System.IO;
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
        internal Watch Watch;
    }

    public sealed class Settings
    {
        public List<Location> Locations { get; set; }

        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rare Organizer");

        internal static Settings Load()
        {
            string file = Path.Combine(DirectoryPath, "settings.json");
            var settings = File.Exists(file) ? new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(file)) : new Settings();
            if (settings == null) throw new InvalidDataException("Settings file is empty.");
            var saved = settings.Locations ?? new List<Location>();
            settings.Locations = Defaults();
            foreach (var item in saved)
            {
                if (item == null || String.IsNullOrWhiteSpace(item.Root) || !Path.IsPathRooted(item.Root)) continue;
                if (item.Custom)
                {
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
            string temporary = file + ".new";
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this));
            if (File.Exists(file)) File.Replace(temporary, file, null);
            else File.Move(temporary, file);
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
