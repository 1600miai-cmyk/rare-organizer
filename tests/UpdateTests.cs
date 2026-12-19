using System;
using System.IO;

namespace RareOrganizer
{
    internal static class UpdateTests
    {
        private static void Main()
        {
            const string release = "{\"tag_name\":\"v1.3.1\",\"assets\":[{\"name\":\"RareOrganizer-Setup-1.3.1.exe\",\"size\":275968,\"digest\":\"sha256:";
            var old = new Version("1.3.0");
            var current = new Version("1.3.1");
            string json = release + new string('a', 64) + "\"}]}";
            if (Updates.ParseRelease(json, old).Version != current ||
                Updates.ParseRelease(json, current) != null ||
                Updates.ParseRelease(json, new Version("1.4.0")) != null)
                throw new Exception("Incorrect update offer or downgrade.");
            Reject(json.Replace("RareOrganizer-Setup-1.3.1.exe", "unexpected.exe"), old);
            Reject(json.Replace("275968", "0"), old);
            Reject(json.Replace("275968", "999999999"), old);
            Reject(json.Replace("sha256:", "md5:"), old);
            Reject(json.Replace("v1.3.1", "v1.3.1-beta"), old);
            Console.WriteLine("PASS update version, asset identity, size and digest are validated");
        }

        private static void Reject(string json, Version version)
        {
            try { Updates.ParseRelease(json, version); }
            catch (InvalidDataException) { return; }
            throw new Exception("Unverifiable update was accepted.");
        }
    }
}
