package com.telefonlab.os;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.drawable.Drawable;

/** Uygulama simgelerini iOS tarzı yuvarlatılmış kareye çevirir. */
final class IconCache {

    private IconCache() {
    }

    static Bitmap round(Context context, Drawable drawable, int size) {
        Bitmap bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(bitmap);
        float radius = size * 0.235f;
        Path clip = new Path();
        clip.addRoundRect(new RectF(0, 0, size, size), radius, radius, Path.Direction.CW);
        canvas.clipPath(clip);
        canvas.drawColor(Color.WHITE);

        int inset = Math.round(size * 0.09f);
        drawable.setBounds(inset, inset, size - inset, size - inset);
        try {
            drawable.draw(canvas);
        } catch (RuntimeException ignored) {
            // Bazı simgeler çizilemez; beyaz zemin yeterli.
        }
        return bitmap;
    }
}
