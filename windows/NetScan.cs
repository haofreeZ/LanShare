using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LanShare
{
    /// <summary>
    /// 网段内设备枚举：先向所有地址空投一个 UDP 包逼出 ARP 记录，再读 arp 表。
    /// 不需要管理员权限，也拿不到设备型号（MAC 前缀只能猜厂商，手机还常随机化）。
    /// </summary>
    public static class NetScan
    {
        public class Host
        {
            public string Ip;
            public string Mac;
            public string Vendor;
        }

        static readonly Dictionary<string, string> Oui = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "8C68C8", "小米" }, { "64CC2E", "小米" }, { "F8A45F", "华为" }, { "00E0FC", "华为" },
            { "3CDFBD", "华为" }, { "001E10", "华硕" }, { "2C56DC", "华硕" }, { "0026BB", "苹果" },
            { "3C0754", "苹果" }, { "A4C361", "苹果" }, { "8C8590", "苹果" }, { "B827EB", "树莓派" },
            { "D850E6", "Intel" }, { "8CE9EE", "Intel" }, { "3C58C2", "Intel" }, { "0024E8", "三星" },
            { "5C0A5B", "三星" }, { "B4EF39", "三星" }, { "001DD3", "TP-LINK" }, { "14CC20", "TP-LINK" },
            { "5017FF", "Cisco" }, { "001B21", "Intel" }, { "00215A", "HP" }, { "F4CE46", "联想" }
        };

        /// 本机所有 IPv4 网段（网络地址 + 掩码位数）
        static List<KeyValuePair<uint, int>> LocalSubnets()
        {
            var result = new List<KeyValuePair<uint, int>>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (ua.IPv4Mask == null) continue;
                    var ip = ToUint(ua.Address);
                    var mask = ToUint(ua.IPv4Mask);
                    result.Add(new KeyValuePair<uint, int>(ip & mask, CountBits(mask)));
                }
            }
            return result;
        }

        static uint ToUint(IPAddress a)
        {
            var b = a.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        static int CountBits(uint mask)
        {
            int n = 0;
            for (int i = 0; i < 32; i++) if ((mask & (1u << i)) != 0) n++;
            return n;
        }

        public static List<Host> Scan()
        {
            var subnets = LocalSubnets();
            if (subnets.Count == 0) return new List<Host>();

            var targets = new List<uint>();
            foreach (var sn in subnets)
            {
                if (sn.Value >= 31) continue;             // 点对点链路跳过
                uint size = 1u << (32 - sn.Value);
                if (size > 1024) size = 1024;              // 最多扫 1024 个地址，防止 /8 卡死
                for (uint i = 1; i < size - 1; i++) targets.Add(sn.Key + i);
            }

            // 空投 UDP，逼出 ARP 记录
            try
            {
                using (var udp = new UdpClient())
                {
                    foreach (var t in targets)
                    {
                        try
                        {
                            var bytes = new byte[] { 0 };
                            udp.Send(bytes, 1, new IPEndPoint(new IPAddress(ToBytes(t)), 9));
                        }
                        catch { }
                    }
                }
            }
            catch { }

            Thread.Sleep(1200);

            var hosts = new List<Host>();
            var self = new HashSet<string>(Discovery.LocalIps());
            foreach (var line in ReadArpTable())
            {
                var m = Regex.Match(line, @"(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:[-:][0-9a-fA-F]{2}){5})");
                if (!m.Success) continue;
                var ip = m.Groups[1].Value;
                if (self.Contains(ip)) continue;
                if (!InSubnets(ip, subnets)) continue;

                var mac = m.Groups[2].Value.Replace('-', ':').ToUpperInvariant();
                if (mac == "FF:FF:FF:FF:FF:FF") continue;          // 广播地址，不是设备
                if (mac.StartsWith("FF:FF:FF")) continue;
                if (mac.StartsWith("01:00:5E")) continue;          // IPv4 组播
                if (mac.StartsWith("33:33")) continue;             // IPv6 组播
                hosts.Add(new Host { Ip = ip, Mac = mac, Vendor = VendorOf(mac) });
            }

            return hosts
                .GroupBy(h => h.Ip)
                .Select(g => g.First())
                .OrderBy(h => IPAddress.Parse(h.Ip).GetAddressBytes()[3])
                .ToList();
        }

        static byte[] ToBytes(uint v)
        {
            return new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        }

        static bool InSubnets(string ip, List<KeyValuePair<uint, int>> subnets)
        {
            var v = ToUint(IPAddress.Parse(ip));
            foreach (var sn in subnets)
            {
                uint mask = sn.Value >= 32 ? 0xFFFFFFFFu : ~(0xFFFFFFFFu >> sn.Value);
                if ((v & mask) == sn.Key) return true;
            }
            return false;
        }

        static string VendorOf(string mac)
        {
            var key = mac.Replace(":", "").Substring(0, 6);
            string vendor;
            return Oui.TryGetValue(key, out vendor) ? vendor : "未知厂商";
        }

        static List<string> ReadArpTable()
        {
            var lines = new List<string>();
            try
            {
                var psi = new ProcessStartInfo("arp", "-a")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.Default
                };
                using (var p = Process.Start(psi))
                {
                    var text = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(3000);
                    lines.AddRange(text.Split('\n'));
                }
            }
            catch { }
            return lines;
        }
    }
}
