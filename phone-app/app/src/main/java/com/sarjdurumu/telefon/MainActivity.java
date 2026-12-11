package com.sarjdurumu.telefon;

import android.Manifest;
import android.app.Activity;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.PowerManager;
import android.provider.Settings;
import android.text.format.DateUtils;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.List;

/** Tek ekran: eşleşme durumu, pil optimizasyonu izni ve eşleşmeyi kaldırma. */
public class MainActivity extends Activity {
    private static final int BG = Color.rgb(0x14, 0x14, 0x16);
    private static final int CARD = Color.rgb(0x1E, 0x1E, 0x21);
    private static final int TEXT = Color.rgb(0xF2, 0xF2, 0xF4);
    private static final int MUTED = Color.rgb(0x9A, 0x9A, 0xA2);
    private static final int GREEN = Color.rgb(0x34, 0xC7, 0x59);
    private static final int AMBER = Color.rgb(0xFF, 0xB0, 0x20);

    private LinearLayout root;

    private final BroadcastReceiver statusReceiver = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) { render(); }
    };

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        getWindow().setStatusBarColor(BG);
        getWindow().setNavigationBarColor(BG);
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(BG);
        scroll.setFitsSystemWindows(true);
        root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        int pad = dp(22);
        root.setPadding(pad, dp(32), pad, pad);
        scroll.addView(root);
        setContentView(scroll);
        handlePairIntent(getIntent());
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handlePairIntent(intent);
    }

    @Override protected void onResume() {
        super.onResume();
        IntentFilter f = new IntentFilter(BatteryService.ACTION_STATUS);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(statusReceiver, f, Context.RECEIVER_NOT_EXPORTED);
        else registerReceiver(statusReceiver, f);
        render();
    }

    @Override protected void onPause() {
        super.onPause();
        try { unregisterReceiver(statusReceiver); } catch (Exception ignored) { }
    }

    /** sarjdurumu://pair?h=192.168.1.5,10.0.0.2&p=47800&t=…&id=…&n=MASAUSTU */
    private void handlePairIntent(Intent i) {
        Uri u = i == null ? null : i.getData();
        if (u == null || !"sarjdurumu".equals(u.getScheme()) || !"pair".equals(u.getHost())) return;
        String token = u.getQueryParameter("t");
        String hosts = u.getQueryParameter("h");
        if (token == null || hosts == null) return;
        int port;
        try { port = Integer.parseInt(u.getQueryParameter("p")); } catch (Exception e) { port = 47800; }
        String pcId = u.getQueryParameter("id");
        String pcName = u.getQueryParameter("n");
        List<String> list = Prefs.split(hosts);
        new Prefs(this).pair(list, port, token, pcId == null ? "" : pcId, pcName == null ? "bilgisayar" : pcName);
        setIntent(new Intent(this, MainActivity.class)); // döndürmede tekrar işlenmesin

        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[] { Manifest.permission.POST_NOTIFICATIONS }, 1);
        BatteryService.start(this);
        render();
    }

    private void render() {
        root.removeAllViews();
        Prefs p = new Prefs(this);

        TextView title = text("Şarj Durumu", 26, TEXT);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        root.addView(title);
        root.addView(space(4));
        root.addView(text("Telefonunuzun pil durumu bilgisayarınızdaki Şarj Durumu uygulamasında görünür.", 15, MUTED));
        root.addView(space(22));

        if (!p.isPaired()) {
            LinearLayout card = card();
            card.addView(bold("Bilgisayarla eşleştirin"));
            card.addView(space(8));
            String status = p.status();
            if (!status.isEmpty()) { card.addView(text(status, 14, AMBER)); card.addView(space(8)); }
            card.addView(text("1. Bilgisayarda görev çubuğundaki Şarj Durumu simgesine sağ tıklayın.\n"
                    + "2. “Telefon ekle (QR kod)” seçin.\n"
                    + "3. QR kodu telefonun kamerasıyla okutun ve “Bu bilgisayarla eşleştir” düğmesine dokunun.", 14.5f, TEXT));
            root.addView(card);
            return;
        }

        LinearLayout card = card();
        long lastOk = p.lastOk();
        boolean ok = lastOk > 0 && System.currentTimeMillis() - lastOk < 10 * 60 * 1000;
        TextView head = bold(ok ? "Bağlı" : "Bağlanılıyor…");
        head.setTextColor(ok ? GREEN : AMBER);
        card.addView(head);
        card.addView(space(4));
        card.addView(text("Bilgisayar: " + p.pcName(), 15, TEXT));
        card.addView(text("Bu telefon: " + Prefs.deviceName(this), 15, TEXT));
        card.addView(text("Pil: " + Reporter.Battery.read(this).describe(), 15, TEXT));
        card.addView(space(6));
        String when = lastOk > 0 ? "Son gönderim: " + DateUtils.getRelativeTimeSpanString(lastOk, System.currentTimeMillis(), DateUtils.MINUTE_IN_MILLIS) : "";
        card.addView(text(p.status() + (when.isEmpty() ? "" : "\n" + when), 13.5f, MUTED));
        root.addView(card);
        root.addView(space(14));

        PowerManager pm = getSystemService(PowerManager.class);
        if (!pm.isIgnoringBatteryOptimizations(getPackageName())) {
            LinearLayout warn = card();
            warn.addView(bold("Arka planda kesintisiz çalışsın"));
            warn.addView(space(6));
            warn.addView(text("Android ekran kapalıyken uygulamaları uyutabilir; bu durumda bilgisayar telefonu “bağlı değil” görür. "
                    + "Pil optimizasyonunu bu uygulama için kapatın (pil tüketimi çok düşüktür).", 14, MUTED));
            warn.addView(space(12));
            warn.addView(button("Pil optimizasyonunu kapat", GREEN, v -> {
                try {
                    startActivity(new Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:" + getPackageName())));
                } catch (Exception e) {
                    startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS));
                }
            }));
            root.addView(warn);
            root.addView(space(14));
        }

        root.addView(button("Şimdi gönder", Color.rgb(0x2A, 0x2A, 0x2E), v -> BatteryService.start(this)));
        root.addView(space(10));
        root.addView(button("Eşleşmeyi kaldır", Color.rgb(0x2A, 0x2A, 0x2E), v -> {
            BatteryService.stop(this);
            new Prefs(this).unpair();
            render();
        }));
        root.addView(space(18));
        root.addView(text("Pil bilgisi yalnızca yerel ağdaki bilgisayarınıza gönderilir.", 12.5f, MUTED));
    }

    // ---------- Görünüm yardımcıları ----------

    private int dp(float v) { return Math.round(v * getResources().getDisplayMetrics().density); }

    private TextView text(String s, float size, int color) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(size);
        t.setTextColor(color);
        t.setLineSpacing(0, 1.15f);
        return t;
    }

    private TextView bold(String s) {
        TextView t = text(s, 17, TEXT);
        t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    private View space(int h) {
        View v = new View(this);
        v.setLayoutParams(new LinearLayout.LayoutParams(1, dp(h)));
        return v;
    }

    private LinearLayout card() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(dp(18), dp(16), dp(18), dp(16));
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(CARD);
        bg.setCornerRadius(dp(14));
        bg.setStroke(dp(1), Color.argb(0x14, 0xFF, 0xFF, 0xFF));
        c.setBackground(bg);
        return c;
    }

    private Button button(String s, int color, View.OnClickListener l) {
        Button b = new Button(this);
        b.setText(s);
        b.setAllCaps(false);
        b.setTextColor(Color.WHITE);
        b.setTextSize(15);
        b.setGravity(Gravity.CENTER);
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(color);
        bg.setCornerRadius(dp(12));
        b.setBackground(bg);
        b.setStateListAnimator(null);
        b.setLayoutParams(new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(50)));
        b.setOnClickListener(l);
        return b;
    }
}
