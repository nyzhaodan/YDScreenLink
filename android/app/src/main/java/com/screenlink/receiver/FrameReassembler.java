package com.screenlink.receiver;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.Iterator;
import java.util.List;
import java.util.Map;

/**
 * 接收端重组器：乱序重排、FEC 恢复、超时清理。与 C# 端 FrameReassembler 行为一致。
 */
public final class FrameReassembler {

    private static final int MAX_FRAMES_IN_FLIGHT = 6;
    private static final long FRAME_TIMEOUT_MS = 600;

    public static final class Frame {
        public int frameId;
        public long ptsUs;
        public boolean keyFrame;
        public byte[] data;
    }

    private static final class Assembly {
        int frameId;
        long startSeq = Long.MAX_VALUE;
        long endSeq = Long.MAX_VALUE;
        boolean startKnown;
        long ptsUs;
        boolean keyFrame;
        boolean hasEnd;
        long createdMs;
        final Map<Long, byte[]> packets = new HashMap<>();
        final Map<Long, byte[]> parities = new HashMap<>();
    }

    private final Map<Integer, Assembly> frames = new HashMap<>();

    public long packetsReceived;
    public long packetsLost;
    public long fecRecovered;
    public long framesDelivered;
    public long bytesReceived;

    /** 提交一个 UDP 数据报，返回本次可交付的完整帧（通常 0 或 1 个）。 */
    public List<Frame> push(byte[] datagram, int length) {
        List<Frame> out = new ArrayList<>(1);
        MediaHeader h = MediaHeader.parse(datagram, length);
        if (h == null) return out;

        synchronized (frames) {
            bytesReceived += length;

            if (h.type == MediaHeader.TYPE_FEC) {
                Assembly asm = getOrCreate(h.frameId);
                byte[] parity = slice(datagram, MediaHeader.SIZE, h.payloadLength);
                asm.parities.put(h.fecGroup, parity);

                if (h.fecGroup == 0 && parity.length >= 4) {
                    asm.startSeq = MediaHeader.readU32(parity, 0);
                    asm.startKnown = true;
                }
                tryRecoverAll(asm);
                tryEmit(asm, out);
            } else if (h.type == MediaHeader.TYPE_VIDEO) {
                Assembly asm = getOrCreate(h.frameId);
                byte[] payload = slice(datagram, MediaHeader.SIZE, h.payloadLength);
                asm.packets.put(h.sequence, payload);
                packetsReceived++;

                if (h.isFirstOfFrame()) {
                    asm.startSeq = h.sequence;
                    asm.startKnown = true;
                } else if (asm.startKnown && h.sequence < asm.startSeq) {
                    asm.startSeq = h.sequence;
                }
                if (h.isFrameEnd()) { asm.hasEnd = true; asm.endSeq = h.sequence; }
                if (h.isKeyFrame()) asm.keyFrame = true;
                asm.ptsUs = h.ptsUs;

                tryRecoverAll(asm);
                tryEmit(asm, out);
            }

            cleanupExpired();
        }
        return out;
    }

    private Assembly getOrCreate(int frameId) {
        Assembly a = frames.get(frameId);
        if (a == null) {
            a = new Assembly();
            a.frameId = frameId;
            a.createdMs = System.currentTimeMillis();
            frames.put(frameId, a);
        }
        return a;
    }

    private void tryRecoverAll(Assembly asm) {
        if (asm.parities.isEmpty()) return;
        boolean progressed = true;
        while (progressed) {
            progressed = false;
            for (byte[] parity : asm.parities.values()) {
                FecCodec.Recovered r = FecCodec.tryRecover(parity, seq -> asm.packets.get(seq));
                if (r != null && !asm.packets.containsKey(r.seq)) {
                    asm.packets.put(r.seq, r.payload);
                    if (r.seq < asm.startSeq) asm.startSeq = r.seq;
                    fecRecovered++;
                    progressed = true;
                }
            }
        }
    }

    private void tryEmit(Assembly asm, List<Frame> out) {
        if (!asm.hasEnd) return;
        if (!asm.startKnown || asm.startSeq == Long.MAX_VALUE) return;

        for (long seq = asm.startSeq; seq <= asm.endSeq; seq++) {
            if (!asm.packets.containsKey(seq)) return;
        }

        int totalLen = 0;
        for (long seq = asm.startSeq; seq <= asm.endSeq; seq++) {
            totalLen += asm.packets.get(seq).length;
        }

        byte[] data = new byte[totalLen];
        int offset = 0;
        for (long seq = asm.startSeq; seq <= asm.endSeq; seq++) {
            byte[] p = asm.packets.get(seq);
            System.arraycopy(p, 0, data, offset, p.length);
            offset += p.length;
        }

        Frame f = new Frame();
        f.frameId = asm.frameId;
        f.ptsUs = asm.ptsUs;
        f.keyFrame = asm.keyFrame;
        f.data = data;
        out.add(f);

        framesDelivered++;
        frames.remove(asm.frameId);
    }

    private void cleanupExpired() {
        if (frames.size() <= MAX_FRAMES_IN_FLIGHT) return;
        long now = System.currentTimeMillis();
        Iterator<Map.Entry<Integer, Assembly>> it = frames.entrySet().iterator();
        while (it.hasNext()) {
            Map.Entry<Integer, Assembly> e = it.next();
            Assembly a = e.getValue();
            if (now - a.createdMs > FRAME_TIMEOUT_MS) {
                if (a.hasEnd && a.startSeq != Long.MAX_VALUE) {
                    for (long s = a.startSeq; s <= a.endSeq; s++) {
                        if (!a.packets.containsKey(s)) packetsLost++;
                    }
                }
                it.remove();
            }
        }
    }

    public void reset() {
        synchronized (frames) { frames.clear(); }
    }

    private static byte[] slice(byte[] src, int off, int len) {
        byte[] d = new byte[len];
        System.arraycopy(src, off, d, 0, len);
        return d;
    }
}