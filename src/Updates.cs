using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace RareOrganizer
{
    internal static class Updates
    {
        private const string Repo = "1600miai-cmyk/rare-organizer";
        private const int MaximumInstallerSize = 16 * 1024 * 1024;
        internal static readonly Version CurrentVersion = Version.Parse(Assembly.GetExecutingAssembly().GetName().Version.ToString(3));

        public sealed class Asset
        {
            public string name { get; set; }
            public long size { get; set; }
            public string digest { get; set; }
        }

        public sealed class Release
        {
            public string tag_name { get; set; }
            public Asset[] assets { get; set; }
            internal Version Version;
            internal Asset Installer;
        }

        internal static Release Latest()
        {
            var request = Request("https://api.github.com/repos/" + Repo + "/releases/latest");
            request.Accept = "application/vnd.github+json";
            request.AllowAutoRedirect = false;
            try
            {
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                    return ParseRelease(reader.ReadToEnd(), CurrentVersion);
            }
            catch (WebException error)
            {
                using (var response = error.Response as HttpWebResponse)
                    if (response != null && response.StatusCode == HttpStatusCode.NotFound)
                        throw new IOException("No GitHub release is available yet.");
                throw;
            }
        }

        internal static Release ParseRelease(string json, Version current)
        {
            var release = new JavaScriptSerializer().Deserialize<Release>(json);
            Version version;
            if (release == null || String.IsNullOrEmpty(release.tag_name) || !release.tag_name.StartsWith("v", StringComparison.Ordinal)
                || !Version.TryParse(release.tag_name.Substring(1), out version) || version.Build < 0 || version.Revision != -1
                || release.tag_name != "v" + version)
                throw new InvalidDataException("Unsupported GitHub release version.");
            if (version <= current) return null;
            string name = "RareOrganizer-Setup-" + version + ".exe";
            var asset = (release.assets ?? new Asset[0]).FirstOrDefault(item => item != null && item.name == name);
            if (asset == null || asset.size <= 0 || asset.size > MaximumInstallerSize
                || !Regex.IsMatch(asset.digest ?? "", @"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("This GitHub release does not have a verifiable installer.");
            release.Version = version;
            release.Installer = asset;
            return release;
        }

        private static HttpWebRequest Request(string url)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var request = WebRequest.CreateHttp(url);
            request.UserAgent = "RareOrganizer/" + CurrentVersion;
            request.Timeout = request.ReadWriteTimeout = 20000;
            return request;
        }

        internal sealed class Package : IDisposable
        {
            private readonly string path;
            private FileStream verified;
            private bool launched;

            internal Package(Release release)
            {
                var asset = release.Installer;
                string folder = Path.Combine(Path.GetTempPath(), "RareOrganizer-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                path = Path.Combine(folder, asset.name);
                try
                {
                    var request = Request("https://github.com/" + Repo + "/releases/download/" + release.tag_name + "/" + asset.name);
                    using (var response = request.GetResponse())
                    {
                        var uri = response.ResponseUri;
                        if (uri.Scheme != Uri.UriSchemeHttps || (uri.Host != "github.com" &&
                            !uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidDataException("Unexpected GitHub download location.");

                        using (var input = response.GetResponseStream())
                        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            var buffer = new byte[32768];
                            int count;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                if (output.Position + count > asset.size) throw new InvalidDataException("Unexpected installer size.");
                                output.Write(buffer, 0, count);
                            }
                            if (output.Position != asset.size) throw new InvalidDataException("Incomplete installer download.");
                        }
                    }

                    verified = File.OpenRead(path);
                    using (var hash = SHA256.Create())
                    {
                        string digest = "sha256:" + BitConverter.ToString(hash.ComputeHash(verified)).Replace("-", "");
                        if (!String.Equals(digest, asset.digest, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Installer verification failed.");
                    }
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            internal void Launch()
            {
                int pid;
                using (var current = Process.GetCurrentProcess()) pid = current.Id;
                var info = new ProcessStartInfo(path, "/S /UPDATEPID=" + pid)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(path)
                };
                using (var setup = Process.Start(info))
                {
                    if (setup == null) throw new IOException("Couldn't start the verified installer.");
                    launched = true;
                }
            }

            public void Dispose()
            {
                if (verified != null) verified.Dispose();
                if (launched) return;
                try
                {
                    File.Delete(path);
                    Directory.Delete(Path.GetDirectoryName(path));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
