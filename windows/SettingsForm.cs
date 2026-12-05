using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace LanShare
{
    /// <summary>
    /// 设置窗口：左边分类，右边具体选项。
    /// 加新分类：往 _nav.Items 里加一条，再在 SwitchPage 里对应一个 Panel。
    /// </summary>
    public class SettingsForm : Form
    {
        public string Folder { get; private set; }

        readonly MainForm _host;
        readonly ListBox _nav;
        readonly Panel _pageTransfer;
        readonly Panel _pagePairing;
        FlowLayoutPanel _pairRows;
        Label _pairStatus;
        readonly System.Windows.Forms.Timer _timer;
        Button _btnScan;
        System.Windows.Forms.Timer _scanTimer;
        List<NetScan.Host> _scanHosts = new List<NetScan.Host>();
        TextBox _txtPath;

        string _signature = "";
        string _actionMessage = "";
        string _lastNote = "";
        DateTime _noteAt = DateTime.UtcNow;

        public SettingsForm(string folder, MainForm host)
        {
            Folder = folder;
            _host = host;

            Text = "设置";
            ClientSize = new Size(720, 480);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 9f);

            // ---------------- 左侧分类

            var navPanel = new Panel
            {
                Dock = DockStyle.Left,
                Width = 152,
                BackColor = Color.FromArgb(247, 248, 250)
            };
            navPanel.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Color.FromArgb(232, 235, 240)))
                    e.Graphics.DrawLine(pen, navPanel.Width - 1, 0, navPanel.Width - 1, navPanel.Height);
            };

            _nav = new ListBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(247, 248, 250),
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 40,
                IntegralHeight = false,
                SelectionMode = SelectionMode.One
            };
            _nav.Items.Add("传输设置");
            _nav.Items.Add("配对选项");
            _nav.DrawItem += DrawNavItem;
            _nav.SelectedIndexChanged += delegate { SwitchPage(_nav.SelectedIndex); };
            navPanel.Controls.Add(_nav);

            // ---------------- 页面容器

            var pageHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };

            _pageTransfer = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Visible = true };
            BuildTransferPage(_pageTransfer);

            _pagePairing = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Visible = false };
            BuildPairingPage(_pagePairing);

            pageHost.Controls.Add(_pagePairing);
            pageHost.Controls.Add(_pageTransfer);

            // ---------------- 底部按钮

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.FromArgb(250, 251, 253) };

            var btnOk = new Button
            {
                Text = "确定",
                Size = new Size(88, 32),
                DialogResult = DialogResult.OK,
                BackColor = Color.FromArgb(45, 120, 235),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                UseMnemonic = false
            };
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 133, 245);
            btnOk.Click += delegate { Commit(); };

            var btnCancel = new Button
            {
                Text = "取消",
                Size = new Size(88, 32),
                DialogResult = DialogResult.Cancel,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(60, 68, 80),
                FlatStyle = FlatStyle.Flat,
                UseMnemonic = false
            };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(206, 213, 222);
            btnCancel.FlatAppearance.BorderSize = 1;
            btnCancel.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 242, 248);

            var buttons = new Panel { Dock = DockStyle.Right, Width = 240 };
            btnOk.SetBounds(240 - 26 - 88, 13, 88, 32);
            btnCancel.SetBounds(240 - 26 - 88 - 10 - 88, 13, 88, 32);
            buttons.Controls.Add(btnOk);
            buttons.Controls.Add(btnCancel);
            footer.Controls.Add(buttons);

            Controls.Add(pageHost);
            Controls.Add(footer);
            Controls.Add(navPanel);

            AcceptButton = btnOk;
            CancelButton = btnCancel;

            _nav.SelectedIndex = 0;

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 700;
            _timer.Tick += delegate { if (_pagePairing.Visible) RefreshPairList(); };
            _timer.Start();

            FormClosed += delegate { _timer.Stop(); _timer.Dispose(); };
        }

        void SwitchPage(int index)
        {
            if (_pageTransfer == null || _pagePairing == null) return;

            _pageTransfer.Visible = index == 0;
            _pagePairing.Visible = index == 1;
            _nav.Invalidate();

            if (index == 1)
            {
                _signature = "";
                RefreshPairList();
                DoScan();
            }
        }

        // ------------------------------------------------------------ 传输设置页

        void BuildTransferPage(Panel page)
        {
            var title = new Label
            {
                Text = "传输",
                Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(26, 24),
                ForeColor = Color.FromArgb(30, 36, 46)
            };

            var lblPath = new Label
            {
                Text = "共享文件夹",
                AutoSize = true,
                Location = new Point(26, 86),
                ForeColor = Color.FromArgb(84, 92, 104)
            };

            _txtPath = new TextBox
            {
                Text = Folder,
                ReadOnly = true,
                Location = new Point(96, 82),
                Width = 232,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(250, 251, 253),
                TabStop = false
            };

            var btnBrowse = MakeButton("浏览…");
            btnBrowse.SetBounds(336, 80, 68, 28);
            btnBrowse.Click += Browse;

            var btnOpen = MakeButton("打开");
            btnOpen.SetBounds(410, 80, 68, 28);
            btnOpen.Click += OpenCurrentFolder;

            var hint = new Label
            {
                Text = "双方共享这个文件夹：对方同步过来的文件会放在这里，你放进来的也能同步给对方。",
                AutoSize = true,
                MaximumSize = new Size(420, 0),
                Location = new Point(96, 118),
                ForeColor = Color.FromArgb(152, 158, 168)
            };

            page.Controls.Add(title);
            page.Controls.Add(lblPath);
            page.Controls.Add(_txtPath);
            page.Controls.Add(btnBrowse);
            page.Controls.Add(btnOpen);
            page.Controls.Add(hint);
        }

        // ------------------------------------------------------------ 配对页

        void BuildPairingPage(Panel page)
        {
            var title = new Label
            {
                Text = "配对",
                Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(26, 24),
                ForeColor = Color.FromArgb(30, 36, 46)
            };

            var hint = new Label
            {
                Text = "只有配对过的设备才能同步。程序重启后配对会失效，需要重新配对。",
                AutoSize = true,
                MaximumSize = new Size(470, 0),
                Location = new Point(26, 56),
                ForeColor = Color.FromArgb(152, 158, 168)
            };

            _pairRows = new FlowLayoutPanel
            {
                Location = new Point(20, 96),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Color.White
            };

            _pairStatus = new Label
            {
                AutoSize = false,
                Height = 20,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(120, 128, 140)
            };

            _btnScan = MakeButton("扫描设备");
            _btnScan.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnScan.Click += delegate { DoScan(); };

            page.Controls.Add(_pairRows);
            page.Controls.Add(_btnScan);
            page.Controls.Add(title);
            page.Controls.Add(hint);
            page.Controls.Add(_pairStatus);

            page.Resize += delegate { LayoutPairPage(page); };
            LayoutPairPage(page);
        }

        void LayoutPairPage(Panel page)
        {
            if (_pairRows == null) return;
            if (_pairStatus != null)
                _pairStatus.SetBounds(26, 88, Math.Max(200, page.ClientSize.Width - 52), 20);

            _pairRows.SetBounds(20, 120, Math.Max(200, page.ClientSize.Width - 46),
                Math.Max(120, page.ClientSize.Height - 120 - 10));
            if (_btnScan != null) _btnScan.SetBounds(page.ClientSize.Width - 26 - 88, 22, 88, 30);
            FitRowWidths();
        }

        void FitRowWidths()
        {
            if (_pairRows == null) return;
            int w = Math.Max(200, _pairRows.ClientSize.Width - 26);
            foreach (Control c in _pairRows.Controls) c.Width = w;
        }

        void DoScan()
        {
            _actionMessage = "正在扫描局域网设备…";
            _host.ScanLan();
            _signature = "";

            // 协议扫描（快，只能发现装了本程序的设备）
            if (_scanTimer != null) _scanTimer.Stop();
            _scanTimer = new System.Windows.Forms.Timer();
            _scanTimer.Interval = 1800;
            _scanTimer.Tick += delegate
            {
                _scanTimer.Stop();
                int n = _host.DevicesSnapshot().Count;
                _actionMessage = n == 0
                    ? "协议扫描：没有发现运行本程序的设备"
                    : ("协议扫描：发现 " + n + " 台可配对设备");
                _signature = "";
                RefreshPairList();
            };
            _scanTimer.Start();

            // 网段扫描（慢一点，能发现网段里所有活着的机器）
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<NetScan.Host> hosts = null;
                try { hosts = NetScan.Scan(); }
                catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _scanHosts = hosts ?? new List<NetScan.Host>();
                        _signature = "";
                        RefreshPairList();
                    });
                }
                catch { }
            });

            RefreshPairList();
        }

        void RefreshPairList()
        {
            if (_pairRows == null) return;

            var peers = _host.PeersSnapshot();
            var devices = _host.DevicesSnapshot();

            var sig = string.Join("|", peers.OrderBy(p => p.Id).Select(p => p.Id + "@" + p.Name))
                      + "#" + string.Join("|", devices.OrderBy(d => d.Id).Select(d => d.Id + "@" + d.Host + ":" + d.Port))
                      + "#" + string.Join(",", _scanHosts.Select(h => h.Ip));

            if (sig != _signature)
            {
                _signature = sig;
                RebuildRows(peers, devices);
            }

            UpdateStatus(peers, devices);
        }

        void RebuildRows(List<Peer> peers, List<DeviceInfo> devices)
        {
            _pairRows.SuspendLayout();
            _pairRows.Controls.Clear();

            var pairedIds = new HashSet<string>();
            foreach (var p in peers) pairedIds.Add(p.Id);

            bool any = false;

            foreach (var p in peers)
            {
                var online = devices.Any(d => d.Id == p.Id);
                var peer = p;
                AddRow(peer.Name, peer.Host + ":" + peer.Port + (online ? "   · 在线" : "   · 离线（对方没开程序）"),
                    online, peer.Platform, "取消", delegate
                    {
                        if (MessageBox.Show(this, "确定解除和「" + peer.Name + "」的配对吗？", "解除配对",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        _actionMessage = "已解除与 " + peer.Name + " 的配对";
                        _host.RequestUnpair(peer);
                        _signature = "";
                    });
                any = true;
            }

            foreach (var d in devices.Where(x => !pairedIds.Contains(x.Id)))
            {
                var dev = d;
                AddRow(dev.Name, dev.Host + ":" + dev.Port + "   · 在线", true, dev.Platform, "配对", delegate
                {
                    _actionMessage = "已向 " + dev.Name + " 发送配对请求，等待对方确认…";
                    _host.RequestPair(dev);
                    _signature = "";
                });
                any = true;
            }

            if (!any)
            {
                _pairRows.Controls.Add(new Label
                {
                    Text = "正在搜索局域网里的设备…\r\n\r\n请确认对方已经打开本程序，并且和你在同一个 WiFi 下。",
                    AutoSize = true,
                    MaximumSize = new Size(420, 0),
                    ForeColor = Color.FromArgb(160, 166, 176),
                    Margin = new Padding(6, 16, 0, 0)
                });
            }

            // 网段里有、但没跑本程序的机器
            var knownHosts = new HashSet<string>();
            foreach (var p in peers) knownHosts.Add(p.Host);
            foreach (var d in devices) knownHosts.Add(d.Host);

            var others = _scanHosts.Where(h => !knownHosts.Contains(h.Ip)).ToList();
            if (others.Count > 0)
            {
                _pairRows.Controls.Add(new Label
                {
                    Text = "本网段其它设备（" + others.Count + " 台，未运行本程序）",
                    AutoSize = true,
                    ForeColor = Color.FromArgb(150, 156, 166),
                    Margin = new Padding(6, 14, 0, 4)
                });

                foreach (var h in others)
                {
                    var host = h;
                    AddRow(host.Ip + "    " + host.Vendor, host.Mac + "   · 点「尝试连接」直接试", false,
                        "unknown", "尝试连接", delegate
                        {
                            _actionMessage = "正在连接 " + host.Ip + " …";
                            _host.RequestPairByAddress(host.Ip, 8686);
                            _signature = "";
                        });
                }
            }

            _pairRows.ResumeLayout();
            FitRowWidths();
        }

        void AddRow(string name, string subtitle, bool online, string platform, string action, EventHandler onClick)
        {
            int width = Math.Max(200, _pairRows.ClientSize.Width - 26);

            var row = new Panel
            {
                Width = width,
                Height = 54,
                Margin = new Padding(0, 0, 0, 2),
                BackColor = Color.White
            };
            row.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Color.FromArgb(238, 241, 245)))
                    e.Graphics.DrawLine(pen, 0, row.Height - 1, row.Width, row.Height - 1);
                using (var dot = new SolidBrush(online ? Color.FromArgb(64, 178, 112) : Color.FromArgb(190, 195, 205)))
                    e.Graphics.FillEllipse(dot, 4, 34, 6, 6);
            };

            var pic = new PictureBox
            {
                Image = Icons.For(platform),
                SizeMode = PictureBoxSizeMode.CenterImage,
                Size = new Size(22, 22),
                Location = new Point(20, 14),
                BackColor = Color.Transparent
            };

            var lblName = new Label
            {
                Text = name,
                AutoSize = true,
                Location = new Point(50, 8),
                ForeColor = Color.FromArgb(32, 38, 48)
            };

            var lblSub = new Label
            {
                Text = subtitle,
                AutoSize = true,
                Location = new Point(50, 29),
                ForeColor = Color.FromArgb(150, 156, 166)
            };

            var btn = MakeButton(action);
            btn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btn.SetBounds(row.Width - 96, 11, 76, 30);
            btn.Click += onClick;

            row.Controls.Add(pic);
            row.Controls.Add(lblName);
            row.Controls.Add(lblSub);
            row.Controls.Add(btn);
            row.Resize += delegate { btn.Left = row.Width - 96; };

            _pairRows.Controls.Add(row);
        }

        void UpdateStatus(List<Peer> peers, List<DeviceInfo> devices)
        {
            if (_pairStatus == null) return;

            // 永远先显示已配对台数，临时消息作为后缀，6 秒后淡出
            var baseText = peers.Count == 0
                ? "还没有配对设备，点上方「扫描设备」找一台"
                : ("已配对 " + peers.Count + " 台");

            var note = !string.IsNullOrEmpty(_actionMessage) ? _actionMessage : _host.PairMessage;
            if (note == null) note = "";
            if (note != _lastNote)
            {
                _lastNote = note;
                _noteAt = DateTime.UtcNow;
            }
            if ((DateTime.UtcNow - _noteAt).TotalSeconds > 6) note = "";

            _pairStatus.Text = note.Length == 0 ? baseText : (baseText + "  ·  " + note);
        }

        // ------------------------------------------------------------ 通用

        Button MakeButton(string text)
        {
            var btn = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(60, 68, 80),
                UseMnemonic = false
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(206, 213, 222);
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 242, 248);
            return btn;
        }

        void DrawNavItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var g = e.Graphics;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

            var rect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y + 4, e.Bounds.Width - 16, e.Bounds.Height - 8);

            if (selected)
            {
                using (var bg = new SolidBrush(Color.FromArgb(232, 240, 253)))
                    g.FillRectangle(bg, rect);
            }

            var text = Convert.ToString(_nav.Items[e.Index]);
            var color = selected ? Color.FromArgb(37, 99, 235) : Color.FromArgb(70, 78, 90);
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat())
            {
                format.LineAlignment = StringAlignment.Center;
                format.Alignment = StringAlignment.Near;
                var textRect = new Rectangle(rect.X + 14, rect.Y, rect.Width - 14, rect.Height);
                g.DrawString(text, e.Font, brush, textRect, format);
            }
        }

        void OpenCurrentFolder(object sender, EventArgs e)
        {
            try
            {
                var path = string.IsNullOrEmpty(_txtPath.Text) ? Folder : _txtPath.Text;
                System.IO.Directory.CreateDirectory(path);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打不开这个文件夹：\r\n" + ex.Message, "出错了");
            }
        }

        void Browse(object sender, EventArgs e)
        {
            string picked = null;
            try
            {
                picked = FolderPicker.Pick(this, "选择共享文件夹");
            }
            catch
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "选择共享文件夹";
                    dlg.SelectedPath = Folder;
                    if (dlg.ShowDialog(this) == DialogResult.OK) picked = dlg.SelectedPath;
                }
            }

            if (string.IsNullOrEmpty(picked)) return;

            try
            {
                System.IO.Directory.CreateDirectory(picked);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法使用这个文件夹：\r\n" + ex.Message, "出错了");
                return;
            }

            Folder = picked;
            _txtPath.Text = picked;
        }

        void Commit()
        {
            if (string.IsNullOrEmpty(_txtPath.Text)) _txtPath.Text = Folder;
            Folder = _txtPath.Text;
        }
    }
}
