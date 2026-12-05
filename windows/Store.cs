using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace LanShare
{
    public class Config
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Folder { get; set; }
        public int Port { get; set; }
    }

    public class Peer
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public string Token { get; set; }
        public string Platform { get; set; }
        public long PairedAt { get; set; }
    }

    public static class Store
    {
        public static readonly string Dir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare");
        public static string ConfigPath { get { return Path.Combine(Dir, "config.json"); } }
        public static string PeersPath { get { return Path.Combine(Dir, "peers.json"); } }

        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer();

        public static Config LoadConfig()
        {
            Config c = null;
            try
            {
                if (File.Exists(ConfigPath))
                    c = Ser.Deserialize<Config>(File.ReadAllText(ConfigPath, Encoding.UTF8));
            }
            catch { }
            if (c == null) c = new Config();
            if (string.IsNullOrEmpty(c.Id)) c.Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            if (string.IsNullOrEmpty(c.Name)) c.Name = Environment.MachineName;
            if (string.IsNullOrEmpty(c.Folder))
                c.Folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "LanShare");
            if (c.Port <= 0) c.Port = 8686;
            try { Directory.CreateDirectory(c.Folder); } catch { }
            return c;
        }

        public static void SaveConfig(Config c)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(ConfigPath, Ser.Serialize(c), Encoding.UTF8);
            }
            catch { }
        }

        public static List<Peer> LoadPeers()
        {
            try
            {
                if (!File.Exists(PeersPath)) return new List<Peer>();
                var list = Ser.Deserialize<List<Peer>>(File.ReadAllText(PeersPath, Encoding.UTF8));
                return list ?? new List<Peer>();
            }
            catch { return new List<Peer>(); }
        }

        /// 配对只在本次运行内有效：不落盘，避免在磁盘留下长期凭证
        public static void SavePeers(List<Peer> peers)
        {
        }
    }

    public static class Util
    {
        public static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
        }

        /// 把相对路径安全地拼到根目录下，越界直接拒绝
        public static string SafeJoin(string root, string rel)
        {
            var clean = (rel ?? "").Replace('/', '\\').TrimStart('\\');
            var full = Path.GetFullPath(Path.Combine(root, clean));
            var baseFull = Path.GetFullPath(root);
            if (full != baseFull &&
                !full.StartsWith(baseFull.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("非法路径: " + rel);
            return full;
        }

        /// 多网卡：从对方给出的 IP 列表里挑一个和来源地址最接近的
        public static string PickHost(List<string> candidates, string fromIp)
        {
            if (candidates == null || candidates.Count == 0) return fromIp;
            var fromParts = fromIp.Split('.');
            string best = null;
            int bestScore = -1;
            foreach (var ip in candidates)
            {
                var parts = ip.Split('.');
                if (parts.Length != 4) continue;
                int score = 0;
                for (int i = 0; i < 4; i++)
                {
                    if (i < fromParts.Length && parts[i] == fromParts[i]) score++;
                    else break;
                }
                if (score > bestScore) { bestScore = score; best = ip; }
            }
            return best ?? fromIp;
        }
    }
}
