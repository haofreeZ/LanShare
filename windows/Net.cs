using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LanShare
{
    // ------------------------------------------------------------------ JSON

    public static class Json
    {
        static readonly JavaScriptSerializer Ser;

        static Json()
        {
            Ser = new JavaScriptSerializer();
            Ser.MaxJsonLength = int.MaxValue;
        }

        public static string Write(object value) { return Ser.Serialize(value); }

        public static Dictionary<string, object> ReadObject(string text)
        {
            try { return Ser.Deserialize<Dictionary<string, object>>(text) as Dictionary<string, object>; }
            catch { return null; }
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            return Convert.ToString(v);
        }

        public static int Int(Dictionary<string, object> d, string key, int fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            int n;
            return int.TryParse(Convert.ToString(v), out n) ? n : fallback;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            if (v is bool) return (bool)v;
            bool b;
            return bool.TryParse(Convert.ToString(v), out b) ? b : fallback;
        }

        public static List<string> StrList(Dictionary<string, object> d, string key)        {
            var result = new List<string>();
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return result;
            var arr = v as object[];
            if (arr != null) foreach (var o in arr) if (o != null) result.Add(Convert.ToString(o));
            return result;
        }

        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ 出站 HTTP

    public static class Http
    {
        public static string PostJson(string url, string body, Dictionary<string, string> headers, int timeoutMs)
        {
            var bytes = Encoding.UTF8.GetBytes(body ?? "");
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json; charset=utf-8";
            request.ContentLength = bytes.Length;
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            if (headers != null)
            {
                foreach (var kv in headers) request.Headers.Add(kv.Key, kv.Value);
            }
            using (var s = request.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            using (var resp = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        public static void PostEmpty(string url, Dictionary<string, string> headers, int timeoutMs)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentLength = 0;
            request.Timeout = timeoutMs;
            if (headers != null)
            {
                foreach (var kv in headers) request.Headers.Add(kv.Key, kv.Value);
            }
            using (var resp = (HttpWebResponse)request.GetResponse()) { }
        }
    }

    // ------------------------------------------------------------------ HTTP 请求/响应

    public class HttpRequest
    {
        public string Method = "";
        public string RawUrl = "";
        public string Path = "";
        public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public NetworkStream Body;
        public long ContentLength;
        public string RemoteIp = "";

        public string Header(string name)
        {
            string v;
            return Headers.TryGetValue(name, out v) ? v : null;
        }

        public string QueryValue(string name)
        {
            string v;
            return Query.TryGetValue(name, out v) ? v : null;
        }

        public string ReadBodyText()
        {
            if (ContentLength <= 0) return "";
            var buf = new byte[ContentLength];
            int off = 0;
            while (off < buf.Length)
            {
                int n = Body.Read(buf, off, buf.Length - off);
                if (n <= 0) break;
                off += n;
            }
            return Encoding.UTF8.GetString(buf, 0, off);
        }

        public void CopyBodyTo(Stream dest)
        {
            var buf = new byte[65536];
            long remain = ContentLength;
            while (remain > 0)
            {
                int n = Body.Read(buf, 0, (int)Math.Min(buf.Length, remain));
                if (n <= 0) throw new IOException("连接中断");
                dest.Write(buf, 0, n);
                remain -= n;
            }
        }
    }

    public class HttpResponse
    {
        readonly NetworkStream _stream;

        public HttpResponse(NetworkStream stream) { _stream = stream; }

        public void SendJson(int code, string json)
        {
            var body = Encoding.UTF8.GetBytes(json ?? "");
            var head = string.Format(
                "HTTP/1.1 {0} {1}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: {2}\r\n" +
                "Connection: close\r\n\r\n",
                code, StatusText(code), body.Length);
            var headBytes = Encoding.ASCII.GetBytes(head);
            _stream.Write(headBytes, 0, headBytes.Length);
            _stream.Write(body, 0, body.Length);
            _stream.Flush();
        }

        static string StatusText(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 409: return "Conflict";
                case 500: return "Internal Server Error";
                default: return "OK";
            }
        }
    }

    // ------------------------------------------------------------------ 最小 HTTP 服务

    public class HttpServer
    {
        readonly TcpListener _listener;
        readonly Action<HttpRequest, HttpResponse> _handler;
        volatile bool _running;

        public HttpServer(int port, Action<HttpRequest, HttpResponse> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Any, port);
        }

        public int Port { get { return ((IPEndPoint)_listener.LocalEndpoint).Port; } }

        public int Start()
        {
            _listener.Start(64);
            _running = true;
            var t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Start();
            return Port;
        }

        public void Stop()
        {
            _running = false;
            try { _listener.Stop(); } catch { }
        }

        void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { return; }
                ThreadPool.QueueUserWorkItem(HandleClient, client);
            }
        }

        void HandleClient(object state)
        {
            var client = (TcpClient)state;
            try
            {
                using (client)
                using (var ns = client.GetStream())
                {
                    ns.ReadTimeout = 60000;
                    ns.WriteTimeout = 120000;
                    var req = ReadRequest(ns, client);
                    if (req == null) return;
                    var res = new HttpResponse(ns);
                    try { _handler(req, res); }
                    catch (Exception ex)
                    {
                        try { res.SendJson(500, "{\"error\":\"" + Json.Escape(ex.Message) + "\"}"); }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static HttpRequest ReadRequest(NetworkStream ns, TcpClient client)
        {
            var head = ReadHeaderBlock(ns);
            if (head == null || head.Length == 0) return null;

            var text = Encoding.UTF8.GetString(head);
            var lines = text.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;

            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return null;

            var req = new HttpRequest();
            req.Method = parts[0].ToUpperInvariant();
            req.RawUrl = parts[1];

            int q = req.RawUrl.IndexOf('?');
            req.Path = q >= 0 ? req.RawUrl.Substring(0, q) : req.RawUrl;
            if (q >= 0) ParseQuery(req.RawUrl.Substring(q + 1), req.Query);

            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                int c = lines[i].IndexOf(':');
                if (c <= 0) continue;
                var k = lines[i].Substring(0, c).Trim();
                var v = lines[i].Substring(c + 1).Trim();
                if (!req.Headers.ContainsKey(k)) req.Headers[k] = v;
            }

            long len;
            if (!long.TryParse(req.Header("Content-Length") ?? "0", out len)) len = 0;
            req.ContentLength = len;
            req.Body = ns;

            var ep = client.Client.RemoteEndPoint as IPEndPoint;
            if (ep != null) req.RemoteIp = ep.Address.ToString();
            return req;
        }

        static byte[] ReadHeaderBlock(NetworkStream ns)
        {
            var ms = new MemoryStream();
            var tail = new byte[4];
            while (true)
            {
                int b = ns.ReadByte();
                if (b < 0) return ms.Length > 0 ? ms.ToArray() : null;
                ms.WriteByte((byte)b);
                tail[0] = tail[1]; tail[1] = tail[2]; tail[2] = tail[3]; tail[3] = (byte)b;
                if (tail[0] == 13 && tail[1] == 10 && tail[2] == 13 && tail[3] == 10) break;
                if (ms.Length > 1024 * 64) break;
            }
            return ms.ToArray();
        }

        static void ParseQuery(string query, Dictionary<string, string> into)
        {
            foreach (var pair in query.Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                var k = eq >= 0 ? pair.Substring(0, eq) : pair;
                var v = eq >= 0 ? pair.Substring(eq + 1) : "";
                try
                {
                    into[Uri.UnescapeDataString(k)] = Uri.UnescapeDataString(v.Replace("+", "%20"));
                }
                catch { }
            }
        }
    }

    // ------------------------------------------------------------------ 局域网发现

    public class DeviceInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public string Platform { get; set; }
        public DateTime LastSeen { get; set; }
    }

    public class Discovery
    {
        public const int DiscoveryPort = 45888;
        public const string PlatformName = "windows";

        UdpClient _udp;
        Thread _rx;
        Thread _tx;
        volatile bool _running;

        public string SelfId { get; set; }
        public string SelfName { get; set; }
        public int SelfPort { get; set; }

        public event Action<DeviceInfo> Found;

        public void Start(string id, string name, int port)
        {
            SelfId = id;
            SelfName = name;
            SelfPort = port;

            _udp = new UdpClient();
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            _udp.EnableBroadcast = true;
            _running = true;

            _rx = new Thread(RxLoop);
            _rx.IsBackground = true;
            _rx.Start();

            _tx = new Thread(TxLoop);
            _tx.IsBackground = true;
            _tx.Start();
        }

        public void Stop()
        {
            _running = false;
            try { _udp.Close(); } catch { }
        }

        void RxLoop()
        {
            var remote = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                byte[] data;
                try { data = _udp.Receive(ref remote); }
                catch { if (!_running) return; continue; }
                try { HandlePacket(data, remote.Address.ToString()); }
                catch { }
            }
        }

        void HandlePacket(byte[] data, string fromIp)
        {
            var d = Json.ReadObject(Encoding.UTF8.GetString(data));
            if (d == null) return;
            if (Json.Str(d, "t") != "hello") return;

            var id = Json.Str(d, "id");
            if (string.IsNullOrEmpty(id) || id == SelfId) return;

            var port = Json.Int(d, "port", 0);
            if (port <= 0) return;

            var dev = new DeviceInfo();
            dev.Id = id;
            dev.Name = Json.Str(d, "name") ?? fromIp;
            dev.Host = Util.PickHost(Json.StrList(d, "ips"), fromIp);
            dev.Port = port;
            dev.Platform = Json.Str(d, "platform") ?? "windows";
            dev.LastSeen = DateTime.UtcNow;

            var handler = Found;
            if (handler != null) handler(dev);
        }

        void TxLoop()
        {
            while (_running)
            {
                BroadcastNow();
                Thread.Sleep(2000);
            }
        }

        /// 立刻广播一次 hello（手动扫描时用，不用等 2 秒周期）
        public void BroadcastNow()
        {
            if (_udp == null) return;
            try
            {
                var payload = Json.Write(new Dictionary<string, object>
                {
                    { "t", "hello" },
                    { "v", 1 },
                    { "id", SelfId },
                    { "name", SelfName },
                    { "port", SelfPort },
                    { "platform", PlatformName },
                    { "ips", LocalIps() }
                });
                var buf = Encoding.UTF8.GetBytes(payload);
                foreach (var addr in BroadcastAddresses())
                {
                    try { _udp.Send(buf, buf.Length, new IPEndPoint(IPAddress.Parse(addr), DiscoveryPort)); }
                    catch { }
                }
            }
            catch { }
        }

        // 本机所有 IPv4 地址
        public static List<string> LocalIps()
        {
            var result = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                            result.Add(ua.Address.ToString());
                    }
                }
            }
            catch { }
            return result;
        }

        // 定向广播地址：255.255.255.255 + 每个网卡的子网广播
        static List<string> BroadcastAddresses()
        {
            var result = new List<string> { "255.255.255.255" };
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (ua.IPv4Mask == null) continue;
                        var ip = ua.Address.GetAddressBytes();
                        var mask = ua.IPv4Mask.GetAddressBytes();
                        var bcast = new byte[4];
                        for (int i = 0; i < 4; i++) bcast[i] = (byte)(ip[i] | (~mask[i] & 0xFF));
                        result.Add(new IPAddress(bcast).ToString());
                    }
                }
            }
            catch { }
            return result;
        }
    }
}
