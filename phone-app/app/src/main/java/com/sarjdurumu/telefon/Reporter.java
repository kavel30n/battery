package com.sarjdurumu.telefon;

import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.os.BatteryManager;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.net.InterfaceAddress;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/** Pil durumunu bilgisayara gönderir; bilgisayarın adresi değiştiyse yerel ağda yayınla arar. */
final class Reporter {
    static final int DISCOVERY_PORT = 47801;

    enum Result { OK, UNREACHABLE, UNPAIRED }

    /** Telefonun anlık pil durumu. */
    static final class Battery {
        final int level;
        final boolean charging;
        final boolean full;

        Battery(int level, boolean charging, boolean full) {
            this.level = level;
            this.charging = charging;
            this.full = full;
        }

        static Battery read(Context c) {
            Intent i = c.registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
            return from(i);
        }

        static Battery from(Intent i) {
            if (i == null) return new Battery(0, false, false);
            int level = i.getIntExtra(BatteryManager.EXTRA_LEVEL, 0);
            int scale = i.getIntExtra(BatteryManager.EXTRA_SCALE, 100);
            int pct = scale > 0 ? Math.round(level * 100f / scale) : level;
            int plugged = i.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0);
            int status = i.getIntExtra(BatteryManager.EXTRA_STATUS, BatteryManager.BATTERY_STATUS_UNKNOWN);
            boolean charging = plugged != 0;
            boolean full = charging && (status == BatteryManager.BATTERY_STATUS_FULL || pct >= 100);
            return new Battery(pct, charging, full);
        }

        boolean same(Battery o) { return o != null && o.level == level && o.charging == charging && o.full == full; }

        String describe() {
            return "%" + level + (full ? " · tam dolu" : charging ? " · şarj oluyor" : "");
        }
    }

    /** Ağ iş parçacığında çağrılmalı. */
    static Result send(Context c, Battery b) {
        Prefs prefs = new Prefs(c);
        if (!prefs.isPaired()) return Result.UNPAIRED;
        String body;
        try {
            JSONObject j = new JSONObject();
            j.put("token", prefs.token());
            j.put("id", prefs.phoneId());
            j.put("name", Prefs.deviceName(c));
            j.put("level", b.level);
            j.put("charging", b.charging);
            j.put("full", b.full);
            if (prefs.pairing()) j.put("pairing", true);
            body = j.toString();
        } catch (Exception e) { return Result.UNREACHABLE; }

        // 1) Bilinen adresler (son ulaşılan önce)
        for (String host : prefs.hosts()) {
            Result r = post(c, prefs, host, prefs.port(), body);
            if (r != Result.UNREACHABLE) return r;
        }
        // 2) Adres değişmiş olabilir: yerel ağda bilgisayarı ara
        String[] found = discover(prefs.pcId());
        if (found != null) {
            int port = Integer.parseInt(found[1]);
            Result r = post(c, prefs, found[0], port, body);
            if (r != Result.UNREACHABLE) return r;
        }
        prefs.setStatus(prefs.pcName() + " bulunamadı · aynı Wi-Fi'de mi?", false);
        return Result.UNREACHABLE;
    }

    private static Result post(Context c, Prefs prefs, String host, int port, String body) {
        HttpURLConnection con = null;
        try {
            URL url = new URL("http://" + host + ":" + port + "/report");
            con = (HttpURLConnection) url.openConnection();
            con.setConnectTimeout(2500);
            con.setReadTimeout(4000);
            con.setRequestMethod("POST");
            con.setDoOutput(true);
            con.setRequestProperty("Content-Type", "application/json; charset=utf-8");
            byte[] data = body.getBytes(StandardCharsets.UTF_8);
            con.setFixedLengthStreamingMode(data.length);
            try (OutputStream os = con.getOutputStream()) { os.write(data); }
            int code = con.getResponseCode();
            if (code == 200) {
                String resp = read(con.getInputStream());
                JSONObject j = new JSONObject(resp);
                if (!prefs.pcId().isEmpty() && !prefs.pcId().equals(j.optString("id"))) return Result.UNREACHABLE; // başka bir bilgisayar
                prefs.rememberHost(host, port);
                if (!j.optString("pc").isEmpty()) prefs.setPcName(j.optString("pc"));
                prefs.pairingDone();
                prefs.setStatus(j.optString("pc", prefs.pcName()) + " bilgisayarına bağlı", true);
                return Result.OK;
            }
            if (code == 401) {
                String err = "";
                try { err = new JSONObject(read(con.getErrorStream())).optString("error"); } catch (Exception ignored) { }
                prefs.unpair();
                prefs.setStatus("removed".equals(err)
                        ? "Bu telefon bilgisayardan kaldırıldı. Yeniden eklemek için QR kodu okutun."
                        : "Eşleşme geçersiz (bilgisayarda sıfırlanmış). QR kodu yeniden okutun.", false);
                return Result.UNPAIRED;
            }
            return Result.UNREACHABLE;
        } catch (Exception e) {
            return Result.UNREACHABLE;
        } finally {
            if (con != null) con.disconnect();
        }
    }

    /** "SARJDURUMU?pcId" yayınını gönderir, yanıt veren bilgisayarın {ip, port} bilgisini döner. */
    private static String[] discover(String pcId) {
        if (pcId == null || pcId.isEmpty()) return null;
        try (DatagramSocket s = new DatagramSocket()) {
            s.setBroadcast(true);
            s.setSoTimeout(1500);
            byte[] q = ("SARJDURUMU?" + pcId).getBytes(StandardCharsets.UTF_8);
            for (InetAddress target : broadcastAddresses())
                s.send(new DatagramPacket(q, q.length, target, DISCOVERY_PORT));
            byte[] buf = new byte[256];
            long until = System.currentTimeMillis() + 2500;
            while (System.currentTimeMillis() < until) {
                DatagramPacket r = new DatagramPacket(buf, buf.length);
                try { s.receive(r); } catch (java.net.SocketTimeoutException t) { break; }
                String msg = new String(r.getData(), 0, r.getLength(), StandardCharsets.UTF_8);
                String prefix = "SARJDURUMU!" + pcId + ":";
                if (msg.startsWith(prefix))
                    return new String[] { r.getAddress().getHostAddress(), msg.substring(prefix.length()) };
            }
        } catch (Exception ignored) { }
        return null;
    }

    private static List<InetAddress> broadcastAddresses() {
        List<InetAddress> list = new ArrayList<>();
        try {
            for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InterfaceAddress ia : ni.getInterfaceAddresses())
                    if (ia.getBroadcast() != null) list.add(ia.getBroadcast());
            }
            list.add(InetAddress.getByName("255.255.255.255"));
        } catch (Exception ignored) { }
        return list;
    }

    private static String read(InputStream in) throws java.io.IOException {
        if (in == null) return "";
        try (InputStream is = in) {
            ByteArrayOutputStream bo = new ByteArrayOutputStream();
            byte[] buf = new byte[1024];
            int n;
            while ((n = is.read(buf)) > 0) bo.write(buf, 0, n);
            return bo.toString("UTF-8");
        }
    }
}
