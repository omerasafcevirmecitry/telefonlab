package com.telefonlab.os;

import android.content.ComponentName;
import android.graphics.Bitmap;

/** Ana ekranda gösterilen tek bir uygulama. */
public final class AppEntry {
    public final String label;
    public final String packageName;
    public final ComponentName component;
    public Bitmap icon;

    public AppEntry(String label, String packageName, ComponentName component) {
        this.label = label;
        this.packageName = packageName;
        this.component = component;
    }
}
