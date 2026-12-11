package com.sarjdurumu.telefon;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.ServiceInfo;
import android.net.ConnectivityManager;
import android.net.Network;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Arka planda çalışır: pil yüzdesi ya da şarj durumu değişince ve 3 dakikada bir
 * (bilgisayar telefonun hâlâ ağda olduğunu bilsin diye) durumu bilgisayara gönderir.
 */
public class BatteryService extends Service {
    static final String CHANNEL = "baglanti";
    static final int NOTIFICATION_ID = 1;
    static final long HEARTBEAT_MS = 3 * 60 * 1000;
    /** Bilgisayara ulaşılamıyorsa daha sık dene (ör. bilgisayar uykudan yeni uyandı). */
    static final long RETRY_MS = 60 * 1000;

    /** Arayüz durumu yenilesin diye. */
    static final String ACTION_STATUS = "com.sarjdurumu.telefon.STATUS";

    private final ExecutorService net = Executors.newSingleThreadExecutor();
    private final Handler handler = new Handler(Looper.getMainLooper());
    private Reporter.Battery last;
    private Reporter.Battery lastSent;
    private boolean lastOk;
    private ConnectivityManager.NetworkCallback netCallback;

    private final BroadcastReceiver batteryReceiver = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            last = Reporter.Battery.from(i);
            // Yalnızca değişince gönder (bu yayın sıcaklık/voltaj değişiminde de gelir)
            if (!last.same(lastSent)) sendNow();
            else updateNotification();
        }
    };

    private final Runnable heartbeat = new Runnable() {
        @Override public void run() {
            sendNow();
        }
    };

    static void start(Context c) {
        Intent i = new Intent(c, BatteryService.class);
        if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i);
        else c.startService(i);
    }

    static void stop(Context c) {
        c.stopService(new Intent(c, BatteryService.class));
    }

    @Override public void onCreate() {
        super.onCreate();
        createChannel();
        Notification n = buildNotification("Bağlanılıyor…");
        if (Build.VERSION.SDK_INT >= 34)
            startForeground(NOTIFICATION_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        else
            startForeground(NOTIFICATION_ID, n);

        registerReceiver(batteryReceiver, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));

        // Wi-Fi'ye yeniden bağlanınca hemen gönder
        ConnectivityManager cm = getSystemService(ConnectivityManager.class);
        netCallback = new ConnectivityManager.NetworkCallback() {
            @Override public void onAvailable(Network network) {
                handler.postDelayed(BatteryService.this::sendNow, 2000);
            }
        };
        try { cm.registerDefaultNetworkCallback(netCallback); } catch (Exception ignored) { netCallback = null; }
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (!new Prefs(this).isPaired()) { stopSelf(); return START_NOT_STICKY; }
        sendNow();
        return START_STICKY;
    }

    void sendNow() {
        handler.removeCallbacks(heartbeat);
        final Reporter.Battery b = last != null ? last : Reporter.Battery.read(this);
        net.execute(() -> {
            Reporter.Result r = Reporter.send(this, b);
            handler.post(() -> {
                if (r == Reporter.Result.UNPAIRED) {
                    sendBroadcast(new Intent(ACTION_STATUS).setPackage(getPackageName()));
                    stopSelf();
                    return;
                }
                lastOk = r == Reporter.Result.OK;
                if (lastOk) lastSent = b;
                updateNotification();
                sendBroadcast(new Intent(ACTION_STATUS).setPackage(getPackageName()));
                handler.postDelayed(heartbeat, lastOk ? HEARTBEAT_MS : RETRY_MS);
            });
        });
    }

    private void updateNotification() {
        Prefs p = new Prefs(this);
        String text = lastOk
                ? p.pcName() + " bilgisayarına bağlı" + (last != null ? " · " + last.describe() : "")
                : p.status();
        getSystemService(NotificationManager.class).notify(NOTIFICATION_ID, buildNotification(text));
    }

    private void createChannel() {
        NotificationChannel ch = new NotificationChannel(CHANNEL, "Bilgisayar bağlantısı", NotificationManager.IMPORTANCE_MIN);
        ch.setDescription("Pil durumunun bilgisayara gönderildiğini gösterir");
        ch.setShowBadge(false);
        getSystemService(NotificationManager.class).createNotificationChannel(ch);
    }

    private Notification buildNotification(String text) {
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class),
                PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        return new Notification.Builder(this, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle("Şarj Durumu")
                .setContentText(text)
                .setContentIntent(open)
                .setOngoing(true)
                .setShowWhen(false)
                .build();
    }

    @Override public void onDestroy() {
        handler.removeCallbacksAndMessages(null);
        try { unregisterReceiver(batteryReceiver); } catch (Exception ignored) { }
        if (netCallback != null) {
            try { getSystemService(ConnectivityManager.class).unregisterNetworkCallback(netCallback); } catch (Exception ignored) { }
        }
        net.shutdownNow();
        super.onDestroy();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
