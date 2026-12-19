using System;
using System.IO;
using RareOrganizer;

internal static class TopLevelTests
{
    private static void Main(string[] args)
    {
        string root = Path.Combine(args[0], "top-level-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var images = Directory.CreateDirectory(Path.Combine(root, "Images"));
        var existing = Directory.CreateDirectory(Path.Combine(root, "Projets"));
        string inside = Path.Combine(existing.FullName, "inside.png");
        string past = Path.Combine(root, "past.png");
        File.WriteAllText(inside, "nested");
        File.WriteAllText(past, "past");

        var watch = new Watch(root);
        Organizer.Scan(watch, 0, Console.WriteLine);
        File.WriteAllText(Path.Combine(root, "added.png"), "added");
        File.WriteAllText(Path.Combine(existing.FullName, "new-inside.png"), "nested-new");
        Organizer.Scan(watch, 100, Console.WriteLine);
        Organizer.Scan(watch, 5000, Console.WriteLine);
        if (!File.Exists(Path.Combine(images.FullName, "added.png")) || !File.Exists(past))
            throw new Exception("Automatic mode should move only the newly added top-level file.");

        watch.QueueExisting();
        Organizer.Scan(watch, 5100, Console.WriteLine);
        Organizer.Scan(watch, 10000, Console.WriteLine);
        if (!File.Exists(Path.Combine(images.FullName, "past.png")) ||
            File.ReadAllText(inside) != "nested" || !File.Exists(Path.Combine(existing.FullName, "new-inside.png")) ||
            Directory.GetFiles(existing.FullName).Length != 2)
            throw new Exception("Sort existing mode must reuse Images and preserve existing subfolders.");
        Console.WriteLine("PASS: both modes sort top-level files only and reuse existing category folders.");
        watch.Stop();
    }
}
