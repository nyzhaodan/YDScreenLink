package com.screenlink.receiver;

import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.InputStream;
import java.net.ServerSocket;
import java.net.Socket;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * TCP 控制/探测服务。
 *
 * 两个作用：
 *   1. 电脑只是连上来探一下（扫描发现），就回一条自己的信息
 *   2. 电脑发来 {"Cmd":"play"}，说明对方已经点投屏了，这里直接进接收，不用再按遥控器
 */
public final class TcpBeacon implements Runnable {

    private static final String TAG = "ScreenLink";
    public static final int PORT = 47800;

    private static final ExecutorService POOL = java.util.concurrent.Executors.newCachedThreadPool();

    public interface CommandListener {
        /** 收到控制命令，cmd 可能是 play / stop */
        void onCommand(String cmd);
    }

    private final String selfId;
    private final String selfName;
    private final CommandListener listener;
    private volatile boolean running;
    private ServerSocket server;
    private Thread thread;

    public TcpBeacon(String selfId, String selfName, CommandListener listener) {
        this.selfId = selfId;
        this.selfName = selfName;
        this.listener = listener;
    }

    public void start() {
        if (running) return;
        running = true;
        thread = new Thread(this, "ScreenLinkBeacon");
        thread.setDaemon(true);
        thread.start();
    }

    public void stop() {
        running = false;
        if (server != null) {
            try { server.close(); } catch (Exception ignored) { }
            server = null;
        }
        if (thread != null) {
            try { thread.join(400); } catch (InterruptedException ignored) { }
            thread = null;
        }
    }

    @Override
    public void run() {
        try {
            server = new ServerSocket();
            server.setReuseAddress(true);
            server.bind(new java.net.InetSocketAddress(PORT));
        } catch (Exception e) {
            Log.w(TAG, "TCP 端口 " + PORT + " 打不开: " + e.getMessage());
            return;
        }

        Log.i(TAG, "TCP 控制服务已启动: " + PORT);

        byte[] reply;
        try {
            reply = buildInfo().getBytes("UTF-8");
        } catch (Exception e) {
            return;
        }

        while (running) {
            try {
                final Socket s = server.accept();
                // 每个连接单独处理：电脑扫网段时会一口气连 254 个地址，
                // 串行处理的话后面全在排队，扫描直接超时扫不到设备。
                POOL.execute(new Runnable() {
                    @Override public void run() { handle(s, reply); }
                });
            } catch (Exception ignored) {
            }
        }
    }

    private void handle(Socket s, byte[] reply) {
        try {
            s.setSoTimeout(250);
            s.setTcpNoDelay(true);
            String cmd = readCommand(s);
            if (cmd != null) {
                Log.i(TAG, "收到控制命令: " + cmd);
                if (listener != null) listener.onCommand(cmd);
            } else {
                s.getOutputStream().write(reply);
                s.getOutputStream().flush();
            }
        } catch (Exception ignored) {
        } finally {
            try { s.close(); } catch (Exception ignored) { }
        }
    }

    /** 读一小段，是 JSON 命令就返回 cmd，否则返回 null。 */
    private String readCommand(Socket s) {
        try {
            InputStream in = s.getInputStream();
            byte[] buf = new byte[1024];
            int n = in.read(buf);
            if (n <= 0) return null;
            String text = new String(buf, 0, n, "UTF-8").trim();
            if (!text.startsWith("{")) return null;
            JSONObject o = new JSONObject(text);
            String cmd = o.optString("Cmd", "");
            return cmd.isEmpty() ? null : cmd;
        } catch (Exception e) {
            return null;
        }
    }

    private String buildInfo() throws Exception {
        JSONObject o = new JSONObject();
        o.put("Tag", "SCREENLINK1");
        o.put("Id", selfId);
        o.put("Name", selfName);
        o.put("Port", VideoReceiver.DEFAULT_PORT);
        o.put("Platform", "android");
        o.put("CanSend", false);
        o.put("CanReceive", true);
        JSONArray codecs = new JSONArray();
        codecs.put("hevc");
        codecs.put("h264");
        o.put("Codecs", codecs);
        return o.toString();
    }
}