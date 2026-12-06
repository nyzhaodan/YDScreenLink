package com.screenlink.receiver;

/**
 * XOR 前向纠错解码，与 C# 端 FecCodec 字节级一致。
 *
 * 冗余包负载布局（小端序）：
 *   [0..4)   帧起始序号 u32
 *   [4..8)   组内数据包数量 u32
 *   [8..)    长度表 u16 × count
 *   其后     XOR 数据（长度 = 组内最大包长）
 */
public final class FecCodec {

    public static final int FIXED_HEADER = 8;
    public static final int GROUP_SIZE = 8;

    public interface Lookup {
        byte[] get(long seq);
    }

    public static final class Recovered {
        public long seq;
        public byte[] payload;
    }

    /**
     * 尝试用冗余包恢复组内唯一缺失的包。
     * 恢复成功返回 Recovered，否则返回 null。
     */
    public static Recovered tryRecover(byte[] parity, Lookup lookup) {
        if (parity == null || parity.length < FIXED_HEADER) return null;

        long startSeq = MediaHeader.readU32(parity, 0);
        int count = (int) MediaHeader.readU32(parity, 4);
        if (count <= 0 || count > GROUP_SIZE) return null;

        int lenTableOffset = FIXED_HEADER;
        int dataOffset = FIXED_HEADER + count * 2;
        if (parity.length < dataOffset) return null;

        int xorLen = parity.length - dataOffset;
        byte[] xor = new byte[xorLen];
        System.arraycopy(parity, dataOffset, xor, 0, xorLen);

        int missingIndex = -1;
        for (int i = 0; i < count; i++) {
            long seq = startSeq + i;
            byte[] pkt = lookup.get(seq);
            if (pkt == null) {
                if (missingIndex >= 0) return null;  // 缺两个以上，无法恢复
                missingIndex = i;
            } else {
                int n = Math.min(pkt.length, xorLen);
                for (int j = 0; j < n; j++) xor[j] ^= pkt[j];
            }
        }

        if (missingIndex < 0) return null;  // 一个不缺

        int realLen = MediaHeader.readU16(parity, lenTableOffset + missingIndex * 2);
        if (realLen > xorLen) return null;

        Recovered r = new Recovered();
        r.seq = startSeq + missingIndex;
        r.payload = new byte[realLen];
        System.arraycopy(xor, 0, r.payload, 0, realLen);
        return r;
    }
}