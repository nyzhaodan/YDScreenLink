package com.screenlink.receiver;

/**
 * 24 字节定长媒体包头，小端序。与 C# 端 MediaHeader 字段完全一致。
 */
public final class MediaHeader {

    public static final int SIZE = 24;
    public static final int MAGIC = 0x53;

    public static final int TYPE_VIDEO = 0;
    public static final int TYPE_AUDIO = 1;
    public static final int TYPE_FEC = 2;
    public static final int TYPE_PROBE = 3;
    public static final int TYPE_NACK = 4;

    public static final int FLAG_KEYFRAME = 1;
    public static final int FLAG_FRAME_END = 1 << 1;
    public static final int FLAG_PARITY = 1 << 2;
    public static final int FLAG_ENCRYPTED = 1 << 3;
    public static final int FLAG_FIRST_OF_FRAME = 1 << 4;

    public int type;
    public int flags;
    public long sequence;      // uint32 用 long 承载
    public long ptsUs;         // uint64
    public int frameId;        // uint16
    public int payloadLength;  // uint16
    public long fecGroup;      // uint32

    public boolean isKeyFrame()    { return (flags & FLAG_KEYFRAME) != 0; }
    public boolean isFrameEnd()    { return (flags & FLAG_FRAME_END) != 0; }
    public boolean isFirstOfFrame(){ return (flags & FLAG_FIRST_OF_FRAME) != 0; }

    /** 成功时返回填充好的对象，失败返回 null。 */
    public static MediaHeader parse(byte[] buf, int length) {
        if (length < SIZE) return null;
        if ((buf[0] & 0xFF) != MAGIC) return null;

        MediaHeader h = new MediaHeader();
        h.type = buf[1] & 0xFF;
        h.flags = buf[2] & 0xFF;
        // stream = buf[3]
        h.sequence = readU32(buf, 4);
        h.ptsUs = readU64(buf, 8);
        h.frameId = readU16(buf, 16);
        h.payloadLength = readU16(buf, 18);
        h.fecGroup = readU32(buf, 20);

        if (length < SIZE + h.payloadLength) return null;
        return h;
    }

    public static int readU16(byte[] b, int off) {
        return (b[off] & 0xFF) | ((b[off + 1] & 0xFF) << 8);
    }

    public static long readU32(byte[] b, int off) {
        return ((long) (b[off] & 0xFF))
                | ((long) (b[off + 1] & 0xFF) << 8)
                | ((long) (b[off + 2] & 0xFF) << 16)
                | ((long) (b[off + 3] & 0xFF) << 24);
    }

    public static long readU64(byte[] b, int off) {
        long v = 0;
        for (int i = 7; i >= 0; i--) v = (v << 8) | (b[off + i] & 0xFF);
        return v;
    }
}