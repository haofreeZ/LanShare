package com.lanshare.app;

import org.json.JSONArray;
import org.json.JSONObject;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.util.ArrayList;
import java.util.Enumeration;
import java.util.List;

/**
 * 局域网发现：UDP 广播 hello，与 Windows 端同一套报文。
 */
public class Discovery {

    public static final int PORT = 45888;

    public static class Device {
        public String id = "";
        public String name = "";
        public String host = "";
        public int port;
        public String platform = "windows";
        public long lastSeen;
    }

    public interface Listener {
        void onDevice(Device device);
    }

    private final String selfId;
    private final String selfName;
    private final int selfPort;
    private final Listener listener;

    private DatagramSocket socket;
    private volatile boolean running;

    public Discovery(String selfId, String selfName, int selfPort, Listener listener) {
        this.selfId = selfId;
        this.selfName = selfName;
        this.selfPort = selfPort;
        this.listener = listener;
    }

    public void start() {
        try {
            socket = new DatagramSocket(null);
            socket.setReuseAddress(true);
            socket.setBroadcast(true);
            socket.bind(new InetSocketAddress(PORT));
        } catch (Exception e) {
            return;
        }
        running = true;

        Thread rx = new Thread(new Runnable() {
            @Override
            public void run() {
                rxLoop();
            }
        });
        rx.setDaemon(true);
        rx.start();

        Thread tx = new Thread(new Runnable() {
            @Override
            public void run() {
                txLoop();
            }
        });
        tx.setDaemon(true);
        tx.start();
    }

    public void stop() {
        running = false;
        try {
            if (socket != null) socket.close();
        } catch (Exception ignored) {
        }
    }

    private void rxLoop() {
        byte[] buf = new byte[2048];
        while (running) {
            try {
                DatagramPacket p = new DatagramPacket(buf, buf.length);
                socket.receive(p);
                handle(p);
            } catch (Exception e) {
                if (!running) return;
            }
        }
    }

    private void handle(DatagramPacket p) {
        try {
            String text = new String(p.getData(), 0, p.getLength(), "UTF-8");
            JSONObject o = new JSONObject(text);
            if (!"hello".equals(o.optString("t"))) return;

            String id = o.optString("id");
            if (id.length() == 0 || id.equals(selfId)) return;

            int port = o.optInt("port", 0);
            if (port <= 0) return;

            String fromIp = p.getAddress().getHostAddress();
            if (fromIp.startsWith("::ffff:")) fromIp = fromIp.substring(7);

            List<String> ips = new ArrayList<String>();
            JSONArray arr = o.optJSONArray("ips");
            if (arr != null) {
                for (int i = 0; i < arr.length(); i++) ips.add(arr.optString(i));
            }

            Device d = new Device();
            d.id = id;
            d.name = o.optString("name", fromIp);
            d.host = pickHost(ips, fromIp);
            d.port = port;
            d.platform = o.optString("platform", "windows");
            d.lastSeen = System.currentTimeMillis();
            if (listener != null) listener.onDevice(d);
        } catch (Exception ignored) {
        }
    }

    private void txLoop() {
        while (running) {
            broadcastNow();
            try {
                Thread.sleep(2000);
            } catch (InterruptedException e) {
                return;
            }
        }
    }

    /** 立刻广播一次（扫描按钮用） */
    public void broadcastNow() {
        if (socket == null) return;
        try {
            JSONObject o = new JSONObject();
            o.put("t", "hello");
            o.put("v", 1);
            o.put("id", selfId);
            o.put("name", selfName);
            o.put("port", selfPort);
            o.put("platform", "android");
            JSONArray ips = new JSONArray();
            for (String ip : localIps()) ips.put(ip);
            o.put("ips", ips);

            byte[] data = o.toString().getBytes("UTF-8");
            for (InetAddress addr : broadcastAddresses()) {
                try {
                    socket.send(new DatagramPacket(data, data.length, addr, PORT));
                } catch (Exception ignored) {
                }
            }
        } catch (Exception ignored) {
        }
    }

    public static List<String> localIps() {
        List<String> result = new ArrayList<String>();
        try {
            Enumeration<NetworkInterface> nis = NetworkInterface.getNetworkInterfaces();
            while (nis.hasMoreElements()) {
                NetworkInterface ni = nis.nextElement();
                if (!ni.isUp() || ni.isLoopback()) continue;
                Enumeration<InetAddress> addrs = ni.getInetAddresses();
                while (addrs.hasMoreElements()) {
                    InetAddress a = addrs.nextElement();
                    if (a instanceof java.net.Inet4Address) result.add(a.getHostAddress());
                }
            }
        } catch (Exception ignored) {
        }
        return result;
    }

    private static List<InetAddress> broadcastAddresses() {
        List<InetAddress> result = new ArrayList<InetAddress>();
        try {
            result.add(InetAddress.getByName("255.255.255.255"));
        } catch (Exception ignored) {
        }
        try {
            Enumeration<NetworkInterface> nis = NetworkInterface.getNetworkInterfaces();
            while (nis.hasMoreElements()) {
                NetworkInterface ni = nis.nextElement();
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InterfaceAddress ia : ni.getInterfaceAddresses()) {
                    InetAddress b = ia.getBroadcast();
                    if (b != null) result.add(b);
                }
            }
        } catch (Exception ignored) {
        }
        return result;
    }

    /** 多网卡时挑一个和来源地址最相近的本机地址 */
    static String pickHost(List<String> candidates, String fromIp) {
        if (candidates == null || candidates.isEmpty()) return fromIp;
        String[] from = fromIp.split("\\.");
        String best = null;
        int bestScore = -1;
        for (String ip : candidates) {
            String[] parts = ip.split("\\.");
            if (parts.length != 4) continue;
            int score = 0;
            for (int i = 0; i < 4; i++) {
                if (i < from.length && parts[i].equals(from[i])) score++;
                else break;
            }
            if (score > bestScore) {
                bestScore = score;
                best = ip;
            }
        }
        return best == null ? fromIp : best;
    }
}
