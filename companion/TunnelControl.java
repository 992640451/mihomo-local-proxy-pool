package org.localprobe.ppmcompanion;

import android.app.Activity;
import android.content.Intent;
import android.net.VpnService;
import android.os.Bundle;

// Only a caller holding android.permission.DUMP (ADB shell) may request this flow.
public final class TunnelControl extends Activity {
    private static String pending;
    private String key;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        key = getIntent().getStringExtra("key");
        if (key == null || !key.matches("[a-f0-9]{64}")) { finish(); return; }
        if (getIntent().getBooleanExtra("stop", false)) {
            if (key.equals(pending)) pending = null;
            if (key.equals(PoolVpn.active)) startService(new Intent(this, PoolVpn.class)
                .putExtra("key", key).putExtra("stop", true));
            finish();
            return;
        }
        if (PoolVpn.active != null) { finish(); return; }
        pending = key;
        Intent consent = VpnService.prepare(this);
        if (consent == null) launch();
        else startActivityForResult(consent, 1);
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (request == 1 && result == RESULT_OK) launch();
        else finish();
    }

    private void launch() {
        if (key.equals(pending)) {
            pending = null;
            startForegroundService(new Intent(this, PoolVpn.class).putExtra("key", key));
        }
        finish();
    }
}
