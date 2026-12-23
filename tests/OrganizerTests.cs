using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using RareOrganizer;

internal static class Tests
{
    private static void Require(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    private static void Main(string[] args)
    {
        var root = Path.Combine(args[0], Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var watch = new Watch(root);
        var activity = new List<string>();
        using (var changed = new AutoResetEvent(false))
        {
            string eventsRoot = Path.Combine(root, "watcher");
            Directory.CreateDirectory(eventsRoot);
            var eventsWatch = new Watch(eventsRoot);
            string partial = Path.Combine(eventsRoot, "video.mp4.part");
            File.WriteAllText(partial, "started");
            Require(eventsWatch.Listen(() => changed.Set()), "Windows watcher starts");
            File.AppendAllText(partial, "progress");
            Require(!changed.WaitOne(500), "a download in progress does not wake the app");
            File.Delete(partial);
            Require(changed.WaitOne(2000), "the end of a download wakes the app");
            File.WriteAllText(Path.Combine(eventsRoot, "signal.txt"), "event");
            Require(changed.WaitOne(2000), "Windows reports file changes");
            eventsWatch.Stop();
            File.WriteAllText(Path.Combine(root, "existing.png"), "prior");
            Directory.CreateDirectory(Path.Combine(root, "Images"));
            File.WriteAllText(Path.Combine(root, "Images", "new.png"), "original");
            Organizer.Scan(watch, 0, activity.Add);
            File.WriteAllText(Path.Combine(root, "new.png"), "new");
            File.WriteAllText(Path.Combine(root, "song.mp3"), "audio");
            File.WriteAllText(Path.Combine(root, "files.zip"), "zip");
            File.WriteAllText(Path.Combine(root, "tool.exe"), "exe");
            File.WriteAllText(Path.Combine(root, "ToolSetup.exe"), "setup");
            File.WriteAllText(Path.Combine(root, "tool.msi"), "msi");
            File.WriteAllText(Path.Combine(root, "some.unknown"), "unknown");
            File.WriteAllText(Path.Combine(root, "readme"), "none");
            File.WriteAllText(Path.Combine(root, "App.lnk"), "shortcut");
            File.WriteAllText(Path.Combine(root, "Game.url"), "shortcut");
            File.WriteAllText(Path.Combine(root, "video.mp4.crdownload"), "partial");
            File.WriteAllText(Path.Combine(root, "firefox.pdf"), "");
            File.WriteAllText(Path.Combine(root, "firefox.pdf.part"), "partial");
            var locked = Path.Combine(root, "locked.wav");
            using (File.Open(locked, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                Organizer.Scan(watch, 100, activity.Add);
                Require(watch.RetryDelay(100) == 4500, "the next scan is due when the new files have settled");
                Organizer.Scan(watch, 4500, activity.Add);
                Require(File.Exists(Path.Combine(root, "new.png")), "waits for a stable file");
                Organizer.Scan(watch, 4900, activity.Add);
                Require(File.Exists(locked), "does not move an open writer");
                Require(watch.RetryDelay(4900) == 1500 && watch.RetryDelay(20100) == 5000 && watch.RetryDelay(9000000) == 10000,
                    "a file in use is retried less and less often");
                Require(File.Exists(Path.Combine(root, "firefox.pdf")), "does not move Firefox placeholder");
            }

            Require(File.Exists(Path.Combine(root, "existing.png")), "existing file untouched");
            Require(File.ReadAllText(Path.Combine(root, "Images", "new.png")) == "original", "existing destination is preserved");
            Require(File.ReadAllText(Path.Combine(root, "Images", "new (2).png")) == "new", "duplicates get a unique name");
            foreach (string name in new[] { @"Audio\song.mp3", @"Zip\files.zip", @".exe\tool.exe", @"Installeur\ToolSetup.exe",
                @"Installeur\tool.msi", @".unknown\some.unknown", @"Sans extension\readme" })
                Require(File.Exists(Path.Combine(root, name)), "category " + name);
            Require(File.Exists(Path.Combine(root, "App.lnk")) && File.Exists(Path.Combine(root, "Game.url")), "shortcuts stay where they are");
            Require(File.Exists(Path.Combine(root, "video.mp4.crdownload")), "download temporary file is skipped");

            File.Move(Path.Combine(root, "video.mp4.crdownload"), Path.Combine(root, "video.mp4"));
            Organizer.Scan(watch, 6500, activity.Add);
            Organizer.Scan(watch, 12000, activity.Add);
            Require(!File.Exists(locked), "retries when a writer releases the file");
            Require(watch.RetryDelay(12000) == 0, "nothing is scheduled once everything is sorted");
            Require(Directory.GetFiles(root, "video.mp4", SearchOption.AllDirectories).Length == 1 &&
                !File.Exists(Path.Combine(root, "video.mp4")), "sorts after download rename");

            watch.QueueExisting();
            Organizer.Scan(watch, 13000, activity.Add);
            Organizer.Scan(watch, 18000, activity.Add);
            Require(File.Exists(Path.Combine(root, "Images", "existing.png")), "sort existing is explicit");

            File.WriteAllText(Path.Combine(root, "stopped.jpg"), "stopped");
            Organizer.Scan(watch, 19000, activity.Add);
            watch.Stop();
            Organizer.Scan(watch, 25000, activity.Add);
            Require(File.Exists(Path.Combine(root, "stopped.jpg")), "disabling cancels pending moves");
        }
    }
}
