package com.screenlink.receiver;

import android.util.Log;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.util.List;

/**
 * 接收 UDP 媒体流 → 重组 → 交给解码器。
 */
public final class VideoReceiver implements Runnable {

    private static final String TAG = "ScreenLink";
    public static final int DEFAULT_PORT = 47801;

    private final int port;
    private volatile StreamDecoder decoder;
    private final FrameReassembler reassembler = new FrameReassembler();

    private volatile boolean running;
    private DatagramSocket socket;
    private Thread thread;
    private boolean started;
    private int lastFrameId = -1;

    public volatile long bytesThisSecond;
    public volatile int lastFps;
    public volatile long datagrams;

    private long lastFpsCount;
    private long lastStatMs = System.currentTimeMillis();
    private long lastLogMs = System.currentTimeMillis();

    public VideoReceiver(int port, StreamDecoder decoder) {
        this.port = port;
        this.decoder = decoder;
    }

    /** Surface 重建时换一个解码器，接收线程不用停。 */
    public void setDecoder(StreamDecoder d) {
        this.decoder = d;
        this.started = false;   // 新解码器要从关键帧起
    }

    private long decodedFrames() {
        StreamDecoder d = decoder;
        return d == null ? 0 : d.framesDecoded;
    }

    public void start() {
        if (running) return;
        running = true;
        thread = new Thread(this, "ScreenLinkReceiver");
        thread.setPriority(Thread.MAX_PRIORITY);
        thread.start();
    }

    public void stop() {
        running = false;
        if (socket != null) {
            try { socket.close(); } catch (Exception ignored) { }
            socket = null;
        }
        if (thread != null) {
            try { thread.join(600); } catch (InterruptedException ignored) { }
            thread = null;
        }
    }

    @Override
    public void run() {
        try {
            socket = new DatagramSocket(port);
            socket.setReceiveBufferSize(4 * 1024 * 1024);
            socket.setSoTimeout(500);
        } catch (Exception e) {
            return;
        }

        byte[] buf = new byte[2048];
        Log.i(TAG, "开始监听 UDP " + port);
        while (running) {
            DatagramPacket p = new DatagramPacket(buf, buf.length);
            try {
                socket.receive(p);
            } catch (Exception e) {
                if (!running) break;
                continue;
            }

            datagrams++;
            bytesThisSecond += p.getLength();
            List<FrameReassembler.Frame> frames =
                    reassembler.push(p.getData(), p.getLength());

            for (FrameReassembler.Frame f : frames) {
                // 帧号跳了说明中间丢了整帧，后面那些 P 帧再解就是花屏，
                // 直接要求等下一个关键帧，最多黑一下马上回来。
                if (lastFrameId >= 0 && f.frameId != lastFrameId + 1) {
                    StreamDecoder d0 = decoder;
                    if (d0 != null) d0.requestKeyFrame();
                    started = false;
                }
                lastFrameId = f.frameId;

                if (!started) {
                    if (!f.keyFrame) continue;   // 必须从关键帧起解
                    started = true;
                }
                StreamDecoder d = decoder;
                if (d != null) d.submit(f.data, f.ptsUs, f.keyFrame);
            }

            long now = System.currentTimeMillis();
            if (now - lastStatMs >= 1000) {
                long cur = decodedFrames();
                long d = cur - lastFpsCount;
                lastFpsCount = cur;
                lastFps = (int) (d * 1000 / Math.max(1, now - lastStatMs));
                lastStatMs = now;
            }

            if (now - lastLogMs >= 3000) {
                lastLogMs = now;
                Log.i(TAG, "收包 " + datagrams + " 解码帧 " + decodedFrames()
                        + " 帧率 " + lastFps + " 重组帧 " + reassembler.framesDelivered
                        + " 丢包 " + reassembler.packetsLost + " FEC " + reassembler.fecRecovered);
            }
        }
    }

    public long packetsLost() { return reassembler.packetsLost; }
    public long fecRecovered() { return reassembler.fecRecovered; }
}