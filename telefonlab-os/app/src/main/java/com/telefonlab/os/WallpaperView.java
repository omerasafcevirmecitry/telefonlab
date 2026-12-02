package com.telefonlab.os;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.Shader;
import android.view.View;

/** TelefonLab OS duvar kağıdı: yumuşak gradyan ve ışık lekeleri. */
public final class WallpaperView extends View {

    private static final int[][] PALETTES = {
            {Color.parseColor("#0F172A"), Color.parseColor("#1E3A8A"), Color.parseColor("#4C1D95")},
            {Color.parseColor("#111827"), Color.parseColor("#0F766E"), Color.parseColor("#1E40AF")},
            {Color.parseColor("#1F2937"), Color.parseColor("#7C2D12"), Color.parseColor("#BE123C")},
            {Color.parseColor("#0B1120"), Color.parseColor("#312E81"), Color.parseColor("#0E7490")},
            {Color.parseColor("#18181B"), Color.parseColor("#3F3F46"), Color.parseColor("#6D28D9")}
    };

    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint blobPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private int paletteIndex;

    public WallpaperView(Context context) {
        super(context);
        setLayerType(LAYER_TYPE_SOFTWARE, null);
    }

    public void setPalette(int index) {
        paletteIndex = Math.floorMod(index, PALETTES.length);
        invalidate();
    }

    public int getPalette() {
        return paletteIndex;
    }

    public static int paletteCount() {
        return PALETTES.length;
    }

    @Override
    protected void onDraw(Canvas canvas) {
        int width = getWidth();
        int height = getHeight();
        int[] colors = PALETTES[Math.floorMod(paletteIndex, PALETTES.length)];

        paint.setShader(new LinearGradient(0, 0, width * 0.35f, height,
                colors, new float[]{0f, 0.55f, 1f}, Shader.TileMode.CLAMP));
        canvas.drawRect(0, 0, width, height, paint);
        paint.setShader(null);

        blobPaint.setShader(null);
        blobPaint.setColor(Color.argb(38, 255, 255, 255));
        canvas.drawCircle(width * 0.82f, height * 0.14f, width * 0.42f, blobPaint);

        blobPaint.setColor(Color.argb(30, 147, 197, 253));
        canvas.drawCircle(width * 0.1f, height * 0.42f, width * 0.36f, blobPaint);

        blobPaint.setColor(Color.argb(26, 196, 181, 253));
        canvas.drawCircle(width * 0.6f, height * 0.88f, width * 0.5f, blobPaint);

        blobPaint.setColor(Color.argb(46, 0, 0, 0));
        canvas.drawRect(0, height * 0.72f, width, height, blobPaint);
    }
}
