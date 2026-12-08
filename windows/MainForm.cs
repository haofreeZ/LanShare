using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LanShare
{
    public class MainForm : Form
    {
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);
        Config _cfg;
        List<Peer> _peers;
        HttpServer _http;
        Discovery _disc;
        readonly Dictionary<string, DeviceInfo> _devices = new Dictionary<string, DeviceInfo>();
        readonly object _devLock = new object();

        Button _btnRefresh;
        Button _btnSettings;
        Label _lblDevTitle;
        FlowLayoutPanel _chips;
        readonly System.Collections.Generic.HashSet<string> _unchecked = new System.Collections.Generic.HashSet<string>();
        System.Windows.Forms.Timer _uiTimer;
        Panel _devStrip;
        string _onlineSig = "";
        readonly Dictionary<string, DateTime> _verifiedAt = new Dictionary<string, DateTime>();
        string _pairMessage = "";
        readonly object _peersLock = new object();
        // 每台已配对设备最近一次用正确 token 连进来的源地址（受 _peersLock 保护）
        readonly Dictionary<string, string> _authIp = new Dictionary<string, string>();
        // 同一时刻只处理一个配对弹窗，避免被一堆请求刷出满屏确认框
        int _pairDialogPending;
        Label _lblCount;
        Label _lblStatus;
        ListView _list;
        ProgressBar _bar;
        Button _btnDelete;
        int _sortColumn = 0;
        bool _sortAsc = true;
        Button _btnSync;

        public MainForm()
        {
            _cfg = Store.LoadConfig();
            // 配对只在本次运行内有效：重启后必须重新配对，磁盘不留长期凭证
            _peers = new List<Peer>();

            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }

            BuildUi();
            StartServer();
            RefreshList();
            UpdateCount();
            RebuildChips();

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 1200;
            _uiTimer.Tick += delegate { RefreshOnlineState(); };
            _uiTimer.Start();
        }

        // ------------------------------------------------------------ 界面

        void BuildUi()
        {
            Text = "局域网共享";
            ClientSize = new Size(920, 640);
            MinimumSize = new Size(780, 500);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.FromArgb(246, 247, 249);

            var top = new Panel
            {
                Dock = DockStyle.Top,
                Height = 56,
                BackColor = Color.White
            };
            top.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Color.FromArgb(230, 233, 238)))
                    e.Graphics.DrawLine(pen, 0, top.Height - 1, top.Width, top.Height - 1);
            };

            _lblDevTitle = new Label
            {
                Text = "已配对设备",
                AutoSize = true,
                ForeColor = Color.FromArgb(132, 138, 148),
                Location = new Point(18, 20)
            };

            _btnRefresh = new Button
            {
                Text = "刷新",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(90, 98, 110),
                Cursor = Cursors.Hand,
                UseMnemonic = false
            };
            _btnRefresh.FlatAppearance.BorderColor = Color.FromArgb(214, 220, 228);
            _btnRefresh.FlatAppearance.BorderSize = 1;
            _btnRefresh.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 242, 248);
            _btnRefresh.Click += delegate { RefreshList(); };

            top.Controls.Add(_lblDevTitle);
            top.Controls.Add(_btnRefresh);

            _btnSettings = new Button
            {
                Text = "\u2699",
                Font = new Font("Segoe UI Symbol", 12f),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(96, 104, 116),
                Cursor = Cursors.Hand,
                UseMnemonic = false
            };
            _btnSettings.FlatAppearance.BorderColor = Color.FromArgb(214, 220, 228);
            _btnSettings.FlatAppearance.BorderSize = 1;
            _btnSettings.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 242, 248);
            _btnSettings.Click += delegate { OpenSettings(); };
            var tip = new ToolTip();
            tip.SetToolTip(_btnSettings, "设置");
            top.Controls.Add(_btnSettings);

            _devStrip = new Panel
            {
                Dock = DockStyle.Top,
                Height = 56,
                BackColor = Color.White,
                Padding = new Padding(12, 6, 12, 4)
            };
            _devStrip.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Color.FromArgb(236, 239, 243)))
                    e.Graphics.DrawLine(pen, 0, _devStrip.Height - 1, _devStrip.Width, _devStrip.Height - 1);
            };

            _chips = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoScroll = false
            };
            _devStrip.Controls.Add(_chips);

            var body = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(14, 10, 14, 10),
                BackColor = Color.White
            };

            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.White
            };
            _list.Columns.Add("名称", 460);
            _list.Columns.Add("大小", 120, HorizontalAlignment.Right);
            _list.Columns.Add("修改时间", 160);
            _list.ItemChecked += delegate { UpdateCount(); };
            _list.ColumnClick += delegate(object s, ColumnClickEventArgs e)
            {
                if (e.Column == _sortColumn) _sortAsc = !_sortAsc;
                else { _sortColumn = e.Column; _sortAsc = true; }
                RefreshList();
            };
            _list.DoubleClick += delegate { OpenSelected(); };
            _list.Resize += delegate { FitColumns(); };

            // 从资源管理器拖文件/文件夹进来，直接收进共享文件夹
            _list.AllowDrop = true;
            _list.DragEnter += delegate(object s, DragEventArgs e)
            {
                e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop)
                    ? DragDropEffects.Copy : DragDropEffects.None;
            };
            _list.DragDrop += delegate(object s, DragEventArgs e)
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0) ImportPaths(paths);
            };
            body.Controls.Add(_list);

            var bottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 64,
                Padding = new Padding(14, 12, 14, 12),
                BackColor = Color.White
            };
            bottom.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Color.FromArgb(230, 233, 238)))
                    e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0);
            };

            var left = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false
            };

            var btnAll = new Button
            {
                Text = "全选",
                Size = new Size(70, 32),
                Margin = new Padding(0, 2, 12, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(60, 68, 80),
                UseMnemonic = false
            };
            btnAll.FlatAppearance.BorderColor = Color.FromArgb(214, 220, 228);
            btnAll.FlatAppearance.BorderSize = 1;
            btnAll.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 242, 248);
            btnAll.Click += delegate { ToggleAll(); };

            _btnDelete = new Button
            {
                Text = "删除",
                Size = new Size(70, 32),
                Margin = new Padding(0, 2, 12, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(60, 68, 80),
                UseMnemonic = false
            };
            _btnDelete.FlatAppearance.BorderColor = Color.FromArgb(214, 220, 228);
            _btnDelete.FlatAppearance.BorderSize = 1;
            _btnDelete.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 242, 248);
            _btnDelete.Click += delegate { DeleteSelected(); };

            _lblCount = new Label { Text = "已选 0 项", AutoSize = true, Margin = new Padding(0, 10, 14, 0) };

            _bar = new ProgressBar { Size = new Size(200, 16), Margin = new Padding(0, 10, 14, 0) };

            _lblStatus = new Label
            {
                Text = "就绪",
                AutoSize = true,
                Margin = new Padding(0, 10, 0, 0),
                ForeColor = Color.FromArgb(110, 116, 126)
            };

            left.Controls.Add(btnAll);
            left.Controls.Add(_btnDelete);
            left.Controls.Add(_lblCount);
            left.Controls.Add(_bar);
            left.Controls.Add(_lblStatus);

            var rightBox = new Panel { Dock = DockStyle.Right, Width = 150, Padding = new Padding(0, 2, 0, 0) };
            _btnSync = new Button
            {
                Text = "同步到手机",
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(45, 120, 235),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                UseMnemonic = false
            };
            _btnSync.FlatAppearance.BorderSize = 0;
            _btnSync.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 133, 245);
            _btnSync.FlatAppearance.MouseDownBackColor = Color.FromArgb(36, 104, 208);
            _btnSync.Click += delegate { Sync(); };
            rightBox.Controls.Add(_btnSync);

            bottom.Controls.Add(left);
            bottom.Controls.Add(rightBox);

            Controls.Add(body);
            Controls.Add(bottom);
            Controls.Add(_devStrip);
            Controls.Add(top);

            Resize += delegate { LayoutTop(); };
            LayoutTop();

            FormClosing += delegate
            {
                if (_http != null) _http.Stop();
                if (_disc != null) _disc.Stop();
            };
        }

        void Ui(Action action)
        {
            if (!IsHandleCreated) return;
            try { BeginInvoke((MethodInvoker)delegate { action(); }); }
            catch { }
        }

        /// 把窗口顶到前台，否则配对弹窗可能被别的窗口挡住，用户根本看不见
        void ForceForeground()
        {
            try
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Show();
                Activate();
                SetForegroundWindow(Handle);
            }
            catch { }
        }

        void SetStatus(string text)
        {
            if (_lblStatus != null) _lblStatus.Text = text;
        }

        // ------------------------------------------------------------ 服务

        void StartServer()
        {
            int port = _cfg.Port;
            for (int i = 0; i < 20 && _http == null; i++)
            {
                try
                {
                    var server = new HttpServer(port, HandleRequest);
                    server.Start();
                    _http = server;
                }
                catch
                {
                    port++;
                }
            }

            if (_http == null)
            {
                MessageBox.Show(this, "HTTP 服务启动失败，端口被占用。", "启动失败");
                _btnSync.Enabled = false;
                return;
            }

            _cfg.Port = _http.Port;
            Store.SaveConfig(_cfg);

            try
            {
                _disc = new Discovery();
                _disc.Found += OnDeviceFound;
                _disc.Start(_cfg.Id, _cfg.Name, _http.Port);
            }
            catch (Exception ex)
            {
                SetStatus("局域网发现不可用：" + ex.Message);
            }
        }

        // 广播只用于「发现」：已配对设备的地址不能直接照广播改，否则同网段任何人发个
        // hello 就能把已配对设备的地址改到它自己那里，之后推送的文件就会流过去。
        // 只有「地址本来就是这个」或「对端刚用正确 token 从这个地址连进来过」才接受。
        void OnDeviceFound(DeviceInfo dev)
        {
            lock (_devLock) { _devices[dev.Id] = dev; }

            Peer peer;
            lock (_peersLock) peer = _peers.FirstOrDefault(p => p.Id == dev.Id);
            if (peer == null) return;
            if (peer.Host == dev.Host && peer.Port == dev.Port) return;

            lock (_peersLock)
            {
                if (!_peers.Contains(peer)) return;
                string authIp;
                _authIp.TryGetValue(dev.Id, out authIp);
                if (!PairRules.AcceptAddressFromBroadcast(peer.Host, authIp, dev.Host)) return;

                // 只允许同地址改端口，或换成对端认证过的地址；两种情况端口都跟着广播走
                peer.Host = dev.Host;
                peer.Port = dev.Port;
                if (!string.IsNullOrEmpty(dev.Platform)) peer.Platform = dev.Platform;
            }
            Store.SavePeers(_peers);
            Ui(delegate { RebuildChips(); });
        }

        void HandleRequest(HttpRequest req, HttpResponse res)
        {
            if (req.Path == "/api/info")
            {
                res.SendJson(200, Json.Write(new Dictionary<string, object>
                {
                    { "version", "1.0" },
                    { "id", _cfg.Id },
                    { "name", _cfg.Name },
                    { "port", _http.Port }
                }));
                return;
            }
            if (req.Path == "/api/pair/request") { HandlePairRequest(req, res); return; }

            if (req.Path == "/api/unpair") { HandleUnpair(req, res); return; }
            if (req.Path == "/api/receive") { HandleReceive(req, res); return; }
            if (req.Path == "/api/ping") { HandlePing(req, res); return; }
            res.SendJson(404, "{\"error\":\"not found\"}");
        }

        // ------------------------------------------------------------ 配对

        void HandlePairRequest(HttpRequest req, HttpResponse res)
        {
            var d = Json.ReadObject(req.ReadBodyText());
            if (d == null) { res.SendJson(400, "{\"error\":\"bad json\"}"); return; }

            var id = Json.Str(d, "id");
            var token = Json.Str(d, "token");
            var port = Json.Int(d, "port", 0);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(token) || port <= 0)
            {
                res.SendJson(400, "{\"error\":\"missing field\"}");
                return;
            }

            var name = Json.Str(d, "name") ?? req.RemoteIp;
            var host = Util.PickHost(Json.StrList(d, "ips"), req.RemoteIp);
            var platform = Json.Str(d, "platform");

            Peer exist;
            lock (_peersLock) exist = _peers.FirstOrDefault(p => p.Id == id);

            // 只有「请求方持有旧 token」才允许免确认地更新地址；其余一律要用户点头。
            // 旧 token 只能由用户同意来替换，所以这条分支不会成为替换 token 的后门。
            var action = PairRules.Decide(exist != null, exist == null ? null : exist.Token, req.Header("X-Token"));

            if (action == PairAction.UpdateAddress)
            {
                lock (_peersLock)
                {
                    exist.Name = name;
                    exist.Host = host;
                    exist.Port = port;
                    if (!string.IsNullOrEmpty(platform)) exist.Platform = platform;
                }
                Store.SavePeers(_peers);
                res.SendJson(200, "{\"ok\":true,\"already\":true}");
                Ui(delegate { RebuildChips(); });
                return;
            }

            if (!IsHandleCreated)
            {
                res.SendJson(200, "{\"ok\":false}");
                return;
            }
            if (Interlocked.CompareExchange(ref _pairDialogPending, 1, 0) != 0)
            {
                // 已经有一个确认框在等用户：直接回绝，别让一堆请求刷出满屏弹窗
                res.SendJson(200, "{\"ok\":false,\"busy\":true}");
                return;
            }

            DialogResult answer;
            try
            {
                var prompt = PairPrompt(name, host, exist == null ? null : exist.Host);
                answer = (DialogResult)Invoke(new Func<DialogResult>(delegate
                {
                    ForceForeground();
                    using (var dlg = new PairDialog(prompt))
                        return dlg.ShowDialog(this);
                }));
            }
            catch { answer = DialogResult.No; }
            finally { Interlocked.Exchange(ref _pairDialogPending, 0); }

            if (answer != DialogResult.Yes)
            {
                // 用户没同意：配对表一个字节都不动
                res.SendJson(200, "{\"ok\":false}");
                return;
            }

            // 用户点了同意，才允许新增或替换这条配对（替换意味着换掉 token）
            var peer = new Peer
            {
                Id = id,
                Name = name,
                Host = host,
                Port = port,
                Token = token,
                Platform = platform ?? "windows",
                PairedAt = Util.NowMs()
            };
            lock (_peersLock)
            {
                if (exist != null) _peers.RemoveAll(p => p.Id == id);
                _peers.Add(peer);
                // 换了 token 就是一次全新的配对：旧地址不再享有「可信」待遇，
                // 否则那个 IP 后来归别人所有时，广播还能把地址改回去
                _authIp.Remove(id);
            }
            Store.SavePeers(_peers);

            res.SendJson(200, "{\"ok\":true}");

            Ui(delegate
            {
                RebuildChips();
                SetStatus("已连接：" + name);
            });
        }

        static string PairPrompt(string name, string host, string oldHost)
        {
            if (oldHost == null)
                return "设备「" + name + "」(" + host + ") 请求连接，是否同意？";
            return "已经与「" + name + "」配对（原地址 " + oldHost + "）。\n"
                 + "现在收到来自 " + host + " 的重新配对请求。\n"
                 + "如果不是你刚重启过对方，请点「否」。";
        }

        void HandleUnpair(HttpRequest req, HttpResponse res)
        {
            var peerId = req.Header("X-Peer-Id");
            var token = req.Header("X-Token");

            Peer peer;
            lock (_peersLock) peer = _peers.FirstOrDefault(p => p.Id == peerId);
            if (peer == null || !PairRules.TokenEquals(peer.Token, token))
            {
                res.SendJson(403, "{\"error\":\"unauthorized\"}");
                return;
            }

            res.SendJson(200, "{\"ok\":true}");
            UnpairPeer(peer, false);
        }

        // 对方用来确认配对是否还有效
        void HandlePing(HttpRequest req, HttpResponse res)
        {
            var peerId = req.Header("X-Peer-Id");
            var token = req.Header("X-Token");

            Peer peer;
            lock (_peersLock) peer = _peers.FirstOrDefault(p => p.Id == peerId);
            if (peer == null || !PairRules.TokenEquals(peer.Token, token))
            {
                res.SendJson(403, "{\"error\":\"unauthorized\"}");
                return;
            }

            // 对方带着正确 token 连进来：把这次 TCP 源地址记成它可信的地址。
            // 这是唯一能让「广播声称的新地址」生效的依据，且不需要把 token 发给任何人。
            lock (_peersLock) _authIp[peer.Id] = req.RemoteIp;
            res.SendJson(200, "{\"ok\":true}");
        }

        void HandleReceive(HttpRequest req, HttpResponse res)
        {
            var peerId = req.Header("X-Peer-Id");
            var token = req.Header("X-Token");
            Peer peer;
            lock (_peersLock) peer = peerId == null ? null : _peers.FirstOrDefault(p => p.Id == peerId);
            if (peer == null || !PairRules.TokenEquals(peer.Token, token))
            {
                res.SendJson(403, "{\"error\":\"unauthorized\"}");
                return;
            }
            lock (_peersLock) _authIp[peer.Id] = req.RemoteIp;

            var rel = req.QueryValue("path");
            if (string.IsNullOrEmpty(rel))
            {
                res.SendJson(400, "{\"error\":\"missing path\"}");
                return;
            }

            string abs;
            try { abs = Util.SafeJoin(_cfg.Folder, rel); }
            catch (Exception ex)
            {
                res.SendJson(400, "{\"error\":\"" + Json.Escape(ex.Message) + "\"}");
                return;
            }

            var dir = Path.GetDirectoryName(abs);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tmp = abs + ".part";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    req.CopyBodyTo(fs);

                if (File.Exists(abs)) File.Delete(abs);
                File.Move(tmp, abs);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch { }
                res.SendJson(500, "{\"error\":\"" + Json.Escape(ex.Message) + "\"}");
                return;
            }

            res.SendJson(200, "{\"ok\":true}");
            Ui(delegate
            {
                SetStatus("收到 " + rel);
                RefreshList();
            });
        }

        // ------------------------------------------------------------ 列表

        void RefreshList()
        {
            if (_list == null) return;
            _list.BeginUpdate();
            _list.Items.Clear();
            try
            {
                var dir = new DirectoryInfo(_cfg.Folder);
                if (!dir.Exists) dir.Create();

                var entries = dir.GetFileSystemInfos().ToList();
                entries.Sort(delegate (FileSystemInfo a, FileSystemInfo b)
                {
                    // 文件夹永远排在文件前面
                    bool ad = (a.Attributes & FileAttributes.Directory) != 0;
                    bool bd = (b.Attributes & FileAttributes.Directory) != 0;
                    if (ad != bd) return ad ? -1 : 1;

                    int cmp;
                    if (_sortColumn == 1)
                    {
                        long al = (a as FileInfo) != null ? ((FileInfo)a).Length : 0;
                        long bl = (b as FileInfo) != null ? ((FileInfo)b).Length : 0;
                        cmp = al.CompareTo(bl);
                    }
                    else if (_sortColumn == 2)
                    {
                        cmp = a.LastWriteTime.CompareTo(b.LastWriteTime);
                    }
                    else
                    {
                        cmp = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                    }
                    return _sortAsc ? cmp : -cmp;
                });

                foreach (var entry in entries)
                {
                    if ((entry.Attributes & FileAttributes.Hidden) == FileAttributes.Hidden) continue;
                    if (entry.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;

                    var item = new ListViewItem(entry.Name);
                    var fi = entry as FileInfo;
                    item.SubItems.Add(fi != null ? Util.FormatSize(fi.Length) : "文件夹");
                    item.SubItems.Add(entry.LastWriteTime.ToString("MM-dd HH:mm"));
                    item.Tag = entry.Name;
                    _list.Items.Add(item);
                }
            }
            catch (Exception ex)
            {
                SetStatus("读取目录失败：" + ex.Message);
            }
            _list.EndUpdate();
            UpdateSortArrows();
            UpdateCount();
            FitColumns();
        }

        // ---------------- Ctrl+V 粘贴导入 ----------------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V) && TryPasteFiles())
                return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        bool TryPasteFiles()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return false;

                var list = Clipboard.GetFileDropList();
                if (list == null || list.Count == 0) return false;

                var paths = new string[list.Count];
                list.CopyTo(paths, 0);
                ImportPaths(paths);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ---------------- 拖拽导入 ----------------

        void ImportPaths(string[] sources)
        {
            int ok = 0;
            var errors = new List<string>();

            foreach (var raw in sources)
            {
                try
                {
                    var src = (raw ?? "").TrimEnd('\\', '/');
                    if (src.Length == 0) continue;

                    var name = Path.GetFileName(src);
                    if (string.IsNullOrEmpty(name)) continue;

                    if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(_cfg.Folder).TrimEnd('\\'),
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    var dest = Path.Combine(_cfg.Folder, name);

                    if (Directory.Exists(src))
                    {
                        if (Path.GetFullPath(dest).StartsWith(Path.GetFullPath(src), StringComparison.OrdinalIgnoreCase))
                        {
                            errors.Add(name + "：不能把文件夹拖进它自己里面");
                            continue;
                        }
                        CopyDirectory(src, dest);
                    }
                    else if (File.Exists(src))
                    {
                        Directory.CreateDirectory(_cfg.Folder);
                        File.Copy(src, dest, true);
                    }
                    else continue;

                    ok++;
                }
                catch (Exception ex)
                {
                    errors.Add(Path.GetFileName(raw) + "：" + ex.Message);
                }
            }

            RefreshList();
            if (errors.Count == 0) SetStatus("已导入 " + ok + " 项");
            else SetStatus("导入完成：成功 " + ok + "，失败 " + errors.Count + "（" + errors[0] + "）");
        }

        static void CopyDirectory(string src, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(src))
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
            foreach (var dir in Directory.GetDirectories(src))
                CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
        }

        // ---------------- 删除 ----------------

        void DeleteSelected()
        {
            var items = new List<string>();
            foreach (ListViewItem item in _list.CheckedItems)
                items.Add(Convert.ToString(item.Tag));

            if (items.Count == 0)
            {
                SetStatus("先勾选要删除的文件或文件夹");
                return;
            }

            var answer = MessageBox.Show(this,
                "确定删除勾选的 " + items.Count + " 项吗？\r\n\r\n删除后不可恢复。",
                "删除", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.OK) return;

            int ok = 0;
            var errors = new List<string>();
            foreach (var rel in items)
            {
                try
                {
                    var abs = Util.SafeJoin(_cfg.Folder, rel);
                    if (abs == null) { errors.Add(rel + "：路径不合法"); continue; }
                    if (Directory.Exists(abs)) Directory.Delete(abs, true);
                    else if (File.Exists(abs)) File.Delete(abs);
                    else continue;
                    ok++;
                }
                catch (Exception ex)
                {
                    errors.Add(rel + "：" + ex.Message);
                }
            }

            RefreshList();
            if (errors.Count == 0) SetStatus("已删除 " + ok + " 项");
            else SetStatus("删除完成：成功 " + ok + "，失败 " + errors.Count + "（" + errors[0] + "）");
        }

        void UpdateSortArrows()
        {
            if (_list == null || _list.Columns.Count < 3) return;
            var titles = new[] { "名称", "大小", "修改时间" };
            for (int i = 0; i < titles.Length; i++)
                _list.Columns[i].Text = titles[i] + (i == _sortColumn ? (_sortAsc ? " ▲" : " ▼") : "");
        }

        void UpdateCount()
        {
            if (_lblCount == null || _list == null) return;
            _lblCount.Text = "已选 " + _list.CheckedItems.Count + " 项";
        }

        void LayoutTop()
        {
            if (_btnRefresh == null) return;

            int pad = 18;
            int width = ClientSize.Width;

            _lblDevTitle.Location = new Point(pad, 20);
            _btnSettings.SetBounds(width - pad - 32, 12, 32, 32);
            _btnRefresh.SetBounds(width - pad - 32 - 10 - 62, 14, 62, 28);
        }

        void FitColumns()
        {
            if (_list == null || _list.Columns.Count < 3) return;
            int width = _list.ClientSize.Width;
            if (width < 300) return;
            int sizeW = 110;
            int timeW = 130;
            int nameW = Math.Max(180, width - sizeW - timeW - 4);
            if (_list.Columns[0].Width == nameW && _list.Columns[1].Width == sizeW) return;
            _list.Columns[0].Width = nameW;
            _list.Columns[1].Width = sizeW;
            _list.Columns[2].Width = timeW;
        }

        void ToggleAll()
        {
            bool allChecked = _list.Items.Count > 0;
            foreach (ListViewItem item in _list.Items)
            {
                if (!item.Checked) { allChecked = false; break; }
            }
            foreach (ListViewItem item in _list.Items) item.Checked = !allChecked;
            UpdateCount();
        }

        void OpenSelected()
        {
            if (_list.SelectedItems.Count == 0) return;
            var rel = Convert.ToString(_list.SelectedItems[0].Tag);
            try
            {
                var abs = Util.SafeJoin(_cfg.Folder, rel);
                if (Directory.Exists(abs)) Process.Start("explorer.exe", "\"" + abs + "\"");
                else if (File.Exists(abs)) Process.Start("explorer.exe", "/select,\"" + abs + "\"");
            }
            catch { }
        }

        // ------------------------------------------------------------ 已配对设备

        void RefreshOnlineState()
        {
            var online = DevicesSnapshot().Select(d => d.Id).ToList();
            var sig = string.Join(",", online.OrderBy(x => x));
            if (sig != _onlineSig)
            {
                _onlineSig = sig;
                RebuildChips();
            }

            // 掉线的清掉记录，下次上线立刻重新确认
            foreach (var id in _verifiedAt.Keys.Where(k => !online.Contains(k)).ToList())
                _verifiedAt.Remove(id);

            // 在线设备每 10 秒确认一次 token 是否还有效
            var now = DateTime.UtcNow;
            List<Peer> todo;
            lock (_peersLock)
            {
                todo = _peers.Where(p => online.Contains(p.Id) &&
                        (!_verifiedAt.ContainsKey(p.Id) || (now - _verifiedAt[p.Id]).TotalSeconds > 10)).ToList();
            }

            foreach (var peer in todo)
            {
                _verifiedAt[peer.Id] = now;
                var p = peer;
                ThreadPool.QueueUserWorkItem(delegate { VerifyPeer(p); });
            }
        }

        // 对方上线后确认一次：它是否还认这个 token，不认就说明它重启/重装过，本端配对作废
        void VerifyPeer(Peer peer)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://" + peer.Host + ":" + peer.Port + "/api/ping");
                req.Method = "GET";
                req.Timeout = 4000;
                req.ReadWriteTimeout = 4000;
                req.Headers.Add("X-Peer-Id", _cfg.Id);
                req.Headers.Add("X-Token", peer.Token);
                using (var resp = (HttpWebResponse)req.GetResponse()) { }
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp == null || (int)resp.StatusCode != 403) return;

                var target = peer;
                // 这个 403 可能是「旧 token 的请求还在路上」时对方刚好重新配对完成，
                // 此刻配对表里的 token 已经换了：那就不能拿旧请求的结果去删新配对
                lock (_peersLock)
                {
                    var cur = _peers.FirstOrDefault(p => p.Id == target.Id);
                    if (cur == null || !PairRules.TokenEquals(cur.Token, target.Token)) return;
                }
                UnpairPeer(target, false);
                Ui(delegate { SetStatus("「" + target.Name + "」已重置，配对已失效，请重新配对"); });
            }
            catch { }
        }

        void RebuildChips()
        {
            if (_chips == null) return;

            List<Peer> snapshot;
            lock (_peersLock) snapshot = _peers.ToList();

            var onlineIds = new HashSet<string>(DevicesSnapshot().Select(d => d.Id));
            var visible = snapshot.Where(p => onlineIds.Contains(p.Id)).ToList();

            _chips.SuspendLayout();
            _chips.Controls.Clear();

            if (snapshot.Count == 0)
            {
                _chips.Controls.Add(new Label
                {
                    Text = "还没有配对设备，点右上角 ⚙ → 配对选项 添加",
                    AutoSize = true,
                    ForeColor = Color.FromArgb(160, 166, 176),
                    Margin = new Padding(6, 12, 0, 0)
                });
            }
            else if (visible.Count == 0)
            {
                _chips.Controls.Add(new Label
                {
                    Text = "没有在线的配对设备（对方打开程序后会自动出现在这里）",
                    AutoSize = true,
                    ForeColor = Color.FromArgb(160, 166, 176),
                    Margin = new Padding(6, 12, 0, 0)
                });
            }
            else
            {
                foreach (var peer in visible)
                {
                    var p = peer;
                    bool on = !_unchecked.Contains(p.Id);

                    var lbl = new Label
                    {
                        Text = p.Name,
                        AutoSize = true,
                        BackColor = Color.Transparent,
                        ForeColor = Color.FromArgb(40, 46, 56),
                        Cursor = Cursors.Hand
                    };

                    var pic = new PictureBox
                    {
                        Image = Icons.For(p.Platform),
                        SizeMode = PictureBoxSizeMode.CenterImage,
                        Size = new Size(18, 18),
                        BackColor = Color.Transparent,
                        Location = new Point(30, 8)
                    };

                    var cb = new CheckBox
                    {
                        Checked = on,
                        AutoSize = false,
                        Size = new Size(16, 16),
                        Location = new Point(9, 9),
                        BackColor = Color.Transparent,
                        Cursor = Cursors.Hand,
                        TabStop = false
                    };

                    var chip = new Panel
                    {
                        Width = 54 + lbl.Width + 14,
                        Height = 34,
                        Margin = new Padding(0, 3, 8, 0),
                        BackColor = on ? Color.FromArgb(232, 240, 253) : Color.White,
                        Cursor = Cursors.Hand,
                        Tag = p.Id
                    };
                    bool highlighted = on;
                    chip.Paint += delegate(object s, PaintEventArgs e)
                    {
                        using (var pen = new Pen(highlighted ? Color.FromArgb(147, 187, 245) : Color.FromArgb(214, 220, 228)))
                            e.Graphics.DrawRectangle(pen, 0, 0, chip.Width - 1, chip.Height - 1);
                    };

                    lbl.Location = new Point(52, 8);

                    cb.CheckedChanged += delegate
                    {
                        if (cb.Checked) _unchecked.Remove(p.Id);
                        else _unchecked.Add(p.Id);
                        UpdateSyncButton();
                    };

                    chip.Click += delegate { cb.Checked = !cb.Checked; };
                    lbl.Click += delegate { cb.Checked = !cb.Checked; };
                    pic.Click += delegate { cb.Checked = !cb.Checked; };

                    chip.Controls.Add(cb);
                    chip.Controls.Add(pic);
                    chip.Controls.Add(lbl);
                    _chips.Controls.Add(chip);
                }
            }

            _chips.ResumeLayout(true);
            AdjustChipStripHeight();
            UpdateSyncButton();
        }

        // 设备条按内容自动换行：一行放不下就往下排，最多三行，再多就滚动
        void AdjustChipStripHeight()
        {
            if (_devStrip == null || _chips == null) return;

            int avail = _devStrip.ClientSize.Width - _devStrip.Padding.Horizontal - 4;
            if (avail < 80) return;

            int used = 0, rowH = 0, total = 0;
            foreach (Control c in _chips.Controls)
            {
                int w = c.Width + c.Margin.Horizontal;
                int h = c.Height + c.Margin.Vertical;
                if (used > 0 && used + w > avail)
                {
                    total += rowH;
                    used = 0;
                    rowH = 0;
                }
                used += w;
                if (h > rowH) rowH = h;
            }
            total += rowH;

            int cap = 3 * 37 + _devStrip.Padding.Vertical + 2;
            int height = total + _devStrip.Padding.Vertical + 2;
            _chips.AutoScroll = height > cap;
            height = Math.Max(56, Math.Min(height, cap));

            if (_devStrip.Height != height) _devStrip.Height = height;
        }

        List<Peer> SyncTargets()
        {
            var online = new HashSet<string>(DevicesSnapshot().Select(d => d.Id));
            lock (_peersLock) return _peers.Where(p => online.Contains(p.Id) && !_unchecked.Contains(p.Id)).ToList();
        }

        void UpdateSyncButton()
        {
            if (_btnSync == null) return;
            var targets = SyncTargets();
            if (targets.Count == 0) _btnSync.Text = "同步";
            else if (targets.Count == 1) _btnSync.Text = "同步到 " + targets[0].Name;
            else _btnSync.Text = "同步到 " + targets.Count + " 台设备";
        }

        void UnpairPeer(Peer peer, bool notify)
        {
            lock (_peersLock)
            {
                _peers.RemoveAll(p => p.Id == peer.Id);
                _authIp.Remove(peer.Id);
                Store.SavePeers(_peers);
            }
            _unchecked.Remove(peer.Id);

            if (notify)
            {
                var target = peer;
                ThreadPool.QueueUserWorkItem(delegate { PostUnpair(target); });
            }

            Ui(delegate
            {
                RebuildChips();
                SetStatus("已解除与 " + peer.Name + " 的配对");
            });
        }

        void PostUnpair(Peer peer)
        {
            try
            {
                Http.PostEmpty("http://" + peer.Host + ":" + peer.Port + "/api/unpair",
                    new Dictionary<string, string>
                    {
                        { "X-Peer-Id", _cfg.Id },
                        { "X-Token", peer.Token }
                    }, 4000);
            }
            catch { }
        }

        static string NewToken()
        {
            var bytes = new byte[24];
            using (var rng = new System.Security.Cryptography.RNGCryptoServiceProvider()) rng.GetBytes(bytes);
            var sb = new StringBuilder();
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        // 供设置窗口调用
        public List<DeviceInfo> DevicesSnapshot()
        {
            lock (_devLock)
            {
                // 超过 12 秒没收到广播就算下线，直接从表里清掉
                var cutoff = DateTime.UtcNow.AddSeconds(-12);
                var stale = _devices.Where(kv => kv.Value.LastSeen < cutoff).Select(kv => kv.Key).ToList();
                foreach (var key in stale) _devices.Remove(key);

                return _devices.Values.ToList();
            }
        }

        public List<Peer> PeersSnapshot()
        {
            lock (_peersLock) return _peers.ToList();
        }

        public string PairMessage { get { return _pairMessage; } }

        public void RequestUnpair(Peer peer)
        {
            UnpairPeer(peer, true);
        }

        /// 手动触发一次局域网广播，配合设置页的「扫描设备」
        public void ScanLan()
        {
            if (_disc != null) _disc.BroadcastNow();
        }

        /// 直接往一个 IP 发配对请求（ARP 扫到、但没跑本程序的机器用这个）
        public void RequestPairByAddress(string host, int port)
        {
            var dev = new DeviceInfo();
            dev.Id = "";
            dev.Name = host;
            dev.Host = host;
            dev.Port = port;
            dev.Platform = "windows";
            RequestPair(dev);
        }

        public void RequestPair(DeviceInfo device)
        {
            _pairMessage = "已向 " + device.Name + " 发送配对请求，等待对方确认…";

            var token = NewToken();
            var target = device;
            var myPort = _http.Port;
            var myId = _cfg.Id;
            var myName = _cfg.Name;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var body = Json.Write(new Dictionary<string, object>
                    {
                        { "id", myId },
                        { "name", myName },
                        { "port", myPort },
                        { "token", token },
                        { "platform", Discovery.PlatformName },
                        { "ips", Discovery.LocalIps() }
                    });

                    var text = Http.PostJson("http://" + target.Host + ":" + target.Port + "/api/pair/request",
                        body, null, 70000);
                    var resp = Json.ReadObject(text);

                    if (!Json.Bool(resp, "ok", false))
                    {
                        _pairMessage = target.Name + " 拒绝了配对";
                        return;
                    }

                    lock (_peersLock)
                    {
                        if (!string.IsNullOrEmpty(target.Id))
                        {
                            // 对方可能本来就在列表里（重新配对）：token 必须跟着换成本次这个，
                            // 否则对方已经存了新 token，我们还在用旧的，下一次请求就会 403
                            var exist = _peers.FirstOrDefault(p => p.Id == target.Id);
                            if (exist == null)
                            {
                                _peers.Add(new Peer
                                {
                                    Id = target.Id,
                                    Name = target.Name,
                                    Host = target.Host,
                                    Port = target.Port,
                                    Token = token,
                                    Platform = target.Platform ?? "windows",
                                    PairedAt = Util.NowMs()
                                });
                            }
                            else
                            {
                                exist.Name = target.Name;
                                exist.Host = target.Host;
                                exist.Port = target.Port;
                                exist.Token = token;
                                exist.Platform = target.Platform ?? exist.Platform;
                                _authIp.Remove(exist.Id);
                            }
                            Store.SavePeers(_peers);
                        }
                    }

                    _pairMessage = "已与 " + target.Name + " 配对成功";
                    Ui(delegate { RebuildChips(); });
                }
                catch (Exception ex)
                {
                    _pairMessage = "配对失败：" + ex.Message;
                }
            });
        }

        void OpenSettings()
        {
            using (var dlg = new SettingsForm(_cfg.Folder, this))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (string.IsNullOrEmpty(dlg.Folder) || dlg.Folder == _cfg.Folder) return;

                try
                {
                    Directory.CreateDirectory(dlg.Folder);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "无法使用这个文件夹：\r\n" + ex.Message, "出错了");
                    return;
                }

                _cfg.Folder = dlg.Folder;
                Store.SaveConfig(_cfg);
                RefreshList();
                SetStatus("共享文件夹已切换");
            }
        }

        // ------------------------------------------------------------ 同步

        void Sync()
        {
            var targets = SyncTargets();

            if (targets.Count == 0)
            {
                SetStatus("没有勾选任何设备，不能同步（先到 ⚙ → 配对选项 配对设备）");
                return;
            }

            var rels = new List<string>();
            foreach (ListViewItem item in _list.CheckedItems) rels.Add(Convert.ToString(item.Tag));
            if (rels.Count == 0)
            {
                SetStatus("先勾选要同步的文件或文件夹");
                return;
            }

            var files = Expand(rels);
            if (files.Count == 0)
            {
                SetStatus("选中的内容里没有文件");
                return;
            }

            _btnSync.Enabled = false;
            _bar.Value = 0;
            SetStatus("准备同步 " + files.Count + " 个文件到 " + targets.Count + " 台设备…");

            var t = new Thread(delegate () { RunSync(targets, files); });
            t.IsBackground = true;
            t.Start();
        }

        List<string> Expand(List<string> rels)
        {
            var result = new List<string>();
            var rootLen = Path.GetFullPath(_cfg.Folder).TrimEnd('\\').Length;

            foreach (var rel in rels)
            {
                string abs;
                try { abs = Util.SafeJoin(_cfg.Folder, rel); }
                catch { continue; }

                if (File.Exists(abs))
                {
                    result.Add(rel.Replace('\\', '/'));
                }
                else if (Directory.Exists(abs))
                {
                    try
                    {
                        foreach (var f in Directory.GetFiles(abs, "*", SearchOption.AllDirectories))
                        {
                            var r = f.Substring(rootLen).TrimStart('\\').Replace('\\', '/');
                            result.Add(r);
                        }
                    }
                    catch { }
                }
            }
            return result;
        }

        void RunSync(List<Peer> peers, List<string> files)
        {
            int ok = 0;
            int failed = 0;
            int attempted = 0;
            var errors = new List<string>();
            var stale = new HashSet<string>();
            int total = peers.Count * files.Count;
            int done = 0;

            foreach (var target in peers)
            {
                var peer = target;
                bool peerDead = false;

                for (int i = 0; i < files.Count; i++)
                {
                    var rel = files[i];
                    done++;

                    // 这台设备已经判定连不上了，剩下的文件不再浪费时间重试
                    if (peerDead) continue;

                    var label = string.Format("同步到 {0}  {1}/{2}：{3}", peer.Name, done, total, rel);
                    Ui(delegate { SetStatus(label); });

                    attempted++;
                    string err;
                    if (PushOne(peer, rel, out err)) ok++;
                    else
                    {
                        failed++;
                        errors.Add(peer.Name + " / " + rel + "  →  " + err);
                        // 对方已经不认这个 token 了（多半是它重启过），直接解除配对
                        if (err != null && err.Contains("403")) stale.Add(peer.Id);
                        else if (err == null || !err.StartsWith("HTTP")) peerDead = true;
                    }
                }

                if (peerDead) errors.Add(peer.Name + " 连不上，该设备的剩余文件已跳过");
            }

            var okCount = ok;
            var failedCount = failed;
            var errList = errors;
            var staleIds = stale.ToList();
            Ui(delegate
            {
                _btnSync.Enabled = true;
                _bar.Value = 0;

                foreach (var sid in staleIds)
                {
                    var p = _peers.FirstOrDefault(x => x.Id == sid);
                    if (p != null) UnpairPeer(p, false);
                }

                if (staleIds.Count > 0)
                {
                    SetStatus("对方重启过，配对已失效，已自动解除，请重新配对");
                    return;
                }

                if (errList.Count == 0)
                {
                    SetStatus("完成：" + files.Count + " 个文件 已同步到 " + peers.Count + " 台设备");
                }
                else
                {
                    int transfers = attempted;
                    SetStatus("完成：" + transfers + " 次传输，成功 " + okCount + "，失败 " + failedCount);
                    MessageBox.Show(this,
                        "共 " + transfers + " 次传输，成功 " + okCount + "，失败 " + failedCount + "：\r\n\r\n" +
                        string.Join("\r\n", errList.Take(10).ToArray()),
                        "部分失败");
                }
            });
        }

        bool PushOne(Peer peer, string rel, out string error)
        {
            error = null;

            string abs;
            try { abs = Util.SafeJoin(_cfg.Folder, rel); }
            catch (Exception ex) { error = ex.Message; return false; }

            var fi = new FileInfo(abs);
            if (!fi.Exists) { error = "本地文件不存在"; return false; }

            try
            {
                var url = "http://" + peer.Host + ":" + peer.Port + "/api/receive?path=" + Uri.EscapeDataString(rel);
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "POST";
                request.ContentType = "application/octet-stream";
                request.ContentLength = fi.Length;
                request.AllowWriteStreamBuffering = false;
                request.Timeout = 30000;
                request.ReadWriteTimeout = 300000;
                request.Headers.Add("X-Peer-Id", _cfg.Id);
                request.Headers.Add("X-Token", peer.Token);

                using (var src = fi.OpenRead())
                using (var dst = request.GetRequestStream())
                {
                    var buf = new byte[65536];
                    long sent = 0;
                    int lastPct = -1;
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, n);
                        sent += n;
                        if (fi.Length > 0)
                        {
                            var pct = (int)(sent * 100 / fi.Length);
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                var p = pct;
                                Ui(delegate { if (p <= 100) _bar.Value = p; });
                            }
                        }
                    }
                }

                using (var resp = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream()))
                {
                    var body = reader.ReadToEnd();
                    if (resp.StatusCode != HttpStatusCode.OK)
                    {
                        error = "HTTP " + (int)resp.StatusCode + " " + body;
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
    /// 配对确认框：60 秒内没点「是」就自动当拒绝，避免请求方白等、双方状态错开
    sealed class PairDialog : Form
    {
        public PairDialog(string message)
        {
            int lines = (message ?? "").Split('\n').Length;
            int labelH = Math.Max(46, lines * 22 + 6);
            int buttonsTop = 26 + labelH + 46;

            Text = "配对请求";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(430, buttonsTop + 32 + 22);
            BackColor = Color.White;

            var lbl = new Label
            {
                Text = message,
                AutoSize = false,
                Bounds = new Rectangle(22, 26, 386, labelH),
                ForeColor = Color.FromArgb(32, 38, 46)
            };

            var lblLeft = new Label
            {
                Text = "60 秒内未响应将自动拒绝",
                AutoSize = true,
                Location = new Point(22, buttonsTop - 40),
                ForeColor = Color.FromArgb(150, 157, 168)
            };

            var btnYes = new Button
            {
                Text = "是",
                DialogResult = DialogResult.Yes,
                Bounds = new Rectangle(ClientSize.Width - 26 - 88 - 10 - 88, buttonsTop, 88, 32)
            };
            var btnNo = new Button
            {
                Text = "否",
                DialogResult = DialogResult.No,
                Bounds = new Rectangle(ClientSize.Width - 26 - 88, buttonsTop, 88, 32)
            };

            var timer = new System.Windows.Forms.Timer { Interval = 1000 };
            int left = 60;
            timer.Tick += delegate
            {
                left--;
                lblLeft.Text = left + " 秒内未响应将自动拒绝";
                if (left > 0) return;
                timer.Stop();
                DialogResult = DialogResult.No;
                Close();
            };
            Shown += delegate { timer.Start(); };
            FormClosed += delegate { timer.Stop(); };

            AcceptButton = btnYes;
            CancelButton = btnNo;
            Controls.Add(lbl);
            Controls.Add(lblLeft);
            Controls.Add(btnYes);
            Controls.Add(btnNo);
        }
    }
}
