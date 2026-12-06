package com.screenlink.receiver;

import android.app.Activity;
import android.graphics.Color;
import android.graphics.Matrix;
import android.graphics.SurfaceTexture;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.StateListDrawable;
import android.os.Bundle;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.List;

public class MainActivity extends Activity
        implements SurfaceHolder.Callback, DeviceDiscovery.Listener {

    private static final int RECEIVE_PORT = VideoReceiver.DEFAULT_PORT;

    private static final int C_BG0 = 0xFF0A0D13;
    private static final int C_TEXT = 0xFFFFFFFF;
    private static final int C_DIM = 0xFF7C8694;
    private static final int C_ACCENT = 0xFF4A8CFF;

    private SurfaceView surfaceView;
    private FrameLayout rootView;
    private TextView statsView;
    private FrameLayout overlay;
    private LinearLayout deviceList;
    private TextView statusText;
    private TextView hintText;
    private LinearLayout colRoot;
    private TextView brandView;
    private TextView subView;
    private TextView dlBtn;

    private final android.os.Handler ui = new android.os.Handler(android.os.Looper.getMainLooper());
    private final Runnable statsTick = new Runnable() {
        @Override
        public void run() {
            if (receiver != null && decoder != null && statsView != null) {
                statsView.setText(String.format(java.util.Locale.US,
                        "%d fps   %d 包   丢 %d   FEC %d",
                        receiver.lastFps, receiver.datagrams,
                        receiver.packetsLost(), receiver.fecRecovered()));
            }
            ui.postDelayed(this, 1000);
        }
    };

    private DeviceDiscovery discovery;
    private TcpBeacon tcpBeacon;
    private StreamDecoder decoder;
    private VideoReceiver receiver;
    private Surface surface;

    private boolean receiving;
    private boolean pendingStart;

    /** 解码器报上来的真实画面尺寸，默认按 16:10 估。 */
    private volatile int videoW = 1920;
    private volatile int videoH = 1200;

    /** 竖屏时把横屏画面转 90 度铺满；默认关，双击画面或按 OK 切换。 */
    private boolean rotateQuarters;

    /** 双击画面切换旋转（手机用）。 */
    private android.view.GestureDetector gesture;

    /** 记录上一次应用的变换，值没变就不重复设置，省得闪。 */
    private float lastSx = -1f, lastSy = -1f, lastRot = -1f;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Color.BLACK);
        rootView = root;

        surfaceView = new SurfaceView(this);
        surfaceView.getHolder().addCallback(this);

        // 手机：双击画面在「等比留边」和「转 90 度铺满」之间切
        gesture = new android.view.GestureDetector(this,
                new android.view.GestureDetector.SimpleOnGestureListener() {
                    @Override
                    public boolean onDoubleTap(android.view.MotionEvent e) {
                        if (!receiving) return false;
                        rotateQuarters = !rotateQuarters;
                        applyVideoLayout(true);
                        return true;
                    }
                });
        surfaceView.setOnTouchListener((v, ev) -> gesture.onTouchEvent(ev));

        root.addView(surfaceView, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        overlay = buildOverlay();
        root.addView(overlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        setContentView(root);
        hideSystemUi();

        discovery = new DeviceDiscovery(this);
        discovery.start();

        tcpBeacon = new TcpBeacon(discovery.getSelfId(), discovery.getSelfName(), cmd -> {
            // 电脑那边点了「投屏」，这里直接进接收，不用再按遥控器
            if ("play".equals(cmd)) {
                runOnUiThread(this::beginReceive);
            } else if ("stop".equals(cmd)) {
                runOnUiThread(this::stopReceiving);
            }
        });
        tcpBeacon.start();

        if (getIntent().getBooleanExtra("autostart", false)) {
            pendingStart = true;
        }
    }

    // ==================================================================
    // 界面
    // ==================================================================
    private FrameLayout buildOverlay() {
        FrameLayout stage = new FrameLayout(this);
        GradientDrawable bg = new GradientDrawable(GradientDrawable.Orientation.TL_BR,
                new int[]{ 0xFF0A0D13, 0xFF141B28, 0xFF0A0D13 });
        stage.setBackground(bg);

        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setGravity(Gravity.CENTER_HORIZONTAL);
        colRoot = col;
        FrameLayout.LayoutParams clp = new FrameLayout.LayoutParams(
                dp(800), ViewGroup.LayoutParams.WRAP_CONTENT);
        clp.gravity = Gravity.CENTER;
        stage.addView(col, clp);

        // ---- 品牌 ----
        TextView brand = new TextView(this);
        brand.setText("YDScreenLink");
        brand.setTextColor(C_TEXT);
        brand.setTextSize(TypedValue.COMPLEX_UNIT_SP, 38);
        brand.setTypeface(null, android.graphics.Typeface.BOLD);
        brand.setLetterSpacing(0.02f);
        brand.setGravity(Gravity.CENTER);
        brandView = brand;
        col.addView(brand);

        TextView sub = new TextView(this);
        sub.setText("英达屏幕互联 · 接收端");
        sub.setTextColor(C_DIM);
        sub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        sub.setGravity(Gravity.CENTER);
        sub.setPadding(0, dp(8), 0, dp(26));
        subView = sub;
        col.addView(sub);

        // ---- 状态 ----
        statusText = new TextView(this);
        statusText.setText("正在搜索电脑…");
        statusText.setTextColor(C_ACCENT);
        statusText.setTextSize(TypedValue.COMPLEX_UNIT_SP, 17);
        statusText.setGravity(Gravity.CENTER);
        statusText.setPadding(0, 0, 0, dp(18));
        col.addView(statusText);

        // ---- 列表 ----
        deviceList = new LinearLayout(this);
        deviceList.setOrientation(LinearLayout.VERTICAL);
        ScrollView scroll = new ScrollView(this);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.addView(deviceList);
        col.addView(scroll, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        // ---- 底部提示 ----
        hintText = new TextView(this);
        hintText.setText(tipText());
        hintText.setTextColor(0xFF56606E);
        hintText.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        hintText.setGravity(Gravity.CENTER);
        hintText.setPadding(0, dp(26), 0, 0);
        col.addView(hintText);

        // ---- 下载地址 / 二维码（收成一个按钮，点上才展开）----
        dlBtn = new TextView(this);
        dlBtn.setText(isTouchDevice() ? "下载地址 / 扫码安装" : "下载地址与二维码");
        dlBtn.setTextColor(0xFF9FB4D8);
        dlBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        dlBtn.setGravity(Gravity.CENTER);
        dlBtn.setPadding(dp(16), dp(8), dp(16), dp(8));
        dlBtn.setFocusable(true);
        dlBtn.setClickable(true);
        GradientDrawable db = new GradientDrawable();
        db.setColor(0xFF141B28);
        db.setCornerRadius(dp(20));
        db.setStroke(dp(1), 0xFF26303F);
        dlBtn.setBackground(db);
        dlBtn.setOnClickListener(v -> DownloadDialog.show(MainActivity.this));
        LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        dlp.topMargin = dp(14);
        dlp.gravity = Gravity.CENTER_HORIZONTAL;
        col.addView(dlBtn, dlp);

        applyLayout();
        return stage;
    }

    /** 手机是点屏幕，电视盒子才用遥控器 */
    private String tipText() {
        return isTouchDevice()
                ? "点一下设备，就开始接收画面"
                : "用遥控器上下键选设备，按 OK 连接";
    }

    private boolean isTouchDevice() {
        return getPackageManager().hasSystemFeature(
                android.content.pm.PackageManager.FEATURE_TOUCHSCREEN);
    }

    /** 按当前屏幕尺寸摆放：电视/平板居中留白，手机竖屏铺满，横竖屏都自适应 */
    private void applyLayout() {
        if (colRoot == null) return;
        android.content.res.Configuration cfg = getResources().getConfiguration();
        int wDp = cfg.screenWidthDp;
        int hDp = cfg.screenHeightDp;
        if (wDp <= 0) wDp = 1280;
        boolean portrait = wDp < hDp;

        // 手机竖屏内边距收窄，电视/平板保持宽松
        int pad = wDp < 520 ? 16 : 40;
        int colW = Math.min(880, wDp - pad * 2);
        colW = Math.max(colW, 220);

        ViewGroup.LayoutParams raw = colRoot.getLayoutParams();
        if (raw instanceof FrameLayout.LayoutParams) {
            FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) raw;
            lp.width = dp(colW);
            lp.gravity = Gravity.CENTER;
            colRoot.setLayoutParams(lp);
        }
        colRoot.setPadding(dp(pad), dp(portrait ? 46 : 32), dp(pad), dp(26));

        // 字号随屏宽轻微缩放，小屏不溢出、大屏不空旷
        float s = Math.max(0.62f, Math.min(1f, wDp / 900f));
        if (brandView != null) brandView.setTextSize(TypedValue.COMPLEX_UNIT_SP, 38 * s);
        if (subView != null) subView.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14 * s);
    }

    @Override
    public void onConfigurationChanged(android.content.res.Configuration newConfig) {
        super.onConfigurationChanged(newConfig);
        applyLayout();
        applyVideoLayout(true);
        hideSystemUi();
    }

    private View buildCard(final DeviceDiscovery.Peer p) {
        // 窄屏（手机竖屏）时把卡片收紧，不然名字和 IP 会被挤成一字一行
        int wDp = getResources().getConfiguration().screenWidthDp;
        boolean narrow = wDp < 480;
        float cs = Math.max(0.7f, Math.min(1f, wDp / 900f));

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.HORIZONTAL);
        card.setGravity(Gravity.CENTER_VERTICAL);
        card.setPadding(dp(narrow ? 14 : 20), dp(narrow ? 12 : 16),
                dp(narrow ? 14 : 20), dp(narrow ? 12 : 16));
        card.setFocusable(true);
        card.setClickable(true);
        card.setBackground(focusable(
                0xFF171D27, 0xFF1B2740, 0xFF232B38, C_ACCENT));

        // 图标方块
        TextView icon = new TextView(this);
        icon.setText("PC");
        icon.setTextColor(Color.WHITE);
        icon.setTextSize(TypedValue.COMPLEX_UNIT_SP, narrow ? 12 : 14);
        icon.setTypeface(null, android.graphics.Typeface.BOLD);
        icon.setGravity(Gravity.CENTER);
        GradientDrawable ib = new GradientDrawable();
        ib.setColor(0xFF22304D);
        ib.setCornerRadius(dp(12));
        icon.setBackground(ib);
        int isz = dp(narrow ? 40 : 48);
        LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(isz, isz);
        card.addView(icon, ilp);

        // 名称 + IP
        LinearLayout mid = new LinearLayout(this);
        mid.setOrientation(LinearLayout.VERTICAL);
        LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(
                0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        mlp.setMargins(dp(narrow ? 10 : 16), 0, dp(narrow ? 8 : 12), 0);
        card.addView(mid, mlp);

        TextView name = new TextView(this);
        name.setText(p.name);
        name.setTextColor(C_TEXT);
        name.setTextSize(TypedValue.COMPLEX_UNIT_SP, 21 * cs);
        name.setTypeface(null, android.graphics.Typeface.BOLD);
        name.setSingleLine(true);
        name.setEllipsize(android.text.TextUtils.TruncateAt.END);
        mid.addView(name);

        TextView ip = new TextView(this);
        ip.setText(p.address + "    " + (p.platform == null ? "" : p.platform));
        ip.setTextColor(C_DIM);
        ip.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13 * cs);
        ip.setSingleLine(true);
        ip.setEllipsize(android.text.TextUtils.TruncateAt.END);
        ip.setPadding(0, dp(4), 0, 0);
        mid.addView(ip);

        // 右侧连接提示：窄屏只留一个箭头，省出宽度给名字
        TextView go = new TextView(this);
        go.setText(narrow ? "▶" : "投屏到这台 ▶");
        go.setTextColor(C_ACCENT);
        go.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14 * cs);
        go.setSingleLine(true);
        go.setPadding(dp(6), 0, 0, 0);
        card.addView(go);

        card.setOnClickListener(v -> connectTo(p));
        return card;
    }

    /** 点了哪台电脑，就先告诉它「赶紧推」，然后这边直接进接收 */
    private void connectTo(DeviceDiscovery.Peer p) {
        notifyPeer(p, "pull");
        beginReceive();
    }

    private void notifyPeer(final DeviceDiscovery.Peer p, final String cmd) {
        new Thread(() -> {
            java.net.Socket s = null;
            try {
                org.json.JSONObject o = new org.json.JSONObject();
                o.put("Cmd", cmd);
                o.put("From", discovery == null ? "" : discovery.getSelfId());
                o.put("Name", discovery == null ? "" : discovery.getSelfName());
                byte[] data = o.toString().getBytes("UTF-8");

                s = new java.net.Socket();
                s.connect(new java.net.InetSocketAddress(p.address, TcpBeacon.PORT), 1200);
                s.getOutputStream().write(data);
                s.getOutputStream().flush();
            } catch (Exception ignored) {
            } finally {
                if (s != null) { try { s.close(); } catch (Exception ignored) { } }
            }
        }, "ScreenLinkNotify").start();
    }

    /** 浅色底 = 普通，亮色描边 = 遥控器选中 */
    private StateListDrawable focusable(int normal, int focused, int border, int borderHi) {
        StateListDrawable sd = new StateListDrawable();
        sd.addState(new int[]{ android.R.attr.state_focused }, roundRect(focused, borderHi, 2));
        sd.addState(new int[]{ android.R.attr.state_pressed }, roundRect(focused, borderHi, 2));
        sd.addState(new int[]{}, roundRect(normal, border, 1));
        return sd;
    }

    private GradientDrawable roundRect(int fill, int stroke, int strokeDp) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(fill);
        g.setCornerRadius(dp(16));
        g.setStroke(dp(strokeDp), stroke);
        return g;
    }

    @Override
    public void onPeerListChanged(List<DeviceDiscovery.Peer> peers) {
        runOnUiThread(() -> {
            View focused = getCurrentFocus();
            int focusedIndex = -1;
            if (focused != null && deviceList.indexOfChild(focused) >= 0)
                focusedIndex = deviceList.indexOfChild(focused);

            deviceList.removeAllViews();

            if (peers.isEmpty()) {
                statusText.setText("正在搜索电脑…");
                hintText.setText("请在电脑上打开 YDScreenLink");
                return;
            }

            statusText.setText("找到 " + peers.size() + " 台电脑");
            hintText.setText(tipText());

            for (DeviceDiscovery.Peer p : peers) {
                View card = buildCard(p);
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.setMargins(0, dp(6), 0, dp(6));
                deviceList.addView(card, lp);
            }

            // 焦点还原
            if (deviceList.getChildCount() > 0) {
                int idx = Math.max(0, Math.min(focusedIndex, deviceList.getChildCount() - 1));
                deviceList.getChildAt(idx).requestFocus();
            }
        });
    }

    @Override
    public void onError(String message) {
        runOnUiThread(() -> statusText.setText(message));
    }

    // ==================================================================
    // 接收
    // ==================================================================
    private void beginReceive() {
        if (receiving) return;
        if (surface == null) { pendingStart = true; return; }

        receiving = true;
        overlay.setVisibility(View.GONE);

        decoder = new StreamDecoder(surface, "video/hevc", 1920, 1080, (w, h) -> runOnUiThread(() -> {
            videoW = w;
            videoH = h;
            applyVideoLayout(false);
        }));
        decoder.start();

        receiver = new VideoReceiver(RECEIVE_PORT, decoder);
        receiver.start();

        if (statsView == null) {
            statsView = new TextView(this);
            statsView.setTextColor(0xCCFFFFFF);
            statsView.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
            statsView.setPadding(dp(18), dp(8), dp(18), dp(8));
            GradientDrawable sb = new GradientDrawable();
            sb.setColor(0x99000000);
            sb.setCornerRadius(dp(10));
            statsView.setBackground(sb);
            FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            lp.gravity = Gravity.BOTTOM | Gravity.START;
            lp.setMargins(dp(20), 0, 0, dp(20));
            statsView.setLayoutParams(lp);
            rootView.addView(statsView);
        }
        statsView.setVisibility(View.VISIBLE);
        ui.post(statsTick);

        // 画面按真实比例摆好（这时还不知道分辨率，先用默认，解码器报上来会再调一次）
        rootView.post(() -> applyVideoLayout(true));
    }

    private void stopReceiving() {
        ui.removeCallbacks(statsTick);
        if (statsView != null) statsView.setVisibility(View.GONE);
        if (receiver != null) { receiver.stop(); receiver = null; }
        if (decoder != null) { decoder.stop(); decoder = null; }
        receiving = false;

        // 断开后把画面变换复位，免得下次接着上次的尺寸
        lastSx = lastSy = lastRot = -1f;
        if (surfaceView != null) surfaceView.setRotation(0f);

        overlay.setVisibility(View.VISIBLE);
        statusText.setText("已断开");
        hintText.setText(tipText());
        if (deviceList.getChildCount() > 0) deviceList.getChildAt(0).requestFocus();
    }

    // ==================================================================
    // SurfaceView 的尺寸直接设成画面尺寸（不做 View 缩放/变换），
    // 这样它才能走硬件直通层，不然缩放后掉帧掉到 6fps。
    // 改尺寸会让 Surface 重建，所以 Surface 重建时只换解码器，不断接收。
    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        surface = holder.getSurface();
        if (receiving) {
            attachDecoder();
        } else if (pendingStart) {
            pendingStart = false;
            beginReceive();
        }
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        surface = holder.getSurface();
        applyVideoLayout(true);
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        surface = null;
        detachDecoder();
    }

    private void detachDecoder() {
        if (decoder != null) { decoder.stop(); decoder = null; }
        if (receiver != null) receiver.setDecoder(null);
    }

    private void attachDecoder() {
        if (decoder != null || surface == null) return;
        decoder = new StreamDecoder(surface, "video/hevc", 1920, 1080, (w, h) -> runOnUiThread(() -> {
            videoW = w;
            videoH = h;
            applyVideoLayout(true);
        }));
        decoder.start();
        if (receiver != null) receiver.setDecoder(decoder);
    }

    /**
     * 按画面真实宽高比摆放：SurfaceView 本身就是等比尺寸、居中，四周黑边，绝不拉伸。
     * rotateQuarters 打开且竖屏看横屏画面时，再转 90 度。
     */
    private void applyVideoLayout(boolean force) {
        if (surfaceView == null || rootView == null) return;
        int cw = rootView.getWidth();
        int ch = rootView.getHeight();
        if (cw <= 0 || ch <= 0) {
            rootView.post(() -> applyVideoLayout(force));
            return;
        }

        int vw = videoW > 0 ? videoW : 16;
        int vh = videoH > 0 ? videoH : 10;

        boolean portrait = ch > cw;
        boolean doRotate = rotateQuarters && portrait && vw > vh;

        float scale = doRotate
                ? Math.min(cw / (float) vh, ch / (float) vw)
                : Math.min(cw / (float) vw, ch / (float) vh);
        float rot = doRotate ? 90f : 0f;

        // View 未旋转时的尺寸
        int w = Math.max(2, Math.round(vw * scale));
        int h = Math.max(2, Math.round(vh * scale));

        if (!force && w == (int) lastSx && h == (int) lastSy
                && Math.abs(rot - lastRot) < 0.1f) {
            return;
        }
        lastSx = w;
        lastSy = h;
        lastRot = rot;

        ViewGroup.LayoutParams raw = surfaceView.getLayoutParams();
        FrameLayout.LayoutParams lp = (raw instanceof FrameLayout.LayoutParams)
                ? (FrameLayout.LayoutParams) raw
                : new FrameLayout.LayoutParams(w, h);
        lp.gravity = Gravity.CENTER;
        lp.width = w;
        lp.height = h;
        surfaceView.setLayoutParams(lp);
        surfaceView.setRotation(rot);
    }

    @Override
    public boolean onKeyDown(int keyCode, KeyEvent event) {
        if (receiving && (keyCode == KeyEvent.KEYCODE_DPAD_CENTER
                || keyCode == KeyEvent.KEYCODE_ENTER
                || keyCode == KeyEvent.KEYCODE_MENU)) {
            rotateQuarters = !rotateQuarters;
            applyVideoLayout(true);
            return true;
        }
        if (keyCode == KeyEvent.KEYCODE_BACK && receiving) {
            stopReceiving();
            return true;
        }
        return super.onKeyDown(keyCode, event);
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        stopReceiving();
        if (discovery != null) { discovery.stop(); discovery = null; }
        if (tcpBeacon != null) { tcpBeacon.stop(); tcpBeacon = null; }
    }

    private void hideSystemUi() {
        View decor = getWindow().getDecorView();
        decor.setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                        | View.SYSTEM_UI_FLAG_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
    }

    private int dp(int v) {
        return (int) (v * getResources().getDisplayMetrics().density);
    }
}