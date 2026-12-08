package com.lanshare.app;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.DialogInterface;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.provider.DocumentsContract;
import android.provider.Settings;
import android.util.SparseBooleanArray;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.AdapterView;
import android.widget.ArrayAdapter;
import android.widget.Button;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ProgressBar;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

public class MainActivity extends Activity {

    static final int REQ_TREE = 1001;
    static final int REQ_PERM = 1002;

    static class PeerInfo {
        String id = "";
        String name = "";
        String host = "";
        int port;
        String token = "";
        String platform = "";
    }

    SharedPreferences prefs;
    String myId;
    String myName;
    int myPort;
    File folder;

    LanServer server;
    Discovery discovery;

    final List<PeerInfo> peers = new ArrayList<PeerInfo>();
    // 每台已配对设备最近一次用正确 token 连进来的源地址，只有它能给「广播声称的新地址」背书
    final Map<String, String> authIp = new HashMap<String, String>();
    final Map<String, Discovery.Device> devices = new LinkedHashMap<String, Discovery.Device>();
    final Set<String> unchecked = new HashSet<String>();

    final Handler uiHandler = new Handler();
    int sortMode = 0;        // 0=名称 1=大小 2=时间
    boolean sortAsc = true;
    boolean showSettings;
    String lastNote = "";
    long noteAt = 0;
    boolean showPairPage;
    String pairSignature = "";
    String scanMessage = "";

    View screenMain;
    View screenSettings;
    View peerScroll;
    LinearLayout peerChips;
    TextView txtStatus;
    TextView txtCount;
    ListView listFiles;
    ProgressBar bar;
    Button btnSync;

    TextView navTransfer;
    TextView navPair;
    View pageTransfer;
    View pagePair;
    TextView txtFolder2;
    TextView pairStatus;
    LinearLayout pairRows;

    final List<File> files = new ArrayList<File>();

    // ------------------------------------------------------------ 生命周期

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        setContentView(R.layout.activity_main);

        prefs = getSharedPreferences("lanshare", MODE_PRIVATE);

        myId = prefs.getString("id", null);
        if (myId == null) {
            myId = UUID.randomUUID().toString().replace("-", "").substring(0, 8);
            prefs.edit().putString("id", myId).apply();
        }
        myName = prefs.getString("name", Build.MODEL);

        // 配对只在本次运行内有效：重启后必须重新配对，磁盘不留长期凭证
        peers.clear();
        prefs.edit().remove("peers").remove("peerId").remove("peerToken").remove("peerHost").remove("peerPort").apply();

        folder = new File(prefs.getString("folder", defaultFolder()));
        if (!folder.exists()) folder.mkdirs();

        bindViews();
        startServer();
        startDiscovery();
        ensurePermission();
        refreshFiles();
        refreshChips();
        refreshFolderLabel();
        showMain();

        uiHandler.postDelayed(new Runnable() {
            @Override
            public void run() {
                pruneDevices();
                verifyPeers();
                String sig = onlineSignature();
                if (!sig.equals(lastOnlineSig)) {
                    lastOnlineSig = sig;
                    refreshChips();
                }
                if (showSettings && showPairPage) {
                    pairSignature = "";
                    refreshPairRows();
                }
                uiHandler.postDelayed(this, 1500);
            }
        }, 1500);
    }

    String lastOnlineSig = "";

    // 对方上线后确认一次：它是否还认这个 token，不认就说明它重启/重装过，本端配对作废
    final Map<String, Long> verifiedAt = new HashMap<String, Long>();

    void verifyPeers() {
        long now = System.currentTimeMillis();

        List<String> gone = new ArrayList<String>();
        for (String id : verifiedAt.keySet()) {
            if (!devices.containsKey(id)) gone.add(id);
        }
        for (String id : gone) verifiedAt.remove(id);

        // 在线设备每 10 秒确认一次 token 是否还有效
        List<PeerInfo> todo = new ArrayList<PeerInfo>();
        for (PeerInfo p : peers) {
            if (!devices.containsKey(p.id)) continue;
            Long at = verifiedAt.get(p.id);
            if (at == null || now - at > 10000) {
                verifiedAt.put(p.id, now);
                todo.add(p);
            }
        }

        for (final PeerInfo p : todo) {
            new Thread(new Runnable() {
                @Override
                public void run() {
                    pingPeer(p);
                }
            }).start();
        }
    }

    void pingPeer(PeerInfo p) {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL("http://" + p.host + ":" + p.port + "/api/ping").openConnection();
            conn.setRequestMethod("GET");
            conn.setConnectTimeout(4000);
            conn.setReadTimeout(4000);
            conn.setRequestProperty("X-Peer-Id", myId);
            conn.setRequestProperty("X-Token", p.token);

            if (conn.getResponseCode() == 403) {
                final String id = p.id;
                final String name = p.name;
                // 这个 403 可能是「旧 token 的请求还在路上」时对方刚好重新配对完成，
                // 此刻配对表里的 token 已经换了：那就不能拿旧请求的结果去删新配对
                PeerInfo cur = findPeer(id);
                if (cur == null || !PairRules.tokenEquals(cur.token, p.token)) return;
                runOnUiThread(new Runnable() {
                    @Override
                    public void run() {
                        removePeer(id);
                        refreshChips();
                        setStatus("「" + name + "」已重置，配对已失效，请重新配对");
                        if (showSettings && showPairPage) {
                            pairSignature = "";
                            refreshPairRows();
                        }
                    }
                });
            }
        } catch (Exception ignored) {
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    String onlineSignature() {
        StringBuilder sb = new StringBuilder();
        for (String id : devices.keySet()) sb.append(id).append(',');
        return sb.toString();
    }

    @Override
    protected void onResume() {
        super.onResume();
        refreshFiles();
    }

    @Override
    protected void onDestroy() {
        if (server != null) server.stop();
        if (discovery != null) discovery.stop();
        super.onDestroy();
    }

    @Override
    public void onBackPressed() {
        if (showSettings) {
            showMain();
            return;
        }
        super.onBackPressed();
    }

    static String defaultFolder() {
        File base = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
        return new File(base, "LanShare").getAbsolutePath();
    }

    int dp(float v) {
        return (int) (v * getResources().getDisplayMetrics().density + 0.5f);
    }

    // ------------------------------------------------------------ 配对数据

    void loadPeers() {
        peers.clear();
        String raw = prefs.getString("peers", null);
        if (raw == null) {
            String oldId = prefs.getString("peerId", null);
            String oldHost = prefs.getString("peerHost", null);
            if (oldId != null && oldHost != null) {
                PeerInfo p = new PeerInfo();
                p.id = oldId;
                p.name = prefs.getString("peerName", oldId);
                p.host = oldHost;
                p.port = prefs.getInt("peerPort", 0);
                p.token = prefs.getString("peerToken", "");
                p.platform = "windows";
                peers.add(p);
                savePeers();
            }
            return;
        }
        try {
            JSONArray arr = new JSONArray(raw);
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.getJSONObject(i);
                PeerInfo p = new PeerInfo();
                p.id = o.optString("id");
                p.name = o.optString("name");
                p.host = o.optString("host");
                p.port = o.optInt("port");
                p.token = o.optString("token");
                p.platform = o.optString("platform", "windows");
                if (p.id.length() > 0) peers.add(p);
            }
        } catch (Exception ignored) {
        }
    }

    void savePeers() {
        // 配对只在本次运行内有效：不落盘，避免在磁盘留下长期凭证
    }

    PeerInfo findPeer(String id) {
        if (id == null) return null;
        // peers 会被服务线程（handlePing/handleReceive）和 UI 线程同时读写，遍历必须同步
        synchronized (peers) {
            for (PeerInfo p : peers) if (p.id.equals(id)) return p;
            return null;
        }
    }

    void upsertPeer(PeerInfo incoming) {
        synchronized (peers) {
            PeerInfo existing = null;
            for (PeerInfo p : peers) if (p.id.equals(incoming.id)) { existing = p; break; }
            if (existing == null) {
                peers.add(incoming);
            } else {
                if (incoming.name != null && incoming.name.length() > 0) existing.name = incoming.name;
                if (incoming.host != null && incoming.host.length() > 0) existing.host = incoming.host;
                if (incoming.port > 0) existing.port = incoming.port;
                if (incoming.token != null && incoming.token.length() > 0) existing.token = incoming.token;
                if (incoming.platform != null && incoming.platform.length() > 0) existing.platform = incoming.platform;
            }
        }
        savePeers();
    }

    void removePeer(String id) {
        synchronized (peers) {
            for (int i = peers.size() - 1; i >= 0; i--) {
                if (peers.get(i).id.equals(id)) peers.remove(i);
            }
            authIp.remove(id);
        }
        unchecked.remove(id);
        savePeers();
    }

    List<PeerInfo> syncTargets() {
        List<PeerInfo> out = new ArrayList<PeerInfo>();
        for (PeerInfo p : peers) {
            if (devices.containsKey(p.id) && !unchecked.contains(p.id)) out.add(p);
        }
        return out;
    }

    // ------------------------------------------------------------ 界面绑定

    void bindViews() {
        screenMain = findViewById(R.id.screenMain);
        screenSettings = findViewById(R.id.screenSettings);

        peerScroll = findViewById(R.id.peerScroll);
        peerChips = (LinearLayout) findViewById(R.id.peerChips);
        txtStatus = (TextView) findViewById(R.id.txtStatus);
        txtCount = (TextView) findViewById(R.id.txtCount);
        listFiles = (ListView) findViewById(R.id.listFiles);
        bar = (ProgressBar) findViewById(R.id.bar);
        btnSync = (Button) findViewById(R.id.btnSync);

        navTransfer = (TextView) findViewById(R.id.navTransfer);
        navPair = (TextView) findViewById(R.id.navPair);
        pageTransfer = findViewById(R.id.pageTransfer);
        pagePair = findViewById(R.id.pagePair);
        txtFolder2 = (TextView) findViewById(R.id.txtFolder2);
        pairStatus = (TextView) findViewById(R.id.pairStatus);
        pairRows = (LinearLayout) findViewById(R.id.pairRows);

        findViewById(R.id.btnSettings).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                showSettingsScreen();
            }
        });
        findViewById(R.id.btnBack).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                showMain();
            }
        });
        findViewById(R.id.btnRefresh).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                refreshFiles();
                refreshChips();
                setStatus("已刷新");
            }
        });
        findViewById(R.id.btnSort).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                showSortDialog();
            }
        });
        findViewById(R.id.btnDelete).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                deleteSelected();
            }
        });
        findViewById(R.id.btnAll).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                toggleAll();
            }
        });
        btnSync.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                sync();
            }
        });
        findViewById(R.id.btnPickFolder).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                pickFolder();
            }
        });
        findViewById(R.id.btnScan).setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                doScan();
            }
        });
        navTransfer.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                setPairPage(false);
            }
        });
        navPair.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                setPairPage(true);
            }
        });

        listFiles.setOnItemClickListener(new AdapterView.OnItemClickListener() {
            @Override
            public void onItemClick(AdapterView<?> parent, View view, int position, long id) {
                updateCount();
            }
        });
    }

    void showMain() {
        showSettings = false;
        screenMain.setVisibility(View.VISIBLE);
        screenSettings.setVisibility(View.GONE);
    }

    void showSettingsScreen() {
        showSettings = true;
        screenMain.setVisibility(View.GONE);
        screenSettings.setVisibility(View.VISIBLE);
        refreshFolderLabel();
        setPairPage(showPairPage);
    }

    void setPairPage(boolean pairing) {
        showPairPage = pairing;
        pageTransfer.setVisibility(pairing ? View.GONE : View.VISIBLE);
        pagePair.setVisibility(pairing ? View.VISIBLE : View.GONE);

        navTransfer.setTextColor(pairing ? 0xFF464E5A : 0xFF2563EB);
        navTransfer.setBackgroundColor(pairing ? 0x00000000 : 0xFFE8F0FE);
        navPair.setTextColor(pairing ? 0xFF2563EB : 0xFF464E5A);
        navPair.setBackgroundColor(pairing ? 0xFFE8F0FE : 0x00000000);

        if (pairing) {
            pairSignature = "";
            refreshPairRows();
        }
    }

    void refreshFolderLabel() {
        if (txtFolder2 != null) txtFolder2.setText(folder.getAbsolutePath());
    }

    // ------------------------------------------------------------ 主页面设备条

    void refreshChips() {
        if (peerChips == null) return;
        peerChips.removeAllViews();

        List<PeerInfo> visible = new ArrayList<PeerInfo>();
        for (PeerInfo p : peers) {
            if (devices.containsKey(p.id)) visible.add(p);
        }

        if (visible.isEmpty()) {
            peerScroll.setVisibility(View.VISIBLE);
            TextView hint = new TextView(this);
            hint.setText(peers.isEmpty()
                    ? "还没有配对设备，点右上角 ⚙ 去配对"
                    : "没有在线的配对设备（对方打开程序后会自动出现）");
            hint.setTextSize(12);
            hint.setTextColor(0xFFA0A6B0);
            hint.setPadding(0, dp(8), 0, dp(4));
            peerChips.addView(hint);
            btnSync.setText("同步");
            return;
        }

        peerScroll.setVisibility(View.VISIBLE);

        // 一行放不下就换到下一行
        int avail = getResources().getDisplayMetrics().widthPixels - dp(28);
        LinearLayout row = newChipRow();
        int used = 0;

        for (final PeerInfo p : visible) {
            LinearLayout chip = buildChip(p);
            chip.measure(View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED),
                    View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED));
            int w = chip.getMeasuredWidth() + dp(8);
            if (used > 0 && used + w > avail) {
                peerChips.addView(row);
                row = newChipRow();
                used = 0;
            }
            row.addView(chip);
            used += w;
        }
        peerChips.addView(row);

        updateSyncButton();
    }

    LinearLayout newChipRow() {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.HORIZONTAL);
        r.setLayoutParams(new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT));
        return r;
    }

    LinearLayout buildChip(final PeerInfo p) {
        final boolean on = !unchecked.contains(p.id);

        LinearLayout chip = new LinearLayout(this);
        chip.setOrientation(LinearLayout.HORIZONTAL);
        chip.setGravity(Gravity.CENTER_VERTICAL);
        chip.setPadding(dp(8), dp(6), dp(10), dp(6));

        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius(dp(16));
        bg.setColor(on ? 0xFFE8F0FE : 0xFFFFFFFF);
        bg.setStroke(dp(1), on ? 0xFF93BBF5 : 0xFFD6DCE4);
        chip.setBackground(bg);

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.rightMargin = dp(8);
        lp.bottomMargin = dp(4);
        chip.setLayoutParams(lp);

        final android.widget.CheckBox cb = new android.widget.CheckBox(this);
        cb.setChecked(on);
        cb.setPadding(0, 0, 0, 0);
        chip.addView(cb);

        TextView name = new TextView(this);
        boolean online = devices.containsKey(p.id);
        name.setText(("android".equals(p.platform) ? "📱 " : "💻 ") + p.name + (online ? "" : "  · 离线"));
        name.setTextSize(13);
        name.setTextColor(online ? (on ? 0xFF2563EB : 0xFF282E38) : 0xFF9AA3AE);
        chip.addView(name);

        cb.setOnCheckedChangeListener(new android.widget.CompoundButton.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(android.widget.CompoundButton b, boolean checked) {
                if (checked) unchecked.remove(p.id);
                else unchecked.add(p.id);
                updateSyncButton();
            }
        });

        View.OnClickListener pick = new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                cb.setChecked(!cb.isChecked());
            }
        };
        name.setOnClickListener(pick);
        chip.setOnClickListener(pick);

        return chip;
    }
    void updateSyncButton() {
        List<PeerInfo> targets = syncTargets();
        if (targets.isEmpty()) btnSync.setText("同步");
        else if (targets.size() == 1) btnSync.setText("同步到 " + targets.get(0).name);
        else btnSync.setText("同步到 " + targets.size() + " 台设备");
    }

    // ------------------------------------------------------------ 配对页

    void doScan() {
        scanMessage = "正在扫描局域网设备…";
        if (discovery != null) discovery.broadcastNow();
        pairSignature = "";
        refreshPairRows();

        pairRows.postDelayed(new Runnable() {
            @Override
            public void run() {
                if (isFinishing()) return;
                int n = hostCount();
                scanMessage = n == 0
                        ? "没有发现运行本程序的设备。安卓无法扫描无响应的设备（需要 root），请确认对方已打开程序。"
                        : ("扫描完成，发现 " + n + " 台可配对设备");
                pairSignature = "";
                refreshPairRows();
            }
        }, 1600);
    }

    int hostCount() {
        return devices.size();
    }

    void pruneDevices() {
        long cutoff = System.currentTimeMillis() - 12000;
        List<String> dead = new ArrayList<String>();
        for (Discovery.Device d : devices.values()) {
            if (d.lastSeen < cutoff) dead.add(d.id);
        }
        for (String id : dead) devices.remove(id);
    }

    void refreshPairRows() {
        if (pairRows == null) return;
        pruneDevices();

        StringBuilder sig = new StringBuilder();
        for (PeerInfo p : peers) sig.append(p.id).append(p.host).append(p.port).append(';');
        for (Discovery.Device d : devices.values()) sig.append(d.id).append(d.host).append(d.port).append(';');

        if (!sig.toString().equals(pairSignature)) {
            pairSignature = sig.toString();
            buildPairRows();
        }

        if (pairStatus != null) {
            String base = peers.isEmpty()
                    ? "还没有配对设备，点「扫描设备」找一台"
                    : ("已配对 " + peers.size() + " 台");
            String note = scanMessage == null ? "" : scanMessage;
            if (!note.equals(lastNote)) {
                lastNote = note;
                noteAt = System.currentTimeMillis();
            }
            if (System.currentTimeMillis() - noteAt > 6000) note = "";
            pairStatus.setText(note.length() == 0 ? base : (base + "  ·  " + note));
        }
    }

    void buildPairRows() {
        pairRows.removeAllViews();

        Set<String> pairedIds = new HashSet<String>();
        for (PeerInfo p : peers) pairedIds.add(p.id);

        boolean any = false;

        for (final PeerInfo p : peers) {
            boolean online = devices.containsKey(p.id);
            addPairRow(("android".equals(p.platform) ? "📱 " : "💻 ") + p.name,
                    p.host + ":" + p.port + (online ? "   · 在线" : "   · 离线"),
                    online ? 0xFF40B270 : 0xFFBEC3CD,
                    "取消", new View.OnClickListener() {
                        @Override
                        public void onClick(View v) {
                            confirmUnpair(p);
                        }
                    });
            any = true;
        }

        for (final Discovery.Device d : devices.values()) {
            if (pairedIds.contains(d.id)) continue;
            addPairRow(("android".equals(d.platform) ? "📱 " : "💻 ") + d.name,
                    d.host + ":" + d.port + "   · 在线",
                    0xFF40B270, "配对", new View.OnClickListener() {
                        @Override
                        public void onClick(View v) {
                            scanMessage = "已向 " + d.name + " 发送配对请求，等待对方确认…";
                            connectTo(d);
                            pairSignature = "";
                            refreshPairRows();
                        }
                    });
            any = true;
        }

        if (!any) {
            TextView empty = new TextView(this);
            empty.setText("正在搜索局域网里的设备…\n\n请确认对方已经打开本程序，并连在同一个 WiFi 下。");
            empty.setTextSize(12);
            empty.setTextColor(0xFFA0A6B0);
            empty.setPadding(0, dp(14), 0, 0);
            pairRows.addView(empty);
        }
    }

    void addPairRow(String name, String subtitle, int dotColor, String action, View.OnClickListener onClick) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(0, dp(10), 0, dp(10));

        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setLayoutParams(new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f));

        TextView tvName = new TextView(this);
        tvName.setText(name);
        tvName.setTextSize(14);
        tvName.setTextColor(0xFF20262E);

        TextView tvSub = new TextView(this);
        tvSub.setText("● " + subtitle);
        tvSub.setTextSize(11);
        tvSub.setTextColor(dotColor);
        tvSub.setPadding(0, dp(2), 0, 0);
        tvSub.setSingleLine(true);
        tvSub.setEllipsize(android.text.TextUtils.TruncateAt.END);

        col.addView(tvName);
        col.addView(tvSub);

        Button btn = new Button(this);
        btn.setText(action);
        btn.setTextSize(13);
        btn.setMinWidth(0);
        btn.setMinimumWidth(0);
        btn.setPadding(dp(12), dp(2), dp(12), dp(2));
        btn.setOnClickListener(onClick);

        row.addView(col);
        row.addView(btn);

        View divider = new View(this);
        divider.setLayoutParams(new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, 1));
        divider.setBackgroundColor(0xFFEEF1F5);

        pairRows.addView(row);
        pairRows.addView(divider);
    }

    // ------------------------------------------------------------ 服务

    void startServer() {
        try {
            server = new LanServer(0, new LanServer.Handler() {
                @Override
                public void handle(LanServer.Req req, LanServer.Res res) throws Exception {
                    dispatch(req, res);
                }
            });
            myPort = server.start();
        } catch (Exception e) {
            toast("本地服务启动失败：" + e.getMessage());
        }
    }

    void startDiscovery() {
        if (myPort <= 0) return;
        discovery = new Discovery(myId, myName, myPort, new Discovery.Listener() {
            @Override
            public void onDevice(final Discovery.Device d) {
                runOnUiThread(new Runnable() {
                    @Override
                    public void run() {
                        devices.put(d.id, d);
                        // 广播只用于发现：地址不能照广播直接改，否则同网段任何人发个 hello
                        // 就能把已配对设备的地址改到它自己那里，之后推送的文件就会流过去。
                        // 只有「地址本来就是这个」或「对端刚用正确 token 从这个地址连进来过」才接受。
                        PeerInfo p = findPeer(d.id);
                        if (p != null && (!d.host.equals(p.host) || d.port != p.port)) {
                            synchronized (peers) {
                                String lastAuth = authIp.get(p.id);
                                if (PairRules.acceptAddressFromBroadcast(p.host, lastAuth, d.host)) {
                                    p.host = d.host;
                                    p.port = d.port;
                                    if (d.platform != null && d.platform.length() > 0) p.platform = d.platform;
                                }
                            }
                        }
                        if (showPairPage) {
                            pairSignature = "";
                            refreshPairRows();
                        }
                    }
                });
            }
        });
        discovery.start();
    }

    void ensurePermission() {
        if (Build.VERSION.SDK_INT >= 30) {
            if (!Environment.isExternalStorageManager()) {
                try {
                    startActivity(new Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
                            Uri.parse("package:" + getPackageName())));
                } catch (Exception e) {
                    try {
                        startActivity(new Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION));
                    } catch (Exception ignored) {
                        toast("请手动到设置里给本应用「所有文件访问权限」");
                    }
                }
            }
        } else if (checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{
                    Manifest.permission.WRITE_EXTERNAL_STORAGE,
                    Manifest.permission.READ_EXTERNAL_STORAGE}, REQ_PERM);
        }
    }

    // ------------------------------------------------------------ 文件夹

    void pickFolder() {
        try {
            Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE);
            i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION
                    | Intent.FLAG_GRANT_WRITE_URI_PERMISSION
                    | Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);
            startActivityForResult(i, REQ_TREE);
        } catch (Exception e) {
            toast("这个系统没有可用的文件选择器");
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != REQ_TREE || resultCode != RESULT_OK || data == null || data.getData() == null) return;

        String path = treeToPath(data.getData());
        if (path == null) {
            toast("这个位置不支持，请选内部存储下的目录");
            return;
        }
        File f = new File(path);
        if (!f.exists() && !f.mkdirs()) {
            toast("无法创建目录");
            return;
        }
        folder = f;
        prefs.edit().putString("folder", path).apply();
        refreshFolderLabel();
        refreshFiles();
        setStatus("共享文件夹已切换");
    }

    static String treeToPath(Uri uri) {
        try {
            String docId = DocumentsContract.getTreeDocumentId(uri);
            String[] parts = docId.split(":", 2);
            if (parts.length != 2) return null;
            String vol = parts[0];
            String rel = parts[1];
            String base;
            if ("primary".equalsIgnoreCase(vol)) {
                base = Environment.getExternalStorageDirectory().getAbsolutePath();
            } else {
                base = "/storage/" + vol;
            }
            return rel.length() == 0 ? base : base + "/" + rel;
        } catch (Exception e) {
            return null;
        }
    }

    // ------------------------------------------------------------ 文件列表

    void refreshFiles() {
        files.clear();
        File[] list = folder.listFiles();
        if (list != null) {
            for (File f : list) {
                String n = f.getName();
                if (n.startsWith(".") || n.endsWith(".part")) continue;
                files.add(f);
            }
            Collections.sort(files, new Comparator<File>() {
                @Override
                public int compare(File a, File b) {
                    // 文件夹永远排在文件前面
                    if (a.isDirectory() != b.isDirectory()) return a.isDirectory() ? -1 : 1;

                    int c;
                    if (sortMode == 1) c = Long.compare(a.length(), b.length());
                    else if (sortMode == 2) c = Long.compare(a.lastModified(), b.lastModified());
                    else c = a.getName().compareToIgnoreCase(b.getName());
                    return sortAsc ? c : -c;
                }
            });
        }

        List<String> names = new ArrayList<String>();
        for (File f : files) {
            names.add(f.isDirectory() ? (f.getName() + "    （文件夹）")
                    : (f.getName() + "    " + formatSize(f.length())));
        }

        listFiles.setAdapter(new ArrayAdapter<String>(this,
                android.R.layout.simple_list_item_multiple_choice, names));
        updateCount();
    }

    void updateCount() {
        SparseBooleanArray checked = listFiles.getCheckedItemPositions();
        int n = 0;
        for (int i = 0; i < checked.size(); i++) {
            if (checked.valueAt(i) && checked.keyAt(i) < files.size()) n++;
        }
        txtCount.setText("已选 " + n + " 项");
    }

    void deleteSelected() {
        final List<File> selected = new ArrayList<File>();
        SparseBooleanArray checked = listFiles.getCheckedItemPositions();
        for (int i = 0; i < checked.size(); i++) {
            int pos = checked.keyAt(i);
            if (checked.valueAt(i) && pos >= 0 && pos < files.size()) selected.add(files.get(pos));
        }

        if (selected.isEmpty()) {
            toast("先勾选要删除的文件或文件夹");
            return;
        }

        StringBuilder names = new StringBuilder();
        for (int i = 0; i < selected.size() && i < 5; i++) {
            names.append("\n").append(selected.get(i).getName());
        }
        if (selected.size() > 5) names.append("\n…");

        new AlertDialog.Builder(this)
                .setTitle("删除 " + selected.size() + " 项")
                .setMessage("确定删除以下内容吗？删除后不可恢复。" + names)
                .setPositiveButton("删除", new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface d, int w) {
                        doDelete(selected);
                    }
                })
                .setNegativeButton("取消", null)
                .show();
    }

    void doDelete(List<File> items) {
        int ok = 0;
        List<String> errors = new ArrayList<String>();
        for (File f : items) {
            try {
                if (deleteRecursive(f)) ok++;
                else errors.add(f.getName() + "：删除失败");
            } catch (Exception e) {
                errors.add(f.getName() + "：" + e.getMessage());
            }
        }

        refreshFiles();
        if (errors.isEmpty()) {
            setStatus("已删除 " + ok + " 项");
            toast("已删除 " + ok + " 项");
        } else {
            setStatus("删除完成：成功 " + ok + "，失败 " + errors.size());
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < errors.size() && i < 10; i++) sb.append(errors.get(i)).append("\n");
            new AlertDialog.Builder(this)
                    .setTitle("有 " + errors.size() + " 项删除失败")
                    .setMessage(sb.toString())
                    .setPositiveButton("知道了", null)
                    .show();
        }
    }

    static boolean deleteRecursive(File f) {
        if (f.isDirectory()) {
            File[] children = f.listFiles();
            if (children != null) {
                for (File c : children) deleteRecursive(c);
            }
        }
        return f.delete();
    }

    void showSortDialog() {
        final String[] items = {"名称 ↑", "名称 ↓", "大小 ↑", "大小 ↓", "修改时间 ↑", "修改时间 ↓"};
        int checked = sortMode * 2 + (sortAsc ? 0 : 1);
        new AlertDialog.Builder(this)
                .setTitle("排序方式")
                .setSingleChoiceItems(items, checked, new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface d, int which) {
                        sortMode = which / 2;
                        sortAsc = (which % 2 == 0);
                        d.dismiss();
                        refreshFiles();
                        setStatus("已按 " + items[which] + " 排序");
                    }
                })
                .setNegativeButton("取消", null)
                .show();
    }

    void toggleAll() {
        boolean allChecked = !files.isEmpty();
        for (int i = 0; i < files.size(); i++) {
            if (!listFiles.isItemChecked(i)) {
                allChecked = false;
                break;
            }
        }
        for (int i = 0; i < files.size(); i++) listFiles.setItemChecked(i, !allChecked);
        updateCount();
    }

    // ------------------------------------------------------------ 配对操作

    void confirmUnpair(final PeerInfo peer) {
        new AlertDialog.Builder(this)
                .setTitle("解除配对")
                .setMessage("确定解除和「" + peer.name + "」的配对吗？解除后不能再互相同步。")
                .setPositiveButton("解除", new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface d, int w) {
                        doUnpair(peer);
                    }
                })
                .setNegativeButton("取消", null)
                .show();
    }

    void doUnpair(final PeerInfo peer) {
        removePeer(peer.id);
        refreshChips();
        pairSignature = "";
        refreshPairRows();
        toast("已解除与 " + peer.name + " 的配对");

        new Thread(new Runnable() {
            @Override
            public void run() {
                try {
                    HttpURLConnection conn = (HttpURLConnection)
                            new URL("http://" + peer.host + ":" + peer.port + "/api/unpair").openConnection();
                    conn.setRequestMethod("POST");
                    conn.setDoOutput(true);
                    conn.setFixedLengthStreamingMode(0);
                    conn.setConnectTimeout(4000);
                    conn.setReadTimeout(4000);
                    conn.setRequestProperty("X-Peer-Id", myId);
                    conn.setRequestProperty("X-Token", peer.token);
                    conn.getOutputStream().close();
                    conn.getResponseCode();
                    conn.disconnect();
                } catch (Exception ignored) {
                }
            }
        }).start();
    }

    void connectTo(final Discovery.Device device) {
        new Thread(new Runnable() {
            @Override
            public void run() {
                try {
                    final String token = randomHex(24);
                    JSONObject body = new JSONObject();
                    body.put("id", myId);
                    body.put("name", myName);
                    body.put("port", myPort);
                    body.put("token", token);
                    body.put("platform", "android");
                    JSONArray ips = new JSONArray();
                    for (String ip : Discovery.localIps()) ips.put(ip);
                    body.put("ips", ips);

                    String resp = httpPost("http://" + device.host + ":" + device.port + "/api/pair/request",
                            body.toString().getBytes("UTF-8"));
                    JSONObject r = new JSONObject(resp);
                    if (!r.optBoolean("ok")) {
                        toast("电脑拒绝了配对");
                        scanMessage = "电脑拒绝了配对";
                        return;
                    }

                    PeerInfo p = new PeerInfo();
                    p.id = device.id;
                    p.name = device.name;
                    p.host = device.host;
                    p.port = device.port;
                    p.token = token;
                    p.platform = device.platform;
                    upsertPeer(p);
                    // 换了 token 就是一次全新的配对：旧地址不再享有「可信」待遇，
                    // 否则那个 IP 后来归别人所有时，广播还能把地址改回去
                    synchronized (peers) {
                        authIp.remove(p.id);
                    }

                    runOnUiThread(new Runnable() {
                        @Override
                        public void run() {
                            refreshChips();
                            scanMessage = "已与 " + device.name + " 配对";
                            pairSignature = "";
                            refreshPairRows();
                            toast("已与 " + device.name + " 配对");
                        }
                    });
                } catch (Exception e) {
                    scanMessage = "连接失败：" + e.getMessage();
                    runOnUiThread(new Runnable() {
                        @Override
                        public void run() {
                            pairSignature = "";
                            refreshPairRows();
                            toast("连接失败，对方可能没有安装或没有打开程序");
                        }
                    });
                }
            }
        }).start();
    }

    // ------------------------------------------------------------ HTTP 分发

    void dispatch(LanServer.Req req, LanServer.Res res) throws Exception {
        if ("/api/info".equals(req.path)) {
            JSONObject o = new JSONObject();
            o.put("id", myId);
            o.put("name", myName);
            o.put("port", myPort);
            res.sendJson(200, o.toString());
            return;
        }
        if ("/api/pair/request".equals(req.path)) {
            handlePairRequest(req, res);
            return;
        }

        if ("/api/unpair".equals(req.path)) {
            handleUnpair(req, res);
            return;
        }
        if ("/api/ping".equals(req.path)) {
            handlePing(req, res);
            return;
        }
        if ("/api/receive".equals(req.path)) {
            handleReceive(req, res);
            return;
        }
        res.sendJson(404, "{\"error\":\"not found\"}");
    }

    void handlePairRequest(final LanServer.Req req, LanServer.Res res) throws Exception {
        JSONObject o = new JSONObject(req.readBodyText());
        final String id = o.optString("id");
        final String name = o.optString("name", req.remoteIp);
        final int port = o.optInt("port", 0);
        final String token = o.optString("token");
        final String platform = o.optString("platform", "windows");
        final String remoteIp = req.remoteIp;

        if (id.length() == 0 || port <= 0 || token.length() == 0) {
            res.sendJson(400, "{\"error\":\"missing field\"}");
            return;
        }

        List<String> ips = new ArrayList<String>();
        JSONArray arr = o.optJSONArray("ips");
        if (arr != null) for (int i = 0; i < arr.length(); i++) ips.add(arr.optString(i));
        final String host = Discovery.pickHost(ips, remoteIp);

        final PeerInfo exist = findPeer(id);

        // 只有「请求方持有旧 token」才允许免确认地更新地址；其余一律要用户点头。
        // 旧 token 只能由用户同意来替换，所以这条分支不会成为替换 token 的后门。
        PairRules.Action action = PairRules.decide(exist != null,
                exist == null ? null : exist.token, req.header("X-Token"));

        if (action == PairRules.Action.UPDATE_ADDRESS) {
            exist.host = host;
            exist.port = port;
            if (name.length() > 0) exist.name = name;
            if (platform.length() > 0) exist.platform = platform;
            res.sendJson(200, "{\"ok\":true,\"already\":true}");
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    refreshChips();
                    pairSignature = "";
                    if (showPairPage) refreshPairRows();
                }
            });
            return;
        }

        if (!acquirePairDialog()) {
            // 已经有一个确认框在等用户：直接回绝，别让一堆请求刷出满屏弹窗
            res.sendJson(200, "{\"ok\":false,\"busy\":true}");
            return;
        }

        try {
            final String oldHost = exist == null ? null : exist.host;

            final CountDownLatch latch = new CountDownLatch(1);
            final boolean[] accepted = new boolean[]{false};

            final int timeoutSec = 60;
            final AlertDialog[] dlgRef = new AlertDialog[1];
            final int[] left = new int[]{timeoutSec};
            final Runnable[] ticker = new Runnable[1];

            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    ticker[0] = new Runnable() {
                        @Override
                        public void run() {
                            if (dlgRef[0] == null || !dlgRef[0].isShowing()) return;
                            left[0]--;
                            if (left[0] <= 0) {
                                // 超时：撤掉弹窗并立刻放行，别让请求方白等
                                dlgRef[0].dismiss();
                                accepted[0] = false;
                                latch.countDown();
                                return;
                            }
                            dlgRef[0].setMessage(pairMessage(name, remoteIp, left[0], oldHost));
                            uiHandler.postDelayed(ticker[0], 1000);
                        }
                    };

                    dlgRef[0] = new AlertDialog.Builder(MainActivity.this)
                            .setTitle("配对请求")
                            .setMessage(pairMessage(name, remoteIp, timeoutSec, oldHost))
                            .setPositiveButton("同意", new DialogInterface.OnClickListener() {
                                @Override
                                public void onClick(DialogInterface d, int w) {
                                    uiHandler.removeCallbacks(ticker[0]);
                                    accepted[0] = true;
                                    latch.countDown();
                                }
                            })
                            .setNegativeButton("拒绝", new DialogInterface.OnClickListener() {
                                @Override
                                public void onClick(DialogInterface d, int w) {
                                    uiHandler.removeCallbacks(ticker[0]);
                                    accepted[0] = false;
                                    latch.countDown();
                                }
                            })
                            .setCancelable(false)
                            .create();
                    dlgRef[0].show();
                    uiHandler.postDelayed(ticker[0], 1000);
                }
            });

            boolean ok = latch.await(timeoutSec + 5, TimeUnit.SECONDS) && accepted[0];
            if (!ok) {
                runOnUiThread(new Runnable() {
                    @Override
                    public void run() {
                        if (dlgRef[0] != null && dlgRef[0].isShowing()) dlgRef[0].dismiss();
                    }
                });
                // 用户没同意：配对表一个字节都不动
                res.sendJson(200, "{\"ok\":false}");
                return;
            }
        } finally {
            releasePairDialog();
        }

        // 用户点了同意，才允许新增或替换这条配对（替换意味着换掉 token）
        PeerInfo p = new PeerInfo();
        p.id = id;
        p.name = name;
        p.host = host;
        p.port = port;
        p.token = token;
        p.platform = platform;
        // 替换在同一个锁里完成，中间不留「查不到这个 id」的窗口，否则并发的 ping 会收到 403
        synchronized (peers) {
            authIp.remove(id);
        }
        upsertPeer(p);

        res.sendJson(200, "{\"ok\":true}");
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                refreshChips();
                scanMessage = "已与 " + name + " 配对";
                pairSignature = "";
                if (showPairPage) refreshPairRows();
                toast("已与 " + name + " 配对");
            }
        });
    }

    static String pairMessage(String name, String ip, int sec, String oldHost) {
        if (oldHost == null) {
            return "「" + name + "」 (" + ip + ") 请求与你配对。\n\n同意后双方就能互相同步文件。\n\n"
                    + sec + " 秒内未响应将自动拒绝";
        }
        return "已经与「" + name + "」配对（原地址 " + oldHost + "）。\n\n"
                + "现在收到来自 " + ip + " 的重新配对请求。\n\n"
                + "如果不是你刚重启过对方，请点「拒绝」。\n\n"
                + sec + " 秒内未响应将自动拒绝";
    }

    // 同一时刻只处理一个配对弹窗，避免被一堆请求刷出满屏确认框
    boolean pairDialogBusy;

    synchronized boolean acquirePairDialog() {
        if (pairDialogBusy) return false;
        pairDialogBusy = true;
        return true;
    }

    synchronized void releasePairDialog() {
        pairDialogBusy = false;
    }

    void handleUnpair(LanServer.Req req, LanServer.Res res) throws Exception {
        String pid = req.header("X-Peer-Id");
        String token = req.header("X-Token");
        PeerInfo p = findPeer(pid);
        if (p == null || !PairRules.tokenEquals(p.token, token)) {
            res.sendJson(403, "{\"error\":\"unauthorized\"}");
            return;
        }
        removePeer(pid);
        res.sendJson(200, "{\"ok\":true}");
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                refreshChips();
                pairSignature = "";
                if (showPairPage) refreshPairRows();
            }
        });
    }

    // 对方用来确认配对是否还有效
    void handlePing(LanServer.Req req, LanServer.Res res) throws Exception {
        String pid = req.header("X-Peer-Id");
        String token = req.header("X-Token");
        PeerInfo p = findPeer(pid);
        if (p == null || !PairRules.tokenEquals(p.token, token)) {
            res.sendJson(403, "{\"error\":\"unauthorized\"}");
            return;
        }
        // 对方带着正确 token 连进来：把这次 TCP 源地址记成它可信的地址。
        // 这是唯一能让「广播声称的新地址」生效的依据，且不需要把 token 发给任何人。
        synchronized (peers) {
            authIp.put(p.id, req.remoteIp);
        }
        res.sendJson(200, "{\"ok\":true}");
    }

    void handleReceive(LanServer.Req req, LanServer.Res res) throws Exception {
        String pid = req.header("X-Peer-Id");
        String token = req.header("X-Token");
        PeerInfo peer = findPeer(pid);
        if (peer == null || !PairRules.tokenEquals(peer.token, token)) {
            res.sendJson(403, "{\"error\":\"unauthorized\"}");
            return;
        }
        synchronized (peers) {
            authIp.put(peer.id, req.remoteIp);
        }

        String rel = req.query("path");
        if (rel == null || rel.length() == 0) {
            res.sendJson(400, "{\"error\":\"missing path\"}");
            return;
        }

        final File target = safeJoin(folder, rel);
        if (target == null) {
            res.sendJson(400, "{\"error\":\"bad path\"}");
            return;
        }

        File parent = target.getParentFile();
        if (parent != null && !parent.exists()) parent.mkdirs();

        File tmp = new File(target.getAbsolutePath() + ".part");
        FileOutputStream fos = null;
        try {
            fos = new FileOutputStream(tmp);
            req.copyBody(fos);
            fos.flush();
            fos.close();
            fos = null;
            if (target.exists()) target.delete();
            if (!tmp.renameTo(target)) throw new Exception("写入失败");
        } catch (Exception e) {
            if (fos != null) {
                try {
                    fos.close();
                } catch (Exception ignored) {
                }
            }
            if (tmp.exists()) tmp.delete();
            res.sendJson(500, "{\"error\":\"" + LanServer.esc(e.getMessage()) + "\"}");
            return;
        }

        res.sendJson(200, "{\"ok\":true}");
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                refreshFiles();
                setStatus("收到 " + target.getName());
                toast("收到 " + target.getName());
            }
        });
    }

    // ------------------------------------------------------------ 同步

    void sync() {
        final List<PeerInfo> targets = syncTargets();
        if (targets.isEmpty()) {
            toast("没有勾选任何设备。先到设置 → 配对选项 里配对");
            return;
        }

        final List<File> selected = new ArrayList<File>();
        SparseBooleanArray checked = listFiles.getCheckedItemPositions();
        for (int i = 0; i < checked.size(); i++) {
            int pos = checked.keyAt(i);
            if (checked.valueAt(i) && pos >= 0 && pos < files.size()) selected.add(files.get(pos));
        }
        if (selected.isEmpty()) {
            toast("先勾选要同步的文件或文件夹");
            return;
        }

        final List<File> expanded = new ArrayList<File>();
        for (File f : selected) expand(f, expanded);
        if (expanded.isEmpty()) {
            toast("选中的内容里没有文件");
            return;
        }

        btnSync.setEnabled(false);
        bar.setProgress(0);
        setStatus("准备同步 " + expanded.size() + " 个文件到 " + targets.size() + " 台设备…");

        new Thread(new Runnable() {
            @Override
            public void run() {
                int ok = 0;
                int failed = 0;
                int attempted = 0;
                List<String> errors = new ArrayList<String>();
                List<String> stalePeers = new ArrayList<String>();
                int total = targets.size() * expanded.size();
                int done = 0;

                for (PeerInfo peer : targets) {
                    boolean peerDead = false;
                    for (int i = 0; i < expanded.size(); i++) {
                        if (peerDead) continue;
                        final File f = expanded.get(i);
                        final String rel = relative(folder, f);
                        done++;
                        final String label = "同步到 " + peer.name + "  " + done + "/" + total + "：" + rel;
                        runOnUiThread(new Runnable() {
                            @Override
                            public void run() {
                                setStatus(label);
                            }
                        });

                        attempted++;
                        String err = pushFile(peer, f, rel);
                        if (err == null) ok++;
                        else {
                            failed++;
                            errors.add(peer.name + " / " + rel + "：" + err);
                            if (err.contains("403")) stalePeers.add(peer.id);
                            else if (!err.startsWith("HTTP")) peerDead = true;
                        }
                    }
                    if (peerDead) errors.add(peer.name + " 连不上，该设备的剩余文件已跳过");
                }

                final int okCount = ok;
                final int failedCount = failed;
                final int triedCount = attempted;
                final List<String> errs = errors;
                final List<String> stale = stalePeers;
                runOnUiThread(new Runnable() {
                    @Override
                    public void run() {
                        btnSync.setEnabled(true);
                        bar.setProgress(0);
                        for (String id : stale) removePeer(id);
                        if (!stale.isEmpty()) {
                            refreshChips();
                            scanMessage = "对方重启过，配对已失效";
                            setStatus("对方重启过，配对已失效");
                            new AlertDialog.Builder(MainActivity.this)
                                    .setTitle("需要重新配对")
                                    .setMessage("对方重启过程序，之前的配对已经失效，已自动解除。\n\n请到 设置 → 配对选项 重新配对。")
                                    .setPositiveButton("知道了", null)
                                    .show();
                            return;
                        }
                        if (errs.isEmpty()) {
                            setStatus("完成：" + expanded.size() + " 个文件 已同步到 " + targets.size() + " 台设备");
                            toast("同步完成：" + expanded.size() + " 个文件 → " + targets.size() + " 台设备");
                        } else {
                            int transfers = triedCount;
                            setStatus("完成：" + transfers + " 次传输，成功 " + okCount + "，失败 " + failedCount);
                            showErrors(errs, failedCount);
                        }
                    }
                });
            }
        }).start();
    }

    void showErrors(List<String> errors, int failedCount) {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < errors.size() && i < 10; i++) sb.append(errors.get(i)).append("\n");
        new AlertDialog.Builder(this)
                .setTitle("有 " + failedCount + " 次传输失败")
                .setMessage(sb.toString())
                .setPositiveButton("知道了", null)
                .show();
    }

    String pushFile(PeerInfo peer, File f, String rel) {
        HttpURLConnection conn = null;
        try {
            String url = "http://" + peer.host + ":" + peer.port
                    + "/api/receive?path=" + URLEncoder.encode(rel, "UTF-8");
            conn = (HttpURLConnection) new URL(url).openConnection();
            conn.setRequestMethod("POST");
            conn.setDoOutput(true);
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(300000);
            conn.setFixedLengthStreamingMode(f.length());
            conn.setRequestProperty("Content-Type", "application/octet-stream");
            conn.setRequestProperty("X-Peer-Id", myId);
            conn.setRequestProperty("X-Token", peer.token);

            InputStream in = new FileInputStream(f);
            OutputStream out = conn.getOutputStream();
            byte[] buf = new byte[65536];
            long sent = 0;
            long total = f.length();
            int lastPct = -1;
            int n;
            while ((n = in.read(buf)) > 0) {
                out.write(buf, 0, n);
                sent += n;
                if (total > 0) {
                    final int pct = (int) (sent * 100 / total);
                    if (pct != lastPct) {
                        lastPct = pct;
                        runOnUiThread(new Runnable() {
                            @Override
                            public void run() {
                                bar.setProgress(pct);
                            }
                        });
                    }
                }
            }
            in.close();
            out.flush();
            out.close();

            int code = conn.getResponseCode();
            if (code != 200) {
                InputStream es = conn.getErrorStream();
                String detail = es == null ? "" : readAll(es);
                return "HTTP " + code + " " + detail;
            }
            return null;
        } catch (Exception e) {
            return e.getMessage();
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    // ------------------------------------------------------------ 工具

    static String httpPost(String url, byte[] body) throws Exception {
        HttpURLConnection conn = (HttpURLConnection) new URL(url).openConnection();
        try {
            conn.setRequestMethod("POST");
            conn.setDoOutput(true);
            conn.setConnectTimeout(5000);
            conn.setReadTimeout(70000);
            conn.setFixedLengthStreamingMode(body.length);
            conn.setRequestProperty("Content-Type", "application/json");
            OutputStream out = conn.getOutputStream();
            out.write(body);
            out.close();

            int code = conn.getResponseCode();
            InputStream in = code >= 400 ? conn.getErrorStream() : conn.getInputStream();
            String text = in == null ? "" : readAll(in);
            if (code >= 400) throw new Exception("HTTP " + code + " " + text);
            return text;
        } finally {
            conn.disconnect();
        }
    }

    static String readAll(InputStream in) throws Exception {
        ByteArrayOutputStream bo = new ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        int n;
        while ((n = in.read(buf)) > 0) bo.write(buf, 0, n);
        in.close();
        return bo.toString("UTF-8");
    }

    static void expand(File f, List<File> out) {
        if (f.isFile()) {
            out.add(f);
            return;
        }
        File[] list = f.listFiles();
        if (list == null) return;
        for (File c : list) expand(c, out);
    }

    static String relative(File root, File f) {
        String r = root.getAbsolutePath();
        String p = f.getAbsolutePath();
        if (p.startsWith(r)) {
            p = p.substring(r.length());
            while (p.startsWith("/")) p = p.substring(1);
        }
        return p;
    }

    static File safeJoin(File root, String rel) {
        try {
            String clean = rel.replace('\\', '/');
            while (clean.startsWith("/")) clean = clean.substring(1);
            File f = new File(root, clean);
            String rootPath = root.getCanonicalPath();
            String target = f.getCanonicalPath();
            if (!target.equals(rootPath) && !target.startsWith(rootPath + File.separator)) return null;
            return f;
        } catch (Exception e) {
            return null;
        }
    }

    static String formatSize(long bytes) {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return String.format("%.1f KB", bytes / 1024.0);
        if (bytes < 1024L * 1024 * 1024) return String.format("%.1f MB", bytes / 1024.0 / 1024.0);
        return String.format("%.2f GB", bytes / 1024.0 / 1024.0 / 1024.0);
    }

    static String randomHex(int bytes) {
        byte[] b = new byte[bytes];
        new SecureRandom().nextBytes(b);
        StringBuilder sb = new StringBuilder();
        for (byte x : b) sb.append(String.format("%02x", x));
        return sb.toString();
    }

    void setStatus(final String text) {
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                txtStatus.setText(text);
            }
        });
    }

    void toast(final String text) {
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                Toast.makeText(MainActivity.this, text, Toast.LENGTH_SHORT).show();
            }
        });
    }
}
