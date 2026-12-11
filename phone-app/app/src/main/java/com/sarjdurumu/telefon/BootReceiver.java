package com.sarjdurumu.telefon;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** Telefon açılınca ya da uygulama güncellenince, eşleşme varsa arka plan servisini başlatır. */
public class BootReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context c, Intent i) {
        if (new Prefs(c).isPaired()) {
            try { BatteryService.start(c); } catch (Exception ignored) { }
        }
    }
}
