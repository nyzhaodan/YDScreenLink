package com.screenlink.receiver;

import android.os.Build;
import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.SocketException;
import java.util.ArrayList;
import java.util.List;

/**
 * 局域网设备发现：
 *   1. 每 2 秒广播一次自己（否则电脑端永远发现不了这台设备）
 *   2. 同时监听别人的广播，列出来供选择
 */
public final class DeviceDiscovery implements Runnable {

    private static final String TAG = "ScreenLink";
    public static final int PORT = 47802;
    private static final String PROTOCOL_TAG = "SCREENLINK1";
    private static final int HEARTBEAT_MS = 2000;
    private static final long EXPIRE_MS = 30000;

    public static final class Peer {
        public String id;
        public String name;
        public String platform;
        public String address;
        public int port;
        public boolean canSend;
        long lastSeen;
    }

    public interface Listener {
        void onPeerListChanged(List<Peer> peers);
        void onError(String message);
    }

    private final Listener listener;
    private final String selfId;
    private final String selfName;
    private volatile boolean running;

    private Thread rxThread;
    private Thread txThread;
    private DatagramSocket socket;
    private final List<Peer> peers = new ArrayList<>();

    public DeviceDiscovery(Listener listener) {
        this.listener = listener;
        // 用安卓的 ANDROID_ID 生成稳定 ID。
        // 以前用当前时间戳，每次启动都换一个，电脑端就会把它当成新设备，
        // 列表里越攒越多「HK1RBOX-X4」僵尸条目。
        String seed = Build.MODEL;
        try {
            if (listener instanceof android.content.Context) {
                String aid = android.provider.Settings.Secure.getString(
                        ((android.content.Context) listener).getContentResolver(),
                        android.provider.Settings.Secure.ANDROID_ID);
                if (aid != null && aid.length() > 0) seed = aid + "|" + Build.MODEL;
            }
        } catch (Exception ignored) { }
        this.selfId = "android-" + Integer.toHexString(seed.hashCode());
        String model = Build.MODEL == null ? "Android" : Build.MODEL;
        this.selfName = model.length() > 24 ? model.substring(0, 24) : model;
    }

    public String getSelfId() { return selfId; }

    public String getSelfName() { return selfName; }

    public void start() {
        if (running) return;
        running = true;

        rxThread = new Thread(this, "ScreenLinkDiscovery");
        rxThread.setDaemon(true);
        rxThread.start();

        txThread = new Thread(this::broadcastLoop, "ScreenLinkBeacon");
        txThread.setDaemon(true);
        txThread.start();
    }

    public void stop() {
        running = false;
        if (socket != null) {
            try { socket.close(); } catch (Exception ignored) { }
            socket = null;
        }
        if (rxThread != null) {
            try { rxThread.join(400); } catch (InterruptedException ignored) { }
            rxThread = null;
        }
        if (txThread != null) {
            try { txThread.join(400); } catch (InterruptedException ignored) { }
            txThread = null;
        }
    }

    // ------------------------------------------------------------------
    // 广播自己
    // ------------------------------------------------------------------
    private void broadcastLoop() {
        byte[] payload;
        try {
            JSONObject o = new JSONObject();
            o.put("Tag", PROTOCOL_TAG);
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
            payload = o.toString().getBytes("UTF-8");
        } catch (Exception e) {
            return;
        }

        DatagramSocket sender = null;
        try {
            sender = new DatagramSocket();
            sender.setBroadcast(true);
        } catch (Exception e) {
            Log.w(TAG, "广播 socket 创建失败: " + e.getMessage());
            return;
        }

        InetAddress broadcast = null;
        try { broadcast = InetAddress.getByName("255.255.255.255"); } catch (Exception ignored) { }

        Log.i(TAG, "开始广播自己: " + selfName + " / " + selfId);

        while (running) {
            try {
                if (broadcast != null) {
                    sender.send(new DatagramPacket(payload, payload.length, broadcast, PORT));
                }
            } catch (Exception ignored) { }
            prune();                       // 顺手清掉已经关机的设备
            try { Thread.sleep(HEARTBEAT_MS); }
            catch (InterruptedException e) { break; }
        }
        try { sender.close(); } catch (Exception ignored) { }
    }

    /** 超过 EXPIRE_MS 没再收到心跳的设备，从列表里移除。 */
    private void prune() {
        long now = System.currentTimeMillis();
        boolean removed = false;
        synchronized (peers) {
            for (int i = peers.size() - 1; i >= 0; i--) {
                if (now - peers.get(i).lastSeen > EXPIRE_MS) {
                    peers.remove(i);
                    removed = true;
                }
            }
        }
        if (removed) listener.onPeerListChanged(snapshot());
    }

    private List<Peer> snapshot() {
        synchronized (peers) { return new ArrayList<>(peers); }
    }

    // ------------------------------------------------------------------
    // 监听别人
    // ------------------------------------------------------------------
    @Override
    public void run() {
        try {
            socket = new DatagramSocket(null);
            socket.setReuseAddress(true);
            socket.setBroadcast(true);
            socket.bind(new java.net.InetSocketAddress(PORT));
        } catch (Exception e) {
            listener.onError("无法监听发现端口 " + PORT + "：" + e.getMessage());
            return;
        }

        byte[] buf = new byte[2048];
        while (running) {
            try {
                DatagramPacket p = new DatagramPacket(buf, buf.length);
                socket.receive(p);
                handle(p);
            } catch (Exception e) {
                if (!running) break;
            }
        }
    }

    private void handle(DatagramPacket p) {
        try {
            String json = new String(p.getData(), 0, p.getLength(), "UTF-8");
            JSONObject o = new JSONObject(json);
            if (!PROTOCOL_TAG.equals(o.optString("Tag"))) return;

            String id = o.optString("Id");
            if (selfId.equals(id)) return;   // 自己发的，忽略

            Peer peer = new Peer();
            peer.id = id;
            peer.name = o.optString("Name");
            peer.platform = o.optString("Platform");
            peer.port = o.optInt("Port", VideoReceiver.DEFAULT_PORT);
            peer.canSend = o.optBoolean("CanSend", true);
            peer.address = p.getAddress().getHostAddress();
            peer.lastSeen = System.currentTimeMillis();

            boolean changed = false;
            synchronized (peers) {
                boolean found = false;
                for (int i = 0; i < peers.size(); i++) {
                    Peer old = peers.get(i);
                    if (old.id.equals(peer.id)) {
                        // 同一台机器，刷新信息
                        old.name = peer.name;
                        old.platform = peer.platform;
                        old.port = peer.port;
                        old.canSend = peer.canSend;
                        old.address = peer.address;
                        old.lastSeen = peer.lastSeen;
                        found = true;
                        changed = true;
                        break;
                    }
                    // 同一个 IP 但 ID 变了（对端重启换了 ID），视为同一台，直接顶掉旧记录
                    if (old.address.equals(peer.address)) {
                        old.id = peer.id;
                        old.name = peer.name;
                        old.platform = peer.platform;
                        old.port = peer.port;
                        old.canSend = peer.canSend;
                        old.lastSeen = peer.lastSeen;
                        found = true;
                        changed = true;
                        break;
                    }
                }
                if (!found) { peers.add(peer); changed = true; }
            }
            if (changed) listener.onPeerListChanged(snapshot());
        } catch (Exception ignored) {
        }
    }
}