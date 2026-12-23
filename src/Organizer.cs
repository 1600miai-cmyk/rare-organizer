using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RareOrganizer
{
    internal sealed class Watch
    {
        internal readonly string Root;
        internal readonly object Gate = new object();
        internal bool Enabled = true;
        internal bool IncludeExisting;
        internal bool Initialized;
        internal string ScanError;
        internal bool ModelRetry;
        internal long NextScan = Int64.MaxValue;
        private FileSystemWatcher notifier;
        private bool listenerFailed;
        internal HashSet<string> ChangedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        internal Watch(string root)
        {
            Root = root;
        }

        // Windows' watcher waits for the event it is raising before it closes, and that event waits for our locks:
        // closing it while holding one would freeze the app. Every Dispose below is outside the lock.
        internal void Stop()
        {
            lock (Gate) Enabled = false;
            ResetListener();
        }

        internal bool Listen(Action wake)
        {
            bool failed;
            lock (Gate)
            {
                failed = listenerFailed;
                listenerFailed = false;
            }
            if (failed) ResetListener();
            if (Start(wake)) return true;
            ResetListener();
            return false;
        }

        private bool Start(Action wake)
        {
            lock (Gate)
            {
                if (!Enabled || notifier != null) return true;
                try
                {
                    notifier = new FileSystemWatcher(Root);
                    notifier.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
                    notifier.Created += (sender, args) => RecordChange(args.Name, wake);
                    notifier.Deleted += (sender, args) => { if (Organizer.IsPartial(args.Name)) wake(); };
                    notifier.Changed += (sender, args) => { if (!Organizer.IsPartial(args.Name)) RecordChange(args.Name, wake); };
                    notifier.Renamed += (sender, args) => RecordChange(args.Name, wake);
                    notifier.Error += (sender, args) =>
                    {
                        if (!(args.GetException() is InternalBufferOverflowException))
                        {
                            lock (Gate)
                                if (ReferenceEquals(sender, notifier)) listenerFailed = true;
                        }
                        wake();
                    };
                    notifier.EnableRaisingEvents = true;
                    return true;
                }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is UnauthorizedAccessException) && !(error is ArgumentException)) throw;
                    return false;
                }
            }
        }

        private void RecordChange(string name, Action wake)
        {
            lock (Gate)
            {
                if (!Enabled) return;
                ChangedNames.Add(name);
            }
            wake();
        }

        internal void ResetListener()
        {
            FileSystemWatcher old;
            lock (Gate)
            {
                old = notifier;
                notifier = null;
            }
            if (old != null) old.Dispose();
        }

        internal void QueueExisting()
        {
            lock (Gate) IncludeExisting = true;
        }

        // Milliseconds until a scan can move something, or 0 when only a file-system event can change that.
        internal int RetryDelay(long now)
        {
            long delay = Int64.MaxValue;
            foreach (var entry in Entries.Values)
                if (entry.IsModel ? ModelRetry : entry.Pending && !entry.WaitingForDownload)
                    delay = Math.Min(delay, entry.RetryDelay(now));
            return delay == Int64.MaxValue ? 0 : (int)delay;
        }
    }

    internal sealed class Entry
    {
        internal readonly long Length;
        internal readonly DateTime Modified;
        internal readonly DateTime Created;
        internal long StableSince;
        internal bool Pending;
        internal bool WaitingForDownload;
        internal readonly bool IsModel;
        internal string[] Materials;
        internal string Error;

        internal Entry(FileInfo file, long now, bool pending)
        {
            Length = file.Length;
            Modified = file.LastWriteTimeUtc;
            Created = file.CreationTimeUtc;
            StableSince = now;
            Pending = pending;
            IsModel = ModelBundles.IsModel(file.Extension);
        }

        internal bool Matches(FileInfo file)
        {
            return file.Exists && Length == file.Length && Modified == file.LastWriteTimeUtc && Created == file.CreationTimeUtc;
        }

        // A settling file is due when it has settled. One still in use is retried less and less often.
        internal long RetryDelay(long now)
        {
            long age = now - StableSince;
            if (age < Organizer.SettleMilliseconds) return Organizer.SettleMilliseconds - age;
            return Math.Max(Organizer.FirstRetryMilliseconds, Math.Min(age / 4, Organizer.LastRetryMilliseconds));
        }
    }

    internal static class Organizer
    {
        internal const int SettleMilliseconds = 4500;
        internal const int FirstRetryMilliseconds = 1500;
        internal const int LastRetryMilliseconds = 3000;
        internal const int UnavailableFolderMilliseconds = 10000;
        private const FileAttributes Excluded = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
        private static readonly Dictionary<string, string> Categories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> PartialExtensions = new HashSet<string>(
            new[] { ".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp", ".temp", ".filepart", ".aria2", ".!qb", ".!ut" },
            StringComparer.OrdinalIgnoreCase);

        // Moving a shortcut breaks the desktop, and the app that made it could no longer remove it.
        private static readonly HashSet<string> ShortcutExtensions = new HashSet<string>(
            new[] { ".lnk", ".url", ".appref-ms" }, StringComparer.OrdinalIgnoreCase);

        static Organizer()
        {
            Add("Images", "jpg jpeg png gif webp bmp tiff tif heic heif avif svg ico jxl dng cr2 cr3 nef arw raw psd");
            Add("Audio", "mp3 wav flac aac m4a ogg opus wma aiff aif mid midi alac mka");
            Add("Vidéos", "mp4 mkv mov avi webm wmv m4v mpeg mpg m2ts ts flv 3gp vob");
            Add("Documents", "pdf doc docx odt rtf txt md xls xlsx ods csv tsv ppt pptx odp epub mobi azw3 pages numbers key");
            Add("Installeur", "msi msp msix msixbundle appx appxbundle appinstaller");
            Add("Zip", "zip");
            Add("Archives", "7z rar tar gz bz2 xz zst tgz tbz tbz2 txz cab");
        }

        private static void Add(string category, string extensions)
        {
            foreach (string extension in extensions.Split(' ')) Categories.Add("." + extension, category);
        }

        private static bool IsInstallerToken(string value)
        {
            return value == "install" || value == "webinstall"
                || value.StartsWith("setup", StringComparison.Ordinal)
                || value.EndsWith("setup", StringComparison.Ordinal)
                || value.EndsWith("installer", StringComparison.Ordinal);
        }

        internal static string Category(string name, string description)
        {
            string extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension.Length == 0 || extension.Length == name.Length) return "Sans extension";
            string mapped;
            if (Categories.TryGetValue(extension, out mapped)) return mapped;
            if (extension == ".exe")
            {
                var tokens = Regex.Matches((Path.GetFileNameWithoutExtension(name) + " " + description).ToLowerInvariant(), "[a-z]+");
                return tokens.Cast<Match>().Any(token => IsInstallerToken(token.Value)) ? "Installeur" : ".exe";
            }

            return extension;
        }

        // Path.GetExtension throws on names Windows itself accepts, which would end the process from a watcher event.
        internal static bool IsPartial(string name)
        {
            int dot = name == null ? -1 : name.LastIndexOf('.');
            return dot >= 0 && PartialExtensions.Contains(name.Substring(dot));
        }

        internal static bool IsSortable(FileInfo file)
        {
            return !file.Name.StartsWith("~$", StringComparison.Ordinal) && !PartialExtensions.Contains(file.Extension)
                && !ShortcutExtensions.Contains(file.Extension)
                && (file.Attributes & Excluded) == 0;
        }

        internal static void Scan(Watch watch, long now, Action<string> log)
        {
            bool includeExisting;
            HashSet<string> changes;
            lock (watch.Gate)
            {
                if (!watch.Enabled) return;
                includeExisting = watch.IncludeExisting;
                watch.IncludeExisting = false;
                changes = watch.ChangedNames;
                watch.ChangedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            try
            {
                var files = new DirectoryInfo(watch.Root).GetFiles();
                var downloading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                    if (PartialExtensions.Contains(file.Extension))
                        downloading.Add(Path.GetFileNameWithoutExtension(file.Name));
                var next = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                List<FileInfo> models = null;
                foreach (var file in files)
                {
                    try
                    {
                        if (!IsSortable(file)) continue;
                        bool changed = changes.Contains(file.Name);
                        Entry entry;
                        if (!watch.Entries.TryGetValue(file.Name, out entry) || !entry.Matches(file))
                            entry = new Entry(file, now, watch.Initialized || includeExisting || changed);
                        else if (changed || (includeExisting && !entry.Pending))
                        {
                            entry.Pending = true;
                            entry.StableSince = now;
                            entry.Materials = null;
                        }

                        next.Add(file.Name, entry);
                        if ((entry.Pending || entry.IsModel) && downloading.Contains(file.Name))
                        {
                            entry.WaitingForDownload = true;
                            continue;
                        }
                        if (entry.WaitingForDownload)
                        {
                            entry.WaitingForDownload = false;
                            entry.StableSince = now;
                        }

                        if (entry.IsModel)
                        {
                            if (models == null) models = new List<FileInfo>();
                            models.Add(file);
                            continue;
                        }

                        if (entry.Pending && now - entry.StableSince >= SettleMilliseconds && TryMove(watch, file, entry, log))
                            next.Remove(file.Name);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }

                watch.ModelRetry = models != null && ModelBundles.Sort(watch, models, next, now, log);
                watch.Entries = next;
                watch.Initialized = true;
                watch.ScanError = null;
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                if (includeExisting) watch.QueueExisting();
                lock (watch.Gate) watch.ChangedNames.UnionWith(changes);
                if (watch.ScanError != error.Message)
                {
                    watch.ScanError = error.Message;
                    log("Folder unavailable: " + watch.Root + " · " + error.Message);
                }
            }
        }

        private static bool TryMove(Watch watch, FileInfo file, Entry entry, Action<string> log)
        {
            bool fileOpened = false;
            try
            {
                using (File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    fileOpened = true;
                    file.Refresh();
                    if (!entry.Matches(file) || !IsSortable(file)) return false;

                    string description = "";
                    if (file.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        try { description = System.Diagnostics.FileVersionInfo.GetVersionInfo(file.FullName).FileDescription ?? ""; }
                        catch (Exception error)
                        {
                            if (!(error is System.ComponentModel.Win32Exception) && !(error is IOException)
                                && !(error is UnauthorizedAccessException)) throw;
                        }
                    }

                    string category = Category(file.Name, description);
                    lock (watch.Gate)
                    {
                        if (!watch.Enabled) return false;
                        MoveWithoutReplacing(file, DestinationFolder(watch.Root, category));
                        return true;
                    }
                }
            }
            catch (IOException error)
            {
                int code = error.HResult & 0xffff;
                if (!fileOpened && (code == 2 || code == 3 || code == 32 || code == 33)) return false;
                ReportError(file, entry, error, log);
            }
            catch (UnauthorizedAccessException error)
            {
                ReportError(file, entry, error, log);
            }

            return false;
        }

        internal static string DestinationFolder(string root, string category)
        {
            var folder = new DirectoryInfo(Path.Combine(root, category));
            if (!folder.Exists)
            {
                folder.Create();
                folder.Refresh();
            }
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("The destination is a link.");
            return folder.FullName;
        }

        internal static void ReportError(FileInfo file, Entry entry, Exception error, Action<string> log)
        {
            if (entry.Error == error.Message) return;
            entry.Error = error.Message;
            log("Couldn't move " + file.Name + ": " + error.Message);
        }

        private static void MoveWithoutReplacing(FileInfo file, string folder)
        {
            string stem = Path.GetFileNameWithoutExtension(file.Name);
            for (int index = 1; ; index++)
            {
                string name = index == 1 ? file.Name : stem + " (" + index + ")" + file.Extension;
                string destination = Path.Combine(folder, name);
                try
                {
                    File.Move(file.FullName, destination);
                    return;
                }
                catch (IOException)
                {
                    if (!File.Exists(destination) && !Directory.Exists(destination)) throw;
                }
                catch (UnauthorizedAccessException)
                {
                    if (!Directory.Exists(destination)) throw;
                }
            }
        }
    }
}
