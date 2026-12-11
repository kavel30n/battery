package com.sarjdurumu.telefon;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.Build;
import android.provider.Settings;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.UUID;

/** Eşleşme bilgileri ve son durum. */
final class Prefs {
    private final SharedPreferences p;

    Prefs(Context c) {
        p = c.getSharedPreferences("sarj", Context.MODE_PRIVATE);
        // ANDROID_ID uygulama yeniden kurulsa da aynı kalır; böylece bilgisayar telefonu yeni bir cihaz sanmaz.
        String stable = stableId(c);
        if (stable != null && !stable.equals(p.getString("phoneId", null))) p.edit().putString("phoneId", stable).apply();
        else if (!p.contains("phoneId")) p.edit().putString("phoneId", UUID.randomUUID().toString().replace("-", "").substring(0, 16)).apply();
    }

    private static String stableId(Context c) {
        try {
            String id = Settings.Secure.getString(c.getContentResolver(), Settings.Secure.ANDROID_ID);
            if (id == null || id.length() < 8 || id.equals("9774d56d682e549c")) return null;
            return id.toLowerCase();
        } catch (Exception e) { return null; }
    }

    boolean isPaired() { return p.getString("token", null) != null; }

    void pair(List<String> hosts, int port, String token, String pcId, String pcName) {
        p.edit()
                .putString("hosts", String.join(",", hosts))
                .putInt("port", port)
                .putString("token", token)
                .putString("pcId", pcId)
                .putString("pcName", pcName)
                .putBoolean("pairing", true)
                .putString("status", "Bilgisayara bağlanılıyor…")
                .remove("lastOk")
                .apply();
    }

    void unpair() {
        p.edit().remove("hosts").remove("port").remove("token").remove("pcId").remove("pcName")
                .remove("pairing").remove("lastOk").remove("status").apply();
    }

    String phoneId() { return p.getString("phoneId", "android"); }
    String token() { return p.getString("token", null); }
    String pcId() { return p.getString("pcId", ""); }
    String pcName() { return p.getString("pcName", "bilgisayar"); }
    void setPcName(String name) { p.edit().putString("pcName", name).apply(); }
    int port() { return p.getInt("port", 47800); }
    boolean pairing() { return p.getBoolean("pairing", false); }
    void pairingDone() { p.edit().putBoolean("pairing", false).apply(); }

    List<String> hosts() {
        String h = p.getString("hosts", "");
        List<String> list = new ArrayList<>();
        for (String s : h.split(",")) if (!s.trim().isEmpty()) list.add(s.trim());
        return list;
    }

    /** Ulaşılan adresi listenin başına alır; port değiştiyse günceller. */
    void rememberHost(String host, int port) {
        List<String> list = hosts();
        list.remove(host);
        list.add(0, host);
        p.edit().putString("hosts", String.join(",", list)).putInt("port", port).apply();
    }

    long lastOk() { return p.getLong("lastOk", 0); }
    String status() { return p.getString("status", ""); }

    void setStatus(String status, boolean ok) {
        SharedPreferences.Editor e = p.edit().putString("status", status);
        if (ok) e.putLong("lastOk", System.currentTimeMillis());
        e.apply();
    }

    /** Telefonun adı: kullanıcının verdiği cihaz adı, yoksa marka + model. */
    static String deviceName(Context c) {
        String n = null;
        try { n = Settings.Global.getString(c.getContentResolver(), "device_name"); } catch (Exception ignored) { }
        if (n == null || n.trim().isEmpty()) {
            String m = Build.MANUFACTURER == null ? "" : Build.MANUFACTURER;
            String model = Build.MODEL == null ? "Android" : Build.MODEL;
            n = model.toLowerCase().startsWith(m.toLowerCase()) ? model : m + " " + model;
            if (!n.isEmpty()) n = Character.toUpperCase(n.charAt(0)) + n.substring(1);
        }
        return n.trim();
    }

    static List<String> split(String csv) {
        return csv == null ? new ArrayList<>() : new ArrayList<>(Arrays.asList(csv.split(",")));
    }
}
