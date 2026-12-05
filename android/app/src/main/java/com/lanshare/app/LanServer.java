package com.lanshare.app;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URLDecoder;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;

/**
 * 极简 HTTP/1.1 服务端，只够本 App 用：解析请求行 + 头 + 按 Content-Length 读 body。
 * 不用 NanoHTTPD，避免多一个依赖。
 */
public class LanServer {

    public interface Handler {
        void handle(Req req, Res res) throws Exception;
    }

    public static class Req {
        public String method = "";
        public String path = "";
        public String remoteIp = "";
        public final Map<String, String> headers = new HashMap<String, String>();
        public final Map<String, String> query = new HashMap<String, String>();
        public long contentLength;
        public InputStream body;

        public String header(String name) {
            for (Map.Entry<String, String> e : headers.entrySet()) {
                if (e.getKey().equalsIgnoreCase(name)) return e.getValue();
            }
            return null;
        }

        public String query(String name) {
            return query.get(name);
        }

        public String readBodyText() throws IOException {
            if (contentLength <= 0) return "";
            byte[] buf = new byte[(int) contentLength];
            int off = 0;
            while (off < buf.length) {
                int n = body.read(buf, off, buf.length - off);
                if (n <= 0) break;
                off += n;
            }
            return new String(buf, 0, off, "UTF-8");
        }

        public void copyBody(OutputStream out) throws IOException {
            byte[] buf = new byte[65536];
            long remain = contentLength;
            while (remain > 0) {
                int n = body.read(buf, 0, (int) Math.min(buf.length, remain));
                if (n <= 0) throw new IOException("连接中断");
                out.write(buf, 0, n);
                remain -= n;
            }
        }
    }

    public static class Res {
        private final OutputStream out;

        public Res(OutputStream out) {
            this.out = out;
        }

        public void sendJson(int code, String json) throws IOException {
            byte[] bytes = (json == null ? "" : json).getBytes("UTF-8");
            String head = "HTTP/1.1 " + code + " OK\r\n"
                    + "Content-Type: application/json; charset=utf-8\r\n"
                    + "Content-Length: " + bytes.length + "\r\n"
                    + "Connection: close\r\n\r\n";
            out.write(head.getBytes("UTF-8"));
            out.write(bytes);
            out.flush();
        }
    }

    private final Handler handler;
    private ServerSocket socket;
    private volatile boolean running;
    public int port;

    public LanServer(int port, Handler handler) {
        this.port = port;
        this.handler = handler;
    }

    public int start() throws IOException {
        socket = new ServerSocket();
        socket.setReuseAddress(true);
        socket.bind(new InetSocketAddress(port));
        port = socket.getLocalPort();
        running = true;
        Thread t = new Thread(new Runnable() {
            @Override
            public void run() {
                acceptLoop();
            }
        });
        t.setDaemon(true);
        t.start();
        return port;
    }

    public void stop() {
        running = false;
        try {
            if (socket != null) socket.close();
        } catch (IOException ignored) {
        }
    }

    private void acceptLoop() {
        while (running) {
            Socket client;
            try {
                client = socket.accept();
            } catch (IOException e) {
                return;
            }
            final Socket c = client;
            Thread t = new Thread(new Runnable() {
                @Override
                public void run() {
                    serve(c);
                }
            });
            t.setDaemon(true);
            t.start();
        }
    }

    private void serve(Socket s) {
        try {
            s.setSoTimeout(60000);
            Req req = readRequest(s);
            if (req != null) {
                Res res = new Res(s.getOutputStream());
                try {
                    handler.handle(req, res);
                } catch (Exception e) {
                    try {
                        res.sendJson(500, "{\"error\":\"" + esc(e.getMessage()) + "\"}");
                    } catch (Exception ignored) {
                    }
                }
            }
        } catch (Exception ignored) {
        } finally {
            try {
                s.close();
            } catch (IOException ignored) {
            }
        }
    }

    private static Req readRequest(Socket s) throws IOException {
        InputStream in = s.getInputStream();
        ByteArrayOutputStream head = new ByteArrayOutputStream();
        int[] tail = new int[4];
        while (true) {
            int b = in.read();
            if (b < 0) return null;
            head.write(b);
            tail[0] = tail[1];
            tail[1] = tail[2];
            tail[2] = tail[3];
            tail[3] = b;
            if (tail[0] == 13 && tail[1] == 10 && tail[2] == 13 && tail[3] == 10) break;
            if (head.size() > 65536) break;
        }

        String text = new String(head.toByteArray(), "UTF-8");
        String[] lines = text.split("\r\n");
        if (lines.length == 0) return null;

        String[] parts = lines[0].split(" ");
        if (parts.length < 2) return null;

        Req req = new Req();
        req.method = parts[0].toUpperCase(Locale.US);
        String raw = parts[1];
        int qi = raw.indexOf('?');
        req.path = qi >= 0 ? raw.substring(0, qi) : raw;
        if (qi >= 0) parseQuery(raw.substring(qi + 1), req.query);

        for (int i = 1; i < lines.length; i++) {
            int c = lines[i].indexOf(':');
            if (c <= 0) continue;
            req.headers.put(lines[i].substring(0, c).trim(), lines[i].substring(c + 1).trim());
        }

        String cl = req.header("Content-Length");
        try {
            req.contentLength = (cl == null) ? 0 : Long.parseLong(cl.trim());
        } catch (NumberFormatException e) {
            req.contentLength = 0;
        }

        req.body = in;

        InetAddress addr = s.getInetAddress();
        String ip = addr == null ? "" : addr.getHostAddress();
        if (ip.startsWith("::ffff:")) ip = ip.substring(7);
        req.remoteIp = ip;
        return req;
    }

    private static void parseQuery(String q, Map<String, String> into) {
        for (String pair : q.split("&")) {
            if (pair.length() == 0) continue;
            int eq = pair.indexOf('=');
            String k = eq >= 0 ? pair.substring(0, eq) : pair;
            String v = eq >= 0 ? pair.substring(eq + 1) : "";
            try {
                into.put(URLDecoder.decode(k, "UTF-8"), URLDecoder.decode(v, "UTF-8"));
            } catch (Exception ignored) {
            }
        }
    }

    public static String esc(String s) {
        if (s == null) return "";
        return s.replace("\\", "\\\\").replace("\"", "\\\"").replace("\n", "\\n").replace("\r", "\\r");
    }
}
