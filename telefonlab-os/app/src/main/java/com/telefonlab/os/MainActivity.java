package com.telefonlab.os;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.content.pm.ActivityInfo;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.GradientDrawable;
import android.hardware.camera2.CameraCharacteristics;
import android.hardware.camera2.CameraManager;
import android.net.Uri;
import android.os.BatteryManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.util.Log;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.text.Collator;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

/** TelefonLab OS ana ekranı: iOS/One UI karışımı bir başlatıcı. */
public final class MainActivity extends Activity {

    private static final String TAG = "TelefonLabOS";
    private static final int COLUMNS = 4;
    private static final int ROWS = 5;
    private static final int ICON_DP = 54;
    private static final int DOCK_ICON_DP = 56;

    private static final String[] DOCK_PACKAGES = {
            "com.google.android.dialer",
            "com.android.dialer",
            "com.google.android.apps.messaging",
            "com.android.messaging",
            "com.android.chrome",
            "com.google.android.googlequicksearchbox",
            "com.android.camera2",
            "com.google.android.apps.photos",
            "com.android.settings"
    };

    private final List<AppEntry> apps = new ArrayList<>();
    private final List<View> dotViews = new ArrayList<>();
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Locale turkish = new Locale("tr", "TR");

    private SharedPreferences prefs;
    private WallpaperView wallpaper;
    private LinearLayout pagesHost;
    private HorizontalScrollView pager;
    private LinearLayout dotsRow;
    private TextView clockSmall;
    private TextView batteryText;
    private TextView bigTime;
    private TextView dateText;
    private LinearLayout dock;
    private FrameLayout searchOverlay;
    private LinearLayout searchResults;
    private EditText searchInput;
    private TextView emptyHint;
    private FrameLayout controlOverlay;
    private LinearLayout contentRoot;
    private int pageWidth;

    private CameraManager cameraManager;
    private String torchId;
    private boolean torchOn;

    private final Runnable ticker = new Runnable() {
        @Override
        public void run() {
            updateClock();
            updateBatteryFromSystem();
            handler.postDelayed(this, 20000L);
        }
    };

    private final BroadcastReceiver batteryReceiver = new BroadcastReceiver() {
        @Override
        public void onReceive(Context context, Intent intent) {
            updateBattery(intent);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        prefs = getSharedPreferences("telefonlab_os", MODE_PRIVATE);
        try {
            applyFullscreen();
            buildUi();
            wallpaper.post(this::loadAppsSafely);
        } catch (Throwable error) {
            // Bir başlatıcı çökerse kullanıcı ana ekransız kalır; en azından
            // nedeni gösteren sade bir ekran açıyoruz.
            Log.e(TAG, "Ana ekran oluşturulamadı", error);
            showFallback(error);
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        applyFullscreen();
        try {
            registerReceiver(batteryReceiver, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
        } catch (RuntimeException error) {
            Log.w(TAG, "Pil alıcısı kaydedilemedi", error);
        }
        handler.removeCallbacks(ticker);
        handler.post(ticker);
    }

    @Override
    protected void onPause() {
        super.onPause();
        handler.removeCallbacks(ticker);
        try {
            unregisterReceiver(batteryReceiver);
        } catch (IllegalArgumentException ignored) {
            // Kayıtlı değildi.
        }
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) applyFullscreen();
    }

    @Override
    public void onBackPressed() {
        if (searchOverlay.getVisibility() == View.VISIBLE) {
            hideSearch();
            return;
        }
        if (controlOverlay.getVisibility() == View.VISIBLE) {
            controlOverlay.setVisibility(View.GONE);
            return;
        }
        super.onBackPressed();
    }

    // ---------------------------------------------------------------- görünüm

    private void applyFullscreen() {
        Window window = getWindow();
        try {
            window.addFlags(WindowManager.LayoutParams.FLAG_DRAWS_SYSTEM_BAR_BACKGROUNDS);
            window.setStatusBarColor(Color.TRANSPARENT);
            window.setNavigationBarColor(Color.TRANSPARENT);
            if (Build.VERSION.SDK_INT >= 30) {
                // Android 11+ ve özellikle Android 15'te (API 35) kenardan kenara
                // çizim zorunlu; eski setSystemUiVisibility bayrakları yok sayılıyor.
                WindowInsetsController controller = window.getInsetsController();
                if (controller != null) {
                    controller.setSystemBarsBehavior(
                            WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
                    controller.hide(WindowInsets.Type.navigationBars());
                }
            } else {
                window.getDecorView().setSystemUiVisibility(
                        View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                                | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                                | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                                | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                                | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY);
            }
        } catch (RuntimeException error) {
            Log.w(TAG, "Tam ekran ayarlanamadı", error);
        }
    }

    /** İçeriği çentik ve sistem çubuklarının altında bırakmamak için dolguyu inset kadar artırır. */
    private void applyInsets(WindowInsets insets) {
        if (contentRoot == null || insets == null) return;
        int left = 0, top = 0, right = 0, bottom = 0;
        try {
            if (Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets bars = insets.getInsets(
                        WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                left = bars.left;
                top = bars.top;
                right = bars.right;
                bottom = bars.bottom;
            } else {
                left = insets.getSystemWindowInsetLeft();
                top = insets.getSystemWindowInsetTop();
                right = insets.getSystemWindowInsetRight();
                bottom = insets.getSystemWindowInsetBottom();
            }
        } catch (RuntimeException error) {
            Log.w(TAG, "Ekran kenarları okunamadı", error);
            return;
        }
        contentRoot.setPadding(dp(18) + left, dp(14) + top, dp(18) + right, dp(12) + bottom);
    }

    private int dp(float value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private GradientDrawable rounded(int color, float radiusDp) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setColor(color);
        drawable.setCornerRadius(dp(radiusDp));
        return drawable;
    }

    private TextView label(String textValue, float sizeSp, int color, boolean bold) {
        TextView view = new TextView(this);
        view.setText(textValue);
        view.setTextSize(sizeSp);
        view.setTextColor(color);
        view.setIncludeFontPadding(false);
        view.setTypeface(Typeface.create(bold ? "sans-serif-medium" : "sans-serif", Typeface.NORMAL));
        return view;
    }

    private void buildUi() {
        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Color.BLACK);

        wallpaper = new WallpaperView(this);
        wallpaper.setPalette(prefs.getInt("wallpaper", 0));
        root.addView(wallpaper, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setPadding(dp(18), dp(14), dp(18), dp(12));
        contentRoot = content;
        root.setOnApplyWindowInsetsListener((view, insets) -> {
            applyInsets(insets);
            return insets;
        });
        root.addView(content, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Durum satırı
        LinearLayout status = new LinearLayout(this);
        status.setOrientation(LinearLayout.HORIZONTAL);
        status.setGravity(Gravity.CENTER_VERTICAL);
        clockSmall = label("", 13, 0xE6FFFFFF, true);
        batteryText = label("", 13, 0xE6FFFFFF, true);
        status.addView(clockSmall);
        View spacer = new View(this);
        status.addView(spacer, new LinearLayout.LayoutParams(0, 1, 1f));
        status.addView(batteryText);
        status.setOnClickListener(view -> showControlCenter());
        content.addView(status, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(26)));

        // Saat ve tarih
        bigTime = label("", 46, Color.WHITE, false);
        bigTime.setTypeface(Typeface.create("sans-serif-light", Typeface.NORMAL));
        bigTime.setLetterSpacing(-0.02f);
        content.addView(bigTime, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        dateText = label("", 14, 0xCCFFFFFF, false);
        LinearLayout.LayoutParams dateParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        dateParams.topMargin = dp(-2);
        content.addView(dateText, dateParams);

        // Uygulama sayfaları
        pager = new HorizontalScrollView(this);
        pager.setHorizontalScrollBarEnabled(false);
        pager.setOverScrollMode(View.OVER_SCROLL_NEVER);
        pager.setFillViewport(true);
        pagesHost = new LinearLayout(this);
        pagesHost.setOrientation(LinearLayout.HORIZONTAL);
        pager.addView(pagesHost, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.MATCH_PARENT));
        pager.addOnLayoutChangeListener((view, left, top, right, bottom, oldLeft, oldTop, oldRight, oldBottom) -> {
            if (pager.getWidth() <= 0 || pager.getWidth() == pageWidth) return;
            pageWidth = pager.getWidth();
            if (!apps.isEmpty()) buildPages();
        });
        pager.setOnScrollChangeListener((view, x, y, oldX, oldY) -> updateDots(x));
        LinearLayout.LayoutParams pagerParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f);
        pagerParams.topMargin = dp(10);
        content.addView(pager, pagerParams);

        dotsRow = new LinearLayout(this);
        dotsRow.setOrientation(LinearLayout.HORIZONTAL);
        dotsRow.setGravity(Gravity.CENTER);
        content.addView(dotsRow, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(20)));

        // Dock
        dock = new LinearLayout(this);
        dock.setOrientation(LinearLayout.HORIZONTAL);
        dock.setGravity(Gravity.CENTER);
        dock.setPadding(dp(10), dp(8), dp(10), dp(8));
        dock.setBackground(rounded(0x2EFFFFFF, 26));
        LinearLayout.LayoutParams dockParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        dockParams.bottomMargin = dp(10);
        content.addView(dock, dockParams);

        // Arama hapı
        TextView searchPill = label("🔍   Uygulama ara", 14, 0xE6FFFFFF, false);
        searchPill.setGravity(Gravity.CENTER);
        searchPill.setBackground(rounded(0x33FFFFFF, 22));
        searchPill.setOnClickListener(view -> showSearch());
        content.addView(searchPill, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(44)));

        // content yukarıda bir kez eklendi; ikinci addView "child already has a parent" hatası veriyordu.
        controlOverlay = buildControlCenter();
        root.addView(controlOverlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        controlOverlay.setVisibility(View.GONE);

        searchOverlay = buildSearchOverlay();
        root.addView(searchOverlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        searchOverlay.setVisibility(View.GONE);

        setContentView(root);
        updateClock();
    }

    private FrameLayout buildSearchOverlay() {
        FrameLayout overlay = new FrameLayout(this);
        overlay.setBackgroundColor(0xF20B1120);
        overlay.setOnClickListener(view -> hideSearch());

        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setPadding(dp(18), dp(56), dp(18), dp(18));
        panel.setOnClickListener(view -> { /* dokunuşu yut */ });
        overlay.addView(panel, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        searchInput = new EditText(this);
        searchInput.setSingleLine(true);
        searchInput.setHint("Uygulama ara");
        searchInput.setHintTextColor(0x80FFFFFF);
        searchInput.setTextColor(Color.WHITE);
        searchInput.setTextSize(15);
        searchInput.setInputType(InputType.TYPE_CLASS_TEXT);
        searchInput.setBackground(rounded(0x33FFFFFF, 22));
        searchInput.setPadding(dp(18), dp(12), dp(18), dp(12));
        panel.addView(searchInput, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(48)));
        searchInput.addTextChangedListener(new TextWatcher() {
            @Override
            public void beforeTextChanged(CharSequence s, int start, int count, int after) {
            }

            @Override
            public void onTextChanged(CharSequence s, int start, int before, int count) {
            }

            @Override
            public void afterTextChanged(Editable s) {
                renderSearchResults(s.toString());
            }
        });

        emptyHint = label("Yazmaya başla; uygulamalar burada listelenir.", 13, 0x99FFFFFF, false);
        LinearLayout.LayoutParams hintParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        hintParams.topMargin = dp(16);
        panel.addView(emptyHint, hintParams);

        ScrollView scroll = new ScrollView(this);
        searchResults = new LinearLayout(this);
        searchResults.setOrientation(LinearLayout.VERTICAL);
        scroll.addView(searchResults);
        LinearLayout.LayoutParams scrollParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f);
        scrollParams.topMargin = dp(10);
        panel.addView(scroll, scrollParams);

        TextView close = label("Kapat", 13, 0xCCBFDBFE, true);
        close.setGravity(Gravity.CENTER);
        close.setPadding(0, dp(12), 0, dp(4));
        close.setOnClickListener(view -> hideSearch());
        panel.addView(close);
        return overlay;
    }

    private FrameLayout buildControlCenter() {
        FrameLayout overlay = new FrameLayout(this);
        overlay.setBackgroundColor(0x99000000);
        overlay.setOnClickListener(view -> overlay.setVisibility(View.GONE));

        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setPadding(dp(12), dp(48), dp(12), dp(16));
        panel.setBackground(rounded(0x40FFFFFF, 28));
        panel.setOnClickListener(view -> { /* dokunuşu yut */ });
        FrameLayout.LayoutParams panelParams = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        panelParams.setMargins(dp(10), dp(38), dp(10), 0);
        panelParams.gravity = Gravity.TOP;
        overlay.addView(panel, panelParams);

        TextView title = label("Kontrol Merkezi", 15, Color.WHITE, true);
        title.setPadding(dp(8), 0, 0, dp(6));
        panel.addView(title);

        LinearLayout row1 = new LinearLayout(this);
        row1.setOrientation(LinearLayout.HORIZONTAL);
        row1.addView(tile("📶", "Wi-Fi", () -> openSettings(Settings.ACTION_WIFI_SETTINGS)));
        row1.addView(tile("🔷", "Bluetooth", () -> openSettings(Settings.ACTION_BLUETOOTH_SETTINGS)));
        row1.addView(tile("🔦", "El feneri", this::toggleTorch));
        row1.addView(tile("✈️", "Uçak modu", () -> openSettings(Settings.ACTION_AIRPLANE_MODE_SETTINGS)));
        panel.addView(row1);

        LinearLayout row2 = new LinearLayout(this);
        row2.setOrientation(LinearLayout.HORIZONTAL);
        row2.addView(tile("🖼️", "Duvar kağıdı", this::cycleWallpaper));
        row2.addView(tile("🔎", "Uygulama ara", this::showSearch));
        row2.addView(tile("⚙️", "Ayarlar", () -> openSettings(Settings.ACTION_SETTINGS)));
        row2.addView(tile("⬇️", "Bildirimler", this::expandNotifications));
        panel.addView(row2);

        TextView hint = label("Kapatmak için boş alana dokun", 11, 0xB3FFFFFF, false);
        hint.setGravity(Gravity.CENTER);
        hint.setPadding(0, dp(10), 0, 0);
        panel.addView(hint);
        return overlay;
    }

    private View tile(String emoji, String textValue, Runnable action) {
        LinearLayout cell = new LinearLayout(this);
        cell.setOrientation(LinearLayout.VERTICAL);
        cell.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams cellParams = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        cellParams.setMargins(dp(3), dp(3), dp(3), dp(3));
        cell.setLayoutParams(cellParams);

        TextView circle = label(emoji, 20, Color.WHITE, false);
        circle.setGravity(Gravity.CENTER);
        GradientDrawable background = new GradientDrawable();
        background.setShape(GradientDrawable.OVAL);
        background.setColor(0x33FFFFFF);
        circle.setBackground(background);
        cell.addView(circle, new LinearLayout.LayoutParams(dp(54), dp(54)));

        TextView caption = label(textValue, 11, Color.WHITE, false);
        caption.setGravity(Gravity.CENTER);
        caption.setMaxLines(1);
        caption.setEllipsize(TextUtils.TruncateAt.END);
        LinearLayout.LayoutParams captionParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        captionParams.topMargin = dp(4);
        cell.addView(caption, captionParams);

        cell.setOnClickListener(view -> {
            controlOverlay.setVisibility(View.GONE);
            action.run();
        });
        return cell;
    }

    // ------------------------------------------------------------------- veri

    private void loadAppsSafely() {
        try {
            loadApps();
        } catch (Throwable error) {
            Log.e(TAG, "Uygulama listesi yüklenemedi", error);
            apps.clear();
            buildPages();
            buildDock();
            toast("Uygulama listesi okunamadı: " + describe(error));
        }
    }

    /** Bir başlatıcı çökerse ana ekransız kalmamak için sade yedek ekran. */
    private void showFallback(Throwable error) {
        try {
            LinearLayout box = new LinearLayout(this);
            box.setOrientation(LinearLayout.VERTICAL);
            box.setGravity(Gravity.CENTER);
            box.setBackgroundColor(0xFF0B1120);
            box.setPadding(dp(26), dp(26), dp(26), dp(26));

            TextView title = label("TelefonLab OS", 24, Color.WHITE, true);
            title.setGravity(Gravity.CENTER);
            box.addView(title);

            TextView detail = label("Ana ekran yüklenemedi.\n" + describe(error), 13, 0xFFFCA5A5, false);
            detail.setGravity(Gravity.CENTER);
            LinearLayout.LayoutParams detailParams = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            detailParams.topMargin = dp(14);
            box.addView(detail, detailParams);

            TextView hint = label("Ayarlar > Uygulamalar > TelefonLab OS > Depolama > Verileri temizle "
                    + "adımını dene. Açılmazsa Ayarlar > Uygulamalar > Varsayılan uygulamalar bölümünden "
                    + "klasik ana ekrana dön.", 12, 0xCCBFDBFE, false);
            hint.setGravity(Gravity.CENTER);
            LinearLayout.LayoutParams hintParams = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            hintParams.topMargin = dp(12);
            box.addView(hint, hintParams);

            box.setOnClickListener(view -> openSettings(Settings.ACTION_SETTINGS));
            setContentView(box);
        } catch (Throwable fatal) {
            Log.e(TAG, "Yedek ekran açılamadı", fatal);
            TextView plain = new TextView(this);
            plain.setText("TelefonLab OS açılamadı.");
            plain.setTextColor(Color.WHITE);
            setContentView(plain);
        }
    }

    private static String describe(Throwable error) {
        String message = error.getMessage();
        return error.getClass().getSimpleName()
                + (message == null || message.isEmpty() ? "" : ": " + message);
    }

    private void loadApps() {
        PackageManager pm = getPackageManager();
        Intent intent = new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
        List<ResolveInfo> resolved;
        try {
            resolved = pm.queryIntentActivities(intent, 0);
        } catch (RuntimeException error) {
            toast("Uygulama listesi okunamadı: " + error.getMessage());
            return;
        }

        Collator collator = Collator.getInstance(turkish);
        List<AppEntry> list = new ArrayList<>();
        for (ResolveInfo info : resolved) {
            ActivityInfo activityInfo = info.activityInfo;
            if (activityInfo == null) continue;
            if (getPackageName().equals(activityInfo.packageName)) continue;
            CharSequence loaded = info.loadLabel(pm);
            String name = loaded == null ? activityInfo.packageName : loaded.toString();
            list.add(new AppEntry(name, activityInfo.packageName,
                    new android.content.ComponentName(activityInfo.packageName, activityInfo.name)));
        }
        list.sort((first, second) -> collator.compare(first.label, second.label));

        int iconPixels = Math.max(dp(ICON_DP), 96);
        for (AppEntry entry : list) {
            try {
                entry.icon = IconCache.round(this, pm.getApplicationIcon(entry.packageName), iconPixels);
            } catch (Throwable error) {
                try {
                    entry.icon = IconCache.round(this, pm.getDefaultActivityIcon(), iconPixels);
                } catch (Throwable ignored) {
                    entry.icon = null;
                }
            }
        }

        apps.clear();
        apps.addAll(list);
        buildPages();
        buildDock();
    }

    private void buildPages() {
        pagesHost.removeAllViews();
        dotsRow.removeAllViews();
        dotViews.clear();

        int screenWidth = getResources().getDisplayMetrics().widthPixels;
        pageWidth = pager.getWidth() > 0
                ? pager.getWidth()
                : Math.max(dp(200), screenWidth - dp(36));
        int perPage = COLUMNS * ROWS;
        int pageCount = Math.max(1, (apps.size() + perPage - 1) / perPage);

        for (int pageIndex = 0; pageIndex < pageCount; pageIndex++) {
            LinearLayout page = new LinearLayout(this);
            page.setOrientation(LinearLayout.VERTICAL);
            page.setPadding(dp(2), 0, dp(2), 0);

            for (int rowIndex = 0; rowIndex < ROWS; rowIndex++) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                for (int column = 0; column < COLUMNS; column++) {
                    int index = pageIndex * perPage + rowIndex * COLUMNS + column;
                    if (index < apps.size()) {
                        row.addView(buildCell(apps.get(index)));
                    } else {
                        View empty = new View(this);
                        row.addView(empty, new LinearLayout.LayoutParams(0, dp(96), 1f));
                    }
                }
                page.addView(row, new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
            }
            pagesHost.addView(page, new FrameLayout.LayoutParams(
                    pageWidth, ViewGroup.LayoutParams.MATCH_PARENT));
        }

        for (int index = 0; index < pageCount; index++) {
            View dot = new View(this);
            GradientDrawable dotBackground = new GradientDrawable();
            dotBackground.setShape(GradientDrawable.OVAL);
            dotBackground.setColor(index == 0 ? Color.WHITE : 0x66FFFFFF);
            dot.setBackground(dotBackground);
            LinearLayout.LayoutParams dotParams = new LinearLayout.LayoutParams(dp(7), dp(7));
            dotParams.setMargins(dp(4), 0, dp(4), 0);
            dotsRow.addView(dot, dotParams);
            dotViews.add(dot);
        }
        dotsRow.setVisibility(pageCount > 1 ? View.VISIBLE : View.INVISIBLE);
        pager.scrollTo(0, 0);
    }

    private View buildCell(AppEntry app) {
        LinearLayout cell = new LinearLayout(this);
        cell.setOrientation(LinearLayout.VERTICAL);
        cell.setGravity(Gravity.CENTER_HORIZONTAL);
        cell.setPadding(0, dp(4), 0, dp(4));
        cell.setLayoutParams(new LinearLayout.LayoutParams(0, dp(96), 1f));

        ImageView icon = new ImageView(this);
        if (app.icon != null) icon.setImageBitmap(app.icon);
        icon.setScaleType(ImageView.ScaleType.FIT_CENTER);
        cell.addView(icon, new LinearLayout.LayoutParams(dp(ICON_DP), dp(ICON_DP)));

        TextView name = label(app.label, 11, Color.WHITE, false);
        name.setGravity(Gravity.CENTER);
        name.setSingleLine(true);
        name.setEllipsize(TextUtils.TruncateAt.END);
        name.setShadowLayer(dp(3), 0, dp(1), 0x99000000);
        LinearLayout.LayoutParams nameParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        nameParams.topMargin = dp(4);
        cell.addView(name, nameParams);

        cell.setOnClickListener(view -> launch(app));
        cell.setOnLongClickListener(view -> {
            openAppInfo(app);
            return true;
        });
        return cell;
    }

    private void buildDock() {
        dock.removeAllViews();
        List<AppEntry> chosen = new ArrayList<>();
        Set<String> used = new HashSet<>();
        for (String packageName : DOCK_PACKAGES) {
            for (AppEntry entry : apps) {
                if (chosen.size() >= 4) break;
                if (!entry.packageName.equals(packageName) || used.contains(packageName)) continue;
                chosen.add(entry);
                used.add(packageName);
            }
        }
        for (AppEntry entry : apps) {
            if (chosen.size() >= 4) break;
            if (used.contains(entry.packageName)) continue;
            chosen.add(entry);
            used.add(entry.packageName);
        }

        for (AppEntry entry : chosen) {
            LinearLayout slot = new LinearLayout(this);
            slot.setOrientation(LinearLayout.VERTICAL);
            slot.setGravity(Gravity.CENTER);
            slot.setLayoutParams(new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            ImageView icon = new ImageView(this);
            if (entry.icon != null) icon.setImageBitmap(entry.icon);
            icon.setScaleType(ImageView.ScaleType.FIT_CENTER);
            slot.addView(icon, new LinearLayout.LayoutParams(dp(DOCK_ICON_DP), dp(DOCK_ICON_DP)));
            slot.setOnClickListener(view -> launch(entry));
            slot.setOnLongClickListener(view -> {
                openAppInfo(entry);
                return true;
            });
            dock.addView(slot);
        }
    }

    private void renderSearchResults(String query) {
        searchResults.removeAllViews();
        String needle = query == null ? "" : query.trim().toLowerCase(turkish);
        if (needle.isEmpty()) {
            emptyHint.setText("Yazmaya başla; uygulamalar burada listelenir.");
            emptyHint.setVisibility(View.VISIBLE);
            return;
        }

        int matches = 0;
        for (AppEntry entry : apps) {
            if (!entry.label.toLowerCase(turkish).contains(needle)) continue;
            matches++;
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(0, dp(8), 0, dp(8));

            ImageView icon = new ImageView(this);
            if (entry.icon != null) icon.setImageBitmap(entry.icon);
            row.addView(icon, new LinearLayout.LayoutParams(dp(34), dp(34)));

            TextView name = label(entry.label, 15, Color.WHITE, false);
            LinearLayout.LayoutParams nameParams = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            nameParams.leftMargin = dp(12);
            row.addView(name, nameParams);

            row.setOnClickListener(view -> {
                hideSearch();
                launch(entry);
            });
            searchResults.addView(row);
        }

        emptyHint.setVisibility(matches == 0 ? View.VISIBLE : View.GONE);
        if (matches == 0) emptyHint.setText("Eşleşen uygulama yok.");
    }

    private void updateDots(int scrollX) {
        if (dotViews.isEmpty() || pageWidth <= 0) return;
        int index = Math.round((float) scrollX / pageWidth);
        index = Math.max(0, Math.min(dotViews.size() - 1, index));
        for (int i = 0; i < dotViews.size(); i++) {
            GradientDrawable background = new GradientDrawable();
            background.setShape(GradientDrawable.OVAL);
            background.setColor(i == index ? Color.WHITE : 0x66FFFFFF);
            dotViews.get(i).setBackground(background);
        }
    }

    // ----------------------------------------------------------------- eylemler

    private void launch(AppEntry app) {
        Intent intent = new Intent(Intent.ACTION_MAIN)
                .addCategory(Intent.CATEGORY_LAUNCHER)
                .setComponent(app.component)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_RESET_TASK_IF_NEEDED);
        try {
            startActivity(intent);
        } catch (ActivityNotFoundException error) {
            toast(app.label + " açılamadı.");
        }
    }

    private void openAppInfo(AppEntry app) {
        Intent intent = new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                Uri.parse("package:" + app.packageName));
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            startActivity(intent);
        } catch (ActivityNotFoundException error) {
            toast("Uygulama bilgisi açılamadı.");
        }
    }

    private void openSettings(String action) {
        Intent intent = new Intent(action);
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            startActivity(intent);
        } catch (ActivityNotFoundException error) {
            toast("Bu ayar ekranı bu cihazda yok.");
        }
    }

    private void expandNotifications() {
        try {
            Object service = getSystemService("statusbar");
            if (service == null) {
                openSettings(Settings.ACTION_SETTINGS);
                return;
            }
            service.getClass().getMethod("expandNotificationsPanel").invoke(service);
        } catch (Exception error) {
            openSettings(Settings.ACTION_SETTINGS);
        }
    }

    private void toggleTorch() {
        try {
            if (cameraManager == null) {
                cameraManager = (CameraManager) getSystemService(Context.CAMERA_SERVICE);
            }
            if (torchId == null) {
                for (String id : cameraManager.getCameraIdList()) {
                    Boolean available = cameraManager.getCameraCharacteristics(id)
                            .get(CameraCharacteristics.FLASH_INFO_AVAILABLE);
                    if (Boolean.TRUE.equals(available)) {
                        torchId = id;
                        break;
                    }
                }
            }
            if (torchId == null) {
                toast("Bu cihazda flaş bulunamadı.");
                return;
            }
            torchOn = !torchOn;
            cameraManager.setTorchMode(torchId, torchOn);
        } catch (Exception error) {
            toast("El feneri açılamadı.");
        }
    }

    private void cycleWallpaper() {
        int next = (wallpaper.getPalette() + 1) % WallpaperView.paletteCount();
        wallpaper.setPalette(next);
        prefs.edit().putInt("wallpaper", next).apply();
    }

    private void showSearch() {
        searchOverlay.setVisibility(View.VISIBLE);
        searchInput.setText("");
        renderSearchResults("");
        searchInput.requestFocus();
        searchInput.postDelayed(() -> {
            InputMethodManager manager = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
            if (manager != null) manager.showSoftInput(searchInput, InputMethodManager.SHOW_IMPLICIT);
        }, 120);
    }

    private void hideSearch() {
        searchOverlay.setVisibility(View.GONE);
        InputMethodManager manager = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
        if (manager != null) manager.hideSoftInputFromWindow(searchInput.getWindowToken(), 0);
    }

    private void showControlCenter() {
        controlOverlay.setVisibility(View.VISIBLE);
    }

    private void updateClock() {
        Date now = new Date();
        clockSmall.setText(new SimpleDateFormat("HH:mm", turkish).format(now));
        bigTime.setText(new SimpleDateFormat("HH:mm", turkish).format(now));
        dateText.setText(new SimpleDateFormat("d MMMM EEEE", turkish).format(now));
    }

    private void updateBatteryFromSystem() {
        try {
            updateBattery(registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED)));
        } catch (RuntimeException error) {
            Log.w(TAG, "Pil bilgisi okunamadı", error);
        }
    }

    private void updateBattery(Intent intent) {
        if (intent == null) return;
        int level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1);
        int scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, 100);
        if (level < 0 || scale <= 0) return;
        int percent = Math.round(level * 100f / scale);
        int status = intent.getIntExtra(BatteryManager.EXTRA_STATUS, -1);
        boolean charging = status == BatteryManager.BATTERY_STATUS_CHARGING
                || status == BatteryManager.BATTERY_STATUS_FULL;
        batteryText.setText((charging ? "⚡ " : "") + percent + "%");
    }

    private void toast(String message) {
        Toast.makeText(this, message, Toast.LENGTH_SHORT).show();
    }
}
