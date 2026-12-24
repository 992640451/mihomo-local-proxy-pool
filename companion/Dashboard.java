package org.localprobe.ppmcompanion;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Typeface;
import android.net.VpnService;
import android.os.Bundle;
import android.view.WindowManager;
import android.widget.*;
import java.lang.ref.WeakReference;

public final class Dashboard extends Activity {
    private static WeakReference<Dashboard> current = new WeakReference<>(null);
    private TextView state, details;
    private Button action;
    private boolean running;
    private String run;
    private int rounds;

    @Override protected void onCreate(Bundle bundle) {
        super.onCreate(bundle);
        current = new WeakReference<>(this);
        getWindow().setStatusBarColor(Color.rgb(19,39,58));
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(dp(26), dp(68), dp(26), dp(40));
        body.setBackgroundColor(Color.rgb(243,247,250));
        label(body, "PPM   /   NETWORK LAB", 14, 0x006c68, true);
        label(body, "Android 网络自检", 30, 0x13273a, true);
        state = label(body, "等待电脑端发起", 22, 0x006c68, true);
        details = label(body, "通过代理池项目的 companion/run.mjs 启动本次验证。", 16, 0x26465d, false);
        label(body, "仅检测本应用的合成流量。测试结束或点击停止后释放虚拟网卡，不接管其他应用。", 14, 0x536879, false);
        action = new Button(this);
        action.setText("关闭");
        action.setOnClickListener(v -> {
            if (running) stopService(new Intent(this, LabVpn.class));
            finish();
        });
        body.addView(action);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(body);
        setContentView(scroll);
        if (PoolVpn.active != null) {
            state.setText("整机代理正在运行");
            details.setText("请在电脑端「设备接入」断开整机代理后再运行自检。");
            return;
        }
        run = getIntent().getStringExtra("run");
        rounds = getIntent().getIntExtra("rounds", 0);
        if (run == null || !run.matches("[a-f0-9]{24}") || rounds < 2 || rounds > 180) return;
        Intent permission = VpnService.prepare(this);
        if (permission == null) begin();
        else {
            state.setText("等待 Android 授权");
            details.setText("本轮共 " + rounds + " 次，仅连接本机诊断通道。");
            startActivityForResult(permission, 1);
        }
    }

    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }
    private TextView label(LinearLayout parent, String value, int size, int rgb, boolean bold) {
        TextView label = new TextView(this);
        label.setText(value);
        label.setTextSize(size);
        label.setTextColor(0xff000000 | rgb);
        if (bold) label.setTypeface(Typeface.DEFAULT_BOLD);
        label.setLineSpacing(0, 1.18f);
        label.setPadding(0, 0, 0, dp(23));
        parent.addView(label);
        return label;
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (request == 1 && result == RESULT_OK) begin();
        else { state.setText("未获授权"); details.setText("没有建立 VPN。"); }
    }

    private void begin() {
        running = true;
        action.setText("停止并退出");
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        state.setText("正在检查路由");
        details.setText("等待 IPv4、IPv6 和系统解析器就绪");
        startService(new Intent(this, LabVpn.class).putExtra("run", run).putExtra("rounds", rounds)
            .putExtra("checkPort", getIntent().getIntExtra("checkPort", 0)));
    }

    static void update(String title, String detail, boolean done) {
        Dashboard screen = current.get();
        if (screen == null || screen.isFinishing()) return;
        screen.runOnUiThread(() -> {
            screen.state.setText(title);
            screen.details.setText(detail);
            if (done) {
                screen.running = false;
                screen.action.setText("关闭");
                screen.getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
            }
        });
    }
    @Override protected void onStop() {
        if (running) stopService(new Intent(this, LabVpn.class));
        super.onStop();
    }
}
