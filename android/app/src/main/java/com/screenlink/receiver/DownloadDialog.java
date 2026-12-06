package com.screenlink.receiver;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.EncodeHintType;
import com.google.zxing.common.BitMatrix;
import com.google.zxing.qrcode.QRCodeWriter;

import java.util.HashMap;
import java.util.Map;

/**
 * 下载地址弹窗：一条下载地址 + 现场生成的二维码。
 * 二维码不联网、不缓存，每次点开现算，保证地址改了立刻生效。
 */
public final class DownloadDialog {

    public static final String CNB_HOME = "https://cnb.cool/huoxingciwei/YDScreenLink";
    public static final String CNB_DL   = "https://cnb.cool/huoxingciwei/YDScreenLink/-/releases";
    public static final String GH_HOME  = "https://github.com/nyzhaodan/YDScreenLink";
    public static final String GH_DL    = "https://github.com/nyzhaodan/YDScreenLink/releases";

    /** 二维码扫出来就是这个地址：下载页，电脑端和安卓端都在里头。 */
    public static final String QR_TARGET = CNB_DL;

    private DownloadDialog() { }

    public static void show(final Activity act) {
        float den = act.getResources().getDisplayMetrics().density;
        int wDp = act.getResources().getConfiguration().screenWidthDp;
        boolean narrow = wDp < 480;

        LinearLayout box = new LinearLayout(act);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setGravity(Gravity.CENTER_HORIZONTAL);
        box.setPadding(dp(den, narrow ? 16 : 22), dp(den, 14),
                dp(den, narrow ? 16 : 22), dp(den, 14));

        TextView title = new TextView(act);
        title.setText("下载英达屏幕互联");
        title.setTextColor(0xFFFFFFFF);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        title.setTypeface(null, Typeface.BOLD);
        title.setGravity(Gravity.CENTER);
        box.addView(title, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        TextView sub = new TextView(act);
        sub.setText("手机扫码就能打开下载页，电脑端也在同一页");
        sub.setTextColor(0xFF7C8694);
        sub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        sub.setGravity(Gravity.CENTER);
        sub.setSingleLine(false);
        sub.setPadding(dp(den, 8), dp(den, 6), dp(den, 8), dp(den, 12));
        box.addView(sub, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        // ---- 二维码 ----
        int qrPx = Math.min(dp(den, 220), Math.round(act.getResources().getDisplayMetrics().widthPixels * 0.62f));
        ImageView qr = new ImageView(act);
        Bitmap bmp = qrBitmap(QR_TARGET, qrPx);
        if (bmp != null) {
            qr.setImageBitmap(bmp);
        } else {
            sub.setText("二维码生成失败，直接点下面的地址下载");
        }
        LinearLayout.LayoutParams qlp = new LinearLayout.LayoutParams(qrPx, qrPx);
        qr.setBackground(round(Color.WHITE, 14, den));
        int pad = dp(den, 10);
        qr.setPadding(pad, pad, pad, pad);
        box.addView(qr, qlp);

        // ---- 地址 ----
        box.addView(addrRow(act, "CNB 下载页（国内快）", CNB_DL, den));
        box.addView(addrRow(act, "GitHub 下载页（国外）", GH_DL, den));

        TextView tip = new TextView(act);
        tip.setText("电脑端装 Setup 版或绿色版\n手机装 APK");
        tip.setTextColor(0xFF56606E);
        tip.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        tip.setGravity(Gravity.CENTER);
        tip.setSingleLine(false);
        tip.setPadding(0, dp(den, 10), 0, 0);
        box.addView(tip, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        ScrollView sv = new ScrollView(act);
        sv.setVerticalScrollBarEnabled(false);
        sv.addView(box);

        AlertDialog dlg = new AlertDialog.Builder(act, android.R.style.Theme_DeviceDefault_Dialog_NoActionBar)
                .setView(sv)
                .setPositiveButton("关闭", (d, w) -> d.dismiss())
                .setNeutralButton("复制地址", (d, w) -> {
                    copy(act, CNB_DL);
                    Toast.makeText(act, "下载地址已复制", Toast.LENGTH_SHORT).show();
                })
                .create();
        dlg.show();
    }

    /** 一行「标题 + 可点的地址」 */
    private static View addrRow(Activity act, String label, final String url, float den) {
        LinearLayout row = new LinearLayout(act);
        row.setOrientation(LinearLayout.VERTICAL);
        row.setPadding(0, dp(den, 8), 0, 0);

        TextView l = new TextView(act);
        l.setText(label);
        l.setTextColor(0xFF7C8694);
        l.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        row.addView(l);

        TextView u = new TextView(act);
        u.setText(url.replace("https://", ""));
        u.setTextColor(0xFF4A8CFF);
        u.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        u.setTypeface(Typeface.MONOSPACE);
        u.setSingleLine(false);
        u.setPadding(0, dp(den, 3), 0, dp(den, 3));
        u.setClickable(true);
        u.setFocusable(true);
        u.setOnClickListener(v -> openBrowser(act, url));
        row.addView(u);
        return row;
    }

    private static void openBrowser(Context ctx, String url) {
        try {
            Intent i = new Intent(Intent.ACTION_VIEW, Uri.parse(url));
            i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            ctx.startActivity(i);
        } catch (Exception e) {
            Toast.makeText(ctx, "这台设备没有浏览器，地址是：" + url, Toast.LENGTH_LONG).show();
        }
    }

    private static void copy(Context ctx, String text) {
        try {
            ClipboardManager cm = (ClipboardManager) ctx.getSystemService(Context.CLIPBOARD_SERVICE);
            if (cm != null) cm.setPrimaryClip(ClipData.newPlainText("ScreenLink", text));
        } catch (Exception ignored) { }
    }

    /** 现场把地址编成二维码，白底黑点，带 1 格静区 */
    static Bitmap qrBitmap(String content, int size) {
        try {
            Map<EncodeHintType, Object> hints = new HashMap<>();
            hints.put(EncodeHintType.CHARACTER_SET, "UTF-8");
            hints.put(EncodeHintType.MARGIN, 1);
            hints.put(EncodeHintType.ERROR_CORRECTION, com.google.zxing.qrcode.decoder.ErrorCorrectionLevel.M);

            BitMatrix m = new QRCodeWriter().encode(content, BarcodeFormat.QR_CODE, size, size, hints);
            int w = m.getWidth(), h = m.getHeight();
            int[] px = new int[w * h];
            for (int y = 0; y < h; y++) {
                int off = y * w;
                for (int x = 0; x < w; x++) {
                    px[off + x] = m.get(x, y) ? 0xFF000000 : 0xFFFFFFFF;
                }
            }
            Bitmap bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
            bmp.setPixels(px, 0, w, 0, 0, w, h);
            return bmp;
        } catch (Exception e) {
            return null;
        }
    }

    private static GradientDrawable round(int fill, int radiusDp, float den) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(fill);
        g.setCornerRadius(radiusDp * den);
        return g;
    }

    private static int dp(float den, int v) {
        return (int) (v * den);
    }
}