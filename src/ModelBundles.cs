using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RareOrganizer
{
    internal static class ModelBundles
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        private const string Category = "Modèles 3D";

        private sealed class Model
        {
            internal readonly FileInfo File;
            internal readonly string[] Materials;

            internal Model(FileInfo file, string[] materials)
            {
                File = file;
                Materials = materials;
            }
        }

        internal static bool IsModel(string extension)
        {
            return Names.Equals(extension, ".obj") || Names.Equals(extension, ".mtl");
        }

        internal static bool Sort(Watch watch, List<FileInfo> files, Dictionary<string, Entry> entries, long now, Action<string> log)
        {
            if (!files.Any(file => entries[file.Name].Pending)) return false;

            bool retry = false;
            bool newMaterial = files.Any(file => Names.Equals(file.Extension, ".mtl") && entries[file.Name].Pending);
            var materials = files.Where(file => Names.Equals(file.Extension, ".mtl")).ToDictionary(file => file.Name, Names);
            var models = new List<Model>();
            foreach (var file in files.Where(file => Names.Equals(file.Extension, ".obj")))
            {
                var entry = entries[file.Name];
                if (now - entry.StableSince < Organizer.SettleMilliseconds)
                {
                    retry |= entry.Pending || newMaterial;
                    continue;
                }

                try
                {
                    if (entry.Materials == null)
                    {
                        using (var input = OpenStable(file, entry))
                        {
                            if (input == null)
                            {
                                retry |= entry.Pending || newMaterial;
                                continue;
                            }
                            entry.Materials = ReadMaterials(file, input);
                        }
                    }
                    if (entry.Materials.Length != 0) models.Add(new Model(file, entry.Materials));
                }
                catch (IOException) { retry |= entry.Pending || newMaterial; }
                catch (UnauthorizedAccessException error)
                {
                    Organizer.ReportError(file, entry, error, log);
                }
            }

            // An OBJ still being written may reference a material needed by a complete model.
            if (retry) return true;

            var users = models.SelectMany(model => model.Materials, (model, name) => new { model, name })
                .ToLookup(use => use.name, use => use.model, Names);
            var grouped = new HashSet<Model>();
            foreach (var first in models)
            {
                if (!grouped.Add(first)) continue;
                var members = new List<Model> { first };
                var libraries = new HashSet<string>(Names);
                for (int index = 0; index < members.Count; index++)
                    foreach (string name in members[index].Materials)
                        if (libraries.Add(name)) members.AddRange(users[name].Where(grouped.Add));

                if (!libraries.All(materials.ContainsKey)) continue;
                var group = members.Select(model => model.File).Concat(libraries.Select(name => materials[name])).ToList();
                if (!group.Any(file => entries[file.Name].Pending)) continue;
                if (group.Any(file => now - entries[file.Name].StableSince < Organizer.SettleMilliseconds))
                {
                    retry = true;
                    continue;
                }

                if (MoveTogether(watch, group, entries, log))
                {
                    foreach (var file in group) entries.Remove(file.Name);
                }
                else retry = true;
            }

            return retry;
        }

        private static string[] ReadMaterials(FileInfo file, Stream input)
        {
            var names = new HashSet<string>(Names);
            var token = new Regex(@"\G\s*(?:""([^""]+)""|(.+?\.mtl))(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            using (var reader = new StreamReader(input, System.Text.Encoding.UTF8, true, 16384, true))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.TrimStart();
                    if (line.Length <= 6 || !line.StartsWith("mtllib", StringComparison.OrdinalIgnoreCase) || !Char.IsWhiteSpace(line[6]))
                        continue;
                    string remainder = line.Substring(7).Split('#')[0].Trim();
                    for (int offset = 0; offset < remainder.Length;)
                    {
                        Match part = token.Match(remainder, offset);
                        if (!part.Success) return new string[0];
                        string name = (part.Groups[1].Success ? part.Groups[1].Value : part.Groups[2].Value).Trim();
                        if (name.StartsWith("./", StringComparison.Ordinal) || name.StartsWith(@".\", StringComparison.Ordinal))
                            name = name.Substring(2);
                        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !name.EndsWith(".mtl", StringComparison.OrdinalIgnoreCase))
                            return new string[0];
                        names.Add(name);
                        offset += part.Length;
                    }
                }
            }

            if (names.Count == 0) names.Add(Path.GetFileNameWithoutExtension(file.Name) + ".mtl");
            return names.ToArray();
        }

        private static FileStream OpenStable(FileInfo file, Entry entry)
        {
            var stream = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            try
            {
                file.Refresh();
                if (entry.Matches(file) && Organizer.IsSortable(file)) return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }

            stream.Dispose();
            return null;
        }

        private static bool MoveTogether(Watch watch, List<FileInfo> group, Dictionary<string, Entry> entries, Action<string> log)
        {
            var leases = new List<FileStream>();
            try
            {
                foreach (var file in group)
                {
                    var lease = OpenStable(file, entries[file.Name]);
                    if (lease == null) return false;
                    leases.Add(lease);
                }

                lock (watch.Gate)
                {
                    if (!watch.Enabled) return false;
                    string folder = Path.Combine(watch.Root, Category);
                    Directory.CreateDirectory(folder);
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("The model destination is a link.");

                    PublishPack(group, folder, leases);
                    return true;
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                Organizer.ReportError(group[0], entries[group[0].Name], error, log);
                return false;
            }
            finally
            {
                foreach (var lease in leases) lease.Dispose();
            }
        }

        private static void PublishPack(List<FileInfo> group, string folder, List<FileStream> leases)
        {
            string pending = Path.Combine(folder, ".packing-" + Guid.NewGuid().ToString("N"));
            string stem = Path.GetFileNameWithoutExtension(group[0].Name);
            Directory.CreateDirectory(pending);
            var moved = new List<FileInfo>();
            try
            {
                foreach (var file in group)
                {
                    File.Move(file.FullName, Path.Combine(pending, file.Name));
                    moved.Add(file);
                }

                foreach (var lease in leases) lease.Dispose();
                leases.Clear();

                for (int suffix = 1; ; suffix++)
                {
                    string name = suffix == 1 ? stem : stem + " (" + suffix + ")";
                    string target = Path.Combine(folder, name);
                    if (Directory.Exists(target) || File.Exists(target)) continue;
                    try
                    {
                        Directory.Move(pending, target);
                        return;
                    }
                    catch (IOException)
                    {
                        if (!Directory.Exists(target) && !File.Exists(target)) throw;
                    }
                }
            }
            catch
            {
                foreach (var file in moved)
                {
                    try { File.Move(Path.Combine(pending, file.Name), file.FullName); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                try { Directory.Delete(pending); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }
}
