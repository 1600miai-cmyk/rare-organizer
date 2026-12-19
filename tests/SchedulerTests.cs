using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;

namespace RareOrganizer
{
    internal static class SchedulerTests
    {
        [STAThread]
        private static void Main(string[] args)
        {
            string changed = Directory.CreateDirectory(Path.Combine(args[0], "changed")).FullName;
            string quiet = Directory.CreateDirectory(Path.Combine(args[0], "quiet")).FullName;
            var roots = new HashSet<string>(new[] { changed, quiet }, StringComparer.OrdinalIgnoreCase);

            using (var worker = new Worker(() => roots))
            {
                var watches = (Dictionary<string, Watch>)Read(worker, "watches");
                var gate = Read(worker, "gate");
                WaitUntil(() =>
                {
                    lock (gate) return !(bool)Read(worker, "scanning") && watches[changed].Initialized && watches[quiet].Initialized;
                }, "worker establishes both baselines");
                var quietEntries = watches[quiet].Entries;

                string file = Path.Combine(changed, "photo.png");
                string partial = file + ".part";
                File.WriteAllText(partial, "partial");
                File.WriteAllText(file, "placeholder");
                WaitUntil(() =>
                {
                    lock (gate)
                    {
                        Entry entry;
                        var watch = watches[changed];
                        return !(bool)Read(worker, "scanning") && watch.NextScan == Int64.MaxValue
                            && watch.Entries.TryGetValue("photo.png", out entry) && entry.WaitingForDownload;
                    }
                }, "browser placeholder waits for a file-system event without polling");
                File.WriteAllText(partial, "image");
                File.Copy(partial, file, true);
                File.Delete(partial);
                WaitUntil(() => File.Exists(Path.Combine(changed, @"Images\photo.png")),
                    "worker reacts to download completion");
                if (!ReferenceEquals(quietEntries, watches[quiet].Entries))
                    throw new Exception("The worker rescanned the unrelated folder.");
                Console.WriteLine("PASS unrelated folder was not rescanned");
                StopsDuringChanges(worker, roots, Directory.CreateDirectory(Path.Combine(args[0], "busy")).FullName);
            }
        }

        // A file that changes while a folder is switched off must never freeze the app.
        private static void StopsDuringChanges(Worker worker, HashSet<string> roots, string busy)
        {
            const int Rounds = 150;
            bool writing = true;
            var writer = new Thread(() =>
            {
                for (int index = 0; writing; index++) File.WriteAllText(Path.Combine(busy, "file" + index % 20 + ".part"), "change");
            }) { IsBackground = true };
            var switching = new Thread(() =>
            {
                var load = typeof(Worker).GetMethod("LoadSettings", BindingFlags.NonPublic | BindingFlags.Instance);
                for (int round = 0; round < Rounds; round++)
                {
                    roots.Add(busy);
                    load.Invoke(worker, null);
                    Thread.Sleep(20);
                    roots.Remove(busy);
                    load.Invoke(worker, null);
                }
            }) { IsBackground = true };
            writer.Start();
            switching.Start();
            bool finished = switching.Join(30000);
            writing = false;
            if (!finished)
            {
                Console.Error.WriteLine("The worker froze while a folder was switched off.");
                Environment.Exit(1);
            }
            writer.Join();
            Console.WriteLine("PASS switching a folder off during changes never freezes");
        }

        private static object Read(Worker worker, string name)
        {
            return typeof(Worker).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(worker);
        }

        private static void WaitUntil(Func<bool> ready, string description)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(18);
            do
            {
                if (ready())
                {
                    Console.WriteLine("PASS " + description);
                    return;
                }
                Thread.Sleep(50);
            } while (DateTime.UtcNow < deadline);
            throw new Exception(description);
        }
    }
}
