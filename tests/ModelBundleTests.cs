using System;
using System.IO;
using RareOrganizer;

internal static class ModelBundleTests
{
    private static void Require(bool value, string description)
    {
        if (!value) throw new Exception(description);
        Console.WriteLine("PASS " + description);
    }

    private static void Main(string[] args)
    {
        string root = Path.Combine(args[0], "models-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var watch = new Watch(root);
        string packs = Path.Combine(root, "Modèles 3D");
        Organizer.Scan(watch, 0, Console.WriteLine);

        File.WriteAllText(Path.Combine(root, "first.obj"), "mtllib descriptive name.mtl");
        File.WriteAllText(Path.Combine(root, "orphan.mtl"), "newmtl orphan");
        Organizer.Scan(watch, 100, Console.WriteLine);
        Organizer.Scan(watch, 5100, Console.WriteLine);
        Require(File.Exists(Path.Combine(root, "first.obj")) && File.Exists(Path.Combine(root, "orphan.mtl")) &&
            !watch.ModelRetry, "incomplete sets stay put and do not poll at rest");

        string material = Path.Combine(root, "descriptive name.mtl");
        using (var writing = File.Open(material, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            Organizer.Scan(watch, 5200, Console.WriteLine);
            Organizer.Scan(watch, 10200, Console.WriteLine);
            Require(File.Exists(Path.Combine(root, "first.obj")) && File.Exists(material), "a locked material prevents a partial move");
        }
        Organizer.Scan(watch, 15300, Console.WriteLine);
        Require(File.Exists(Path.Combine(packs, @"first\first.obj")) &&
            File.Exists(Path.Combine(packs, @"first\descriptive name.mtl")), "a late material with a different name follows its OBJ");

        File.WriteAllText(Path.Combine(root, "first.obj"), "v 1 3 4");
        File.WriteAllText(Path.Combine(root, "first.mtl"), "newmtl same-stem");
        File.WriteAllText(Path.Combine(root, "sharedA.obj"), @"mtllib ""shared matte.mtl"" shiny.mtl");
        File.WriteAllText(Path.Combine(root, "sharedB.obj"), "mtllib shared matte.mtl");
        File.WriteAllText(Path.Combine(root, "shared matte.mtl"), "newmtl matte");
        File.WriteAllText(Path.Combine(root, "shiny.mtl"), "newmtl shiny");
        Organizer.Scan(watch, 16000, Console.WriteLine);
        Organizer.Scan(watch, 21500, Console.WriteLine);
        Require(File.Exists(Path.Combine(packs, @"first (2)\first.obj")) &&
            File.Exists(Path.Combine(packs, @"first (2)\first.mtl")), "same-name pairs keep original names in a new pack");
        string shared = Path.GetDirectoryName(Directory.GetFiles(packs, "sharedA.obj", SearchOption.AllDirectories)[0]);
        Require(File.Exists(Path.Combine(shared, "sharedB.obj")) && File.Exists(Path.Combine(shared, "shared matte.mtl")) &&
            File.Exists(Path.Combine(shared, "shiny.mtl")), "models sharing materials and multiple references stay together");

        File.WriteAllText(Path.Combine(root, "chain1.obj"), "mtllib one.mtl");
        File.WriteAllText(Path.Combine(root, "chain2.obj"), "mtllib two.mtl");
        File.WriteAllText(Path.Combine(root, "chain3.obj"), "mtllib one.mtl two.mtl");
        File.WriteAllText(Path.Combine(root, "one.mtl"), "newmtl one");
        File.WriteAllText(Path.Combine(root, "two.mtl"), "newmtl two");
        Organizer.Scan(watch, 22000, Console.WriteLine);
        Organizer.Scan(watch, 27000, Console.WriteLine);
        Require(Directory.GetFiles(Path.Combine(packs, "chain1")).Length == 5, "models linked through another model stay together");
        watch.Stop();
    }
}
