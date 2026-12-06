package com.screenlink.receiver;

import android.media.MediaCodec;
import android.media.MediaFormat;
import android.view.Surface;

import java.io.ByteArrayOutputStream;
import java.nio.ByteBuffer;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.TimeUnit;

/**
 * MediaCodec 硬解 + Surface 直接渲染。
 * 带流控：队列满时整队丢弃并等待下一个关键帧，避免解码链断裂。
 */
public final class StreamDecoder implements Runnable {

    private static final int MAX_QUEUE = 10;
    private static final long DEQUEUE_TIMEOUT_US = 10_000;

    /** 解码器报出真实画面尺寸时回调，用来按比例摆放画面，不然会被拉变形。 */
    public interface SizeListener {
        void onVideoSize(int width, int height);
    }

    private final Surface surface;
    private final String mime;
    private final int width;
    private final int height;
    private final SizeListener sizeListener;

    private final ArrayBlockingQueue<Item> queue = new ArrayBlockingQueue<>(MAX_QUEUE);
    private volatile boolean running;
    private volatile boolean needKey = true;
    private volatile boolean rebuild;
    private Thread worker;

    private MediaCodec codec;
    private byte[] csd;
    private boolean csdApplied;

    public volatile long framesDecoded;

    private static final class Item {
        byte[] data;
        long ptsUs;
        boolean key;
    }

    public StreamDecoder(Surface surface, String mime, int width, int height, SizeListener listener) {
        this.surface = surface;
        this.mime = mime;
        this.width = width;
        this.height = height;
        this.sizeListener = listener;
    }

    public void start() {
        if (running) return;
        running = true;
        worker = new Thread(this, "ScreenLinkDecoder");
        // 别用 MAX_PRIORITY：会把 Surface 渲染线程饿着，反而拖慢出帧
        worker.setPriority(Thread.NORM_PRIORITY + 2);
        worker.start();
    }

    public void stop() {
        running = false;
        if (worker != null) {
            try { worker.join(800); } catch (InterruptedException ignored) { }
            worker = null;
        }
        releaseCodec();
    }

    /** 丢帧了，别硬解下去，等下一个关键帧重来，免得花屏一直挂着。 */
    public void requestKeyFrame() {
        needKey = true;
        queue.clear();
    }

    /** 由收包线程调用，只入队，绝不阻塞。 */
    public void submit(byte[] data, long ptsUs, boolean keyFrame) {
        if (!running) return;
        if (needKey && !keyFrame) return;

        if (queue.remainingCapacity() == 0) {
            // 只丢最老的一帧，别整队清空——整队清空会一直卡在等关键帧上
            queue.poll();
        }
        if (keyFrame) needKey = false;

        Item it = new Item();
        it.data = data;
        it.ptsUs = ptsUs;
        it.key = keyFrame;

        if (!queue.offer(it)) {
            queue.poll();
        }
    }

    // ------------------------------------------------------------------
    @Override
    public void run() {
        long lastProgressMs = System.currentTimeMillis();
        long lastFrames = 0;
        try {
            while (running) {
                Item it = queue.poll(30, TimeUnit.MILLISECONDS);
                if (it != null) {
                    if (codec == null) {
                        if (it.key && initCodec(it.data)) feed(it);
                    } else {
                        feed(it);
                        drain();
                    }
                } else {
                    drain();
                }

                // 看门狗：有数据进来但 2.5 秒没吐出任何一帧，说明解码器卡死了，
                // 直接扔掉重建，等下一个关键帧接着解，绝不能让画面一直冻着。
                long now = System.currentTimeMillis();
                if (framesDecoded != lastFrames) {
                    lastFrames = framesDecoded;
                    lastProgressMs = now;
                }
                if (codec != null && now - lastProgressMs > 2500) {
                    releaseCodec();
                    queue.clear();
                    needKey = true;
                    lastProgressMs = now;
                    lastFrames = framesDecoded;
                }
                if (rebuild) {
                    rebuild = false;
                    releaseCodec();
                    queue.clear();
                    needKey = true;
                    lastProgressMs = now;
                    lastFrames = framesDecoded;
                }
            }
        } catch (Exception ignored) {
        } finally {
            releaseCodec();
        }
    }

    private boolean initCodec(byte[] keyFrame) {
        try {
            csd = extractCsd(keyFrame);
            MediaFormat fmt = MediaFormat.createVideoFormat(mime, width, height);
            if (csd != null && csd.length > 0) {
                fmt.setByteBuffer("csd-0", ByteBuffer.wrap(csd));
            }
            codec = MediaCodec.createDecoderByType(mime);
            codec.configure(fmt, surface, null, 0);
            codec.start();
            csdApplied = true;
            needKey = false;
            return true;
        } catch (Exception e) {
            releaseCodec();
            return false;
        }
    }

    private void feed(Item it) {
        if (codec == null) return;
        try {
            int idx = codec.dequeueInputBuffer(DEQUEUE_TIMEOUT_US);
            if (idx < 0) return;
            ByteBuffer buf = codec.getInputBuffer(idx);
            if (buf == null) return;
            buf.clear();
            buf.put(it.data);
            codec.queueInputBuffer(idx, 0, it.data.length, it.ptsUs,
                    it.key ? MediaCodec.BUFFER_FLAG_KEY_FRAME : 0);
        } catch (Exception e) {
            rebuild = true;   // 解码器状态坏了，让主循环重建
        }
    }

    private void drain() {
        if (codec == null) return;
        MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
        try {
            while (true) {
                int out = codec.dequeueOutputBuffer(info, 2000);
                if (out >= 0) {
                    codec.releaseOutputBuffer(out, true);
                    framesDecoded++;
                } else if (out == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    // 画面尺寸变了（不同分辨率档会不一样），告诉外面重新摆位置
                    try {
                        MediaFormat f = codec.getOutputFormat();
                        int w = f.getInteger(MediaFormat.KEY_WIDTH);
                        int h = f.getInteger(MediaFormat.KEY_HEIGHT);
                        if (w > 0 && h > 0 && sizeListener != null) sizeListener.onVideoSize(w, h);
                    } catch (Exception ignored) { }
                } else {
                    break;
                }
            }
        } catch (Exception e) {
            rebuild = true;
        }
    }

    private void releaseCodec() {
        if (codec != null) {
            try { codec.stop(); } catch (Exception ignored) { }
            try { codec.release(); } catch (Exception ignored) { }
            codec = null;
        }
        csdApplied = false;
    }

    // ------------------------------------------------------------------
    /** 从关键帧里抽出 VPS/SPS/PPS（H.264 则是 SPS/PPS），拼成 csd-0。 */
    private byte[] extractCsd(byte[] frame) {
        boolean hevc = "video/hevc".equalsIgnoreCase(mime) || "video/h265".equalsIgnoreCase(mime);
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        int i = 0;
        int n = frame.length;
        while (i + 3 < n) {
            int scLen = 0;
            if (frame[i] == 0 && frame[i + 1] == 0 && frame[i + 2] == 1) scLen = 3;
            else if (i + 4 < n && frame[i] == 0 && frame[i + 1] == 0 && frame[i + 2] == 0 && frame[i + 3] == 1) scLen = 4;
            if (scLen == 0) { i++; continue; }

            int nalStart = i + scLen;
            if (nalStart >= n) break;

            int nalType;
            if (hevc) {
                if (nalStart + 1 >= n) break;
                nalType = (frame[nalStart] >> 1) & 0x3F;
            } else {
                nalType = frame[nalStart] & 0x1F;
            }

            int nalEnd = findStartCode(frame, nalStart);
            if (nalEnd < 0) nalEnd = n;

            boolean keep = hevc
                    ? (nalType == 32 || nalType == 33 || nalType == 34)
                    : (nalType == 7 || nalType == 8);

            if (keep) {
                out.write(0); out.write(0); out.write(0); out.write(1);
                out.write(frame, nalStart, nalEnd - nalStart);
            }
            i = nalEnd;
        }
        return out.size() > 0 ? out.toByteArray() : null;
    }

    private static int findStartCode(byte[] b, int from) {
        for (int i = from; i + 2 < b.length; i++) {
            if (b[i] == 0 && b[i + 1] == 0 && (b[i + 2] == 1 || (b[i + 2] == 0 && i + 3 < b.length && b[i + 3] == 1)))
                return i;
        }
        return -1;
    }
}