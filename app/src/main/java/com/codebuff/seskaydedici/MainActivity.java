package com.codebuff.seskaydedici;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.ComponentName;
import android.content.ContentUris;
import android.content.Context;
import android.content.Intent;
import android.content.ServiceConnection;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.database.Cursor;
import android.media.MediaPlayer;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.provider.MediaStore;
import android.text.format.DateFormat;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.ImageButton;
import android.widget.ListView;
import android.widget.TextView;
import android.widget.Toast;

import java.io.IOException;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Locale;

public class MainActivity extends Activity {
    private static final int PERMISSION_REQUEST = 40;
    private static final int STORAGE_PERMISSION_REQUEST = 41;

    private final List<Recording> recordings = new ArrayList<>();
    private final Handler timerHandler = new Handler(Looper.getMainLooper());

    private TextView statusText;
    private TextView timerText;
    private TextView emptyText;
    private Button recordButton;
    private RecordingAdapter adapter;
    private RecorderService recorderService;
    private boolean serviceBound;
    private boolean migrationStarted;
    private MediaPlayer mediaPlayer;
    private Uri playingUri;

    private final ServiceConnection serviceConnection = new ServiceConnection() {
        @Override
        public void onServiceConnected(ComponentName name, IBinder binder) {
            RecorderService.LocalBinder localBinder = (RecorderService.LocalBinder) binder;
            recorderService = localBinder.getService();
            recorderService.setListener(recorderListener);
            serviceBound = true;
            updateRecordingUi();
            if (!recorderService.isRecording()) {
                loadRecordings();
            }
        }

        @Override
        public void onServiceDisconnected(ComponentName name) {
            serviceBound = false;
            recorderService = null;
            updateRecordingUi();
        }
    };

    private final RecorderService.Listener recorderListener = new RecorderService.Listener() {
        @Override
        public void onRecordingChanged(boolean recording) {
            runOnUiThread(() -> {
                updateRecordingUi();
                if (!recording) {
                    loadRecordings();
                }
            });
        }

        @Override
        public void onRecordingError(String message) {
            runOnUiThread(() -> Toast.makeText(MainActivity.this, message, Toast.LENGTH_LONG).show());
        }
    };

    private final Runnable timerTick = new Runnable() {
        @Override
        public void run() {
            if (isRecording()) {
                timerText.setText(formatElapsed(recorderService.getElapsedMillis()));
            }
            timerHandler.postDelayed(this, 500L);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        setContentView(R.layout.activity_main);

        statusText = findViewById(R.id.statusText);
        timerText = findViewById(R.id.timerText);
        recordButton = findViewById(R.id.recordButton);
        ListView recordingsList = findViewById(R.id.recordingsList);
        emptyText = findViewById(R.id.emptyText);
        Button privacyPolicyButton = findViewById(R.id.privacyPolicyButton);
        View root = findViewById(R.id.root);

        int initialLeft = root.getPaddingLeft();
        int initialTop = root.getPaddingTop();
        int initialRight = root.getPaddingRight();
        int initialBottom = root.getPaddingBottom();
        root.setOnApplyWindowInsetsListener((view, insets) -> {
            view.setPadding(
                    initialLeft + insets.getSystemWindowInsetLeft(),
                    initialTop + insets.getSystemWindowInsetTop(),
                    initialRight + insets.getSystemWindowInsetRight(),
                    initialBottom + insets.getSystemWindowInsetBottom()
            );
            return insets;
        });

        adapter = new RecordingAdapter();
        recordingsList.setAdapter(adapter);
        recordingsList.setEmptyView(emptyText);
        recordingsList.setOnItemClickListener(
                (parent, view, position, id) -> togglePlayback(recordings.get(position))
        );

        recordButton.setOnClickListener(view -> {
            if (isRecording()) {
                recorderService.stopRecording();
            } else {
                requestPermissionsAndStart();
            }
        });
        privacyPolicyButton.setOnClickListener(view -> showPrivacyPolicy());

        if (!hasStoragePermission()) {
            requestPermissions(
                    new String[]{Manifest.permission.WRITE_EXTERNAL_STORAGE},
                    STORAGE_PERMISSION_REQUEST
            );
        } else {
            migrateLegacyRecordings();
        }
        loadRecordings();
        updateRecordingUi();
        timerHandler.post(timerTick);
    }

    @Override
    protected void onStart() {
        super.onStart();
        Intent serviceIntent = new Intent(this, RecorderService.class);
        bindService(serviceIntent, serviceConnection, Context.BIND_AUTO_CREATE);
    }

    @Override
    protected void onStop() {
        if (serviceBound) {
            recorderService.setListener(null);
            unbindService(serviceConnection);
            serviceBound = false;
            recorderService = null;
        }
        super.onStop();
    }

    @Override
    protected void onDestroy() {
        timerHandler.removeCallbacksAndMessages(null);
        stopPlayback();
        super.onDestroy();
    }

    private boolean hasStoragePermission() {
        return Build.VERSION.SDK_INT > Build.VERSION_CODES.P
                || checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE)
                == PackageManager.PERMISSION_GRANTED;
    }

    private void requestPermissionsAndStart() {
        List<String> permissions = new ArrayList<>();
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            permissions.add(Manifest.permission.RECORD_AUDIO);
        }
        if (!hasStoragePermission()) {
            permissions.add(Manifest.permission.WRITE_EXTERNAL_STORAGE);
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED) {
            permissions.add(Manifest.permission.POST_NOTIFICATIONS);
        }

        if (!permissions.isEmpty()) {
            requestPermissions(permissions.toArray(new String[0]), PERMISSION_REQUEST);
        } else {
            startRecordingService();
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == STORAGE_PERMISSION_REQUEST) {
            if (hasStoragePermission()) {
                migrateLegacyRecordings();
            } else {
                Toast.makeText(this, R.string.storage_permission_explanation, Toast.LENGTH_LONG).show();
            }
            loadRecordings();
            return;
        }
        if (requestCode != PERMISSION_REQUEST) {
            return;
        }

        boolean microphoneGranted = checkSelfPermission(Manifest.permission.RECORD_AUDIO)
                == PackageManager.PERMISSION_GRANTED;
        if (microphoneGranted && hasStoragePermission()) {
            migrateLegacyRecordings();
            startRecordingService();
        } else {
            statusText.setText(microphoneGranted ? "Depolama izni gerekli" : "Mikrofon izni gerekli");
            Toast.makeText(
                    this,
                    microphoneGranted ? R.string.storage_permission_explanation : R.string.microphone_permission_explanation,
                    Toast.LENGTH_LONG
            ).show();
        }
    }

    private void startRecordingService() {
        stopPlayback();
        statusText.setText("Kayıt başlatılıyor…");
        Intent intent = new Intent(this, RecorderService.class).setAction(RecorderService.ACTION_START);
        try {
            startForegroundService(intent);
        } catch (RuntimeException exception) {
            updateRecordingUi();
            Toast.makeText(this, "Kayıt servisi başlatılamadı. Lütfen tekrar dene.", Toast.LENGTH_LONG).show();
        }
    }

    private boolean isRecording() {
        return serviceBound && recorderService != null && recorderService.isRecording();
    }

    private void updateRecordingUi() {
        boolean recording = isRecording();
        recordButton.setText(recording ? R.string.stop_recording : R.string.start_recording);
        recordButton.setBackgroundTintList(ColorStateList.valueOf(getColor(
                recording ? R.color.accent_dark : R.color.accent
        )));
        timerText.setTextColor(getColor(recording ? R.color.accent : R.color.primary_text));

        if (recording) {
            statusText.setText("Kayıt sürüyor");
            timerText.setText(formatElapsed(recorderService.getElapsedMillis()));
        } else {
            timerText.setText(R.string.initial_time);
            statusText.setText(playingUri != null ? "Kayıt dinleniyor" : getString(R.string.ready));
        }
    }

    private void migrateLegacyRecordings() {
        if (migrationStarted || !hasStoragePermission()) {
            return;
        }
        migrationStarted = true;
        Context applicationContext = getApplicationContext();
        new Thread(() -> {
            RecorderService.migrateLegacyRecordings(applicationContext);
            runOnUiThread(() -> {
                if (!isDestroyed()) {
                    loadRecordings();
                }
            });
        }).start();
    }

    private void loadRecordings() {
        recordings.clear();
        if (!hasStoragePermission()) {
            emptyText.setText(R.string.storage_permission_needed);
            adapter.notifyDataSetChanged();
            return;
        }
        emptyText.setText(R.string.empty_recordings);

        String[] projection = {
                MediaStore.MediaColumns._ID,
                MediaStore.MediaColumns.DISPLAY_NAME,
                MediaStore.MediaColumns.SIZE,
                MediaStore.MediaColumns.DATE_MODIFIED
        };
        String selection;
        String[] selectionArgs;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            selection = MediaStore.MediaColumns.RELATIVE_PATH + "=?";
            selectionArgs = new String[]{RecorderService.getRelativeRecordingsPath()};
        } else {
            selection = MediaStore.MediaColumns.DATA + " LIKE ?";
            selectionArgs = new String[]{
                    RecorderService.getPublicRecordingsDirectory().getAbsolutePath() + "/%"
            };
        }

        try (Cursor cursor = getContentResolver().query(
                MediaStore.Audio.Media.EXTERNAL_CONTENT_URI,
                projection,
                selection,
                selectionArgs,
                MediaStore.MediaColumns.DATE_MODIFIED + " DESC"
        )) {
            if (cursor != null) {
                int idColumn = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns._ID);
                int nameColumn = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DISPLAY_NAME);
                int sizeColumn = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.SIZE);
                int modifiedColumn = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DATE_MODIFIED);
                while (cursor.moveToNext()) {
                    Uri uri = ContentUris.withAppendedId(
                            MediaStore.Audio.Media.EXTERNAL_CONTENT_URI,
                            cursor.getLong(idColumn)
                    );
                    recordings.add(new Recording(
                            uri,
                            cursor.getString(nameColumn),
                            cursor.getLong(sizeColumn),
                            cursor.getLong(modifiedColumn) * 1000L
                    ));
                }
            }
        } catch (RuntimeException exception) {
            recordings.clear();
        }

        if (playingUri != null) {
            boolean stillExists = false;
            for (Recording recording : recordings) {
                if (recording.uri.equals(playingUri)) {
                    stillExists = true;
                    break;
                }
            }
            if (!stillExists) {
                stopPlayback();
            }
        }
        adapter.notifyDataSetChanged();
    }

    private void togglePlayback(Recording recording) {
        if (isRecording()) {
            Toast.makeText(this, "Önce ses kaydını durdur.", Toast.LENGTH_SHORT).show();
            return;
        }
        if (recording.uri.equals(playingUri)) {
            stopPlayback();
            return;
        }

        stopPlayback();
        MediaPlayer player = new MediaPlayer();
        try {
            player.setDataSource(this, recording.uri);
            player.setOnCompletionListener(completedPlayer -> {
                if (mediaPlayer == completedPlayer) {
                    stopPlayback();
                }
            });
            player.setOnErrorListener((errorPlayer, what, extra) -> {
                if (mediaPlayer == errorPlayer) {
                    Toast.makeText(this, "Bu kayıt çalınamadı.", Toast.LENGTH_SHORT).show();
                    stopPlayback();
                }
                return true;
            });
            player.prepare();
            mediaPlayer = player;
            playingUri = recording.uri;
            player.start();
            statusText.setText("Kayıt dinleniyor");
            adapter.notifyDataSetChanged();
        } catch (IOException | RuntimeException exception) {
            player.release();
            mediaPlayer = null;
            playingUri = null;
            updateRecordingUi();
            Toast.makeText(this, "Bu kayıt açılamadı.", Toast.LENGTH_SHORT).show();
        }
    }

    private void stopPlayback() {
        if (mediaPlayer != null) {
            mediaPlayer.setOnCompletionListener(null);
            mediaPlayer.setOnErrorListener(null);
            mediaPlayer.release();
            mediaPlayer = null;
        }
        boolean wasPlaying = playingUri != null;
        playingUri = null;
        if (adapter != null && wasPlaying) {
            adapter.notifyDataSetChanged();
        }
        if (statusText != null) {
            statusText.setText(isRecording() ? "Kayıt sürüyor" : getString(R.string.ready));
        }
    }

    private void confirmDelete(Recording recording) {
        new AlertDialog.Builder(this)
                .setTitle("Kayıt silinsin mi?")
                .setMessage("Bu kayıt telefon depolamasından kalıcı olarak silinecek.")
                .setNegativeButton("Vazgeç", null)
                .setPositiveButton("Sil", (dialog, which) -> {
                    if (recording.uri.equals(playingUri)) {
                        stopPlayback();
                    }
                    try {
                        if (getContentResolver().delete(recording.uri, null, null) > 0) {
                            loadRecordings();
                        } else {
                            Toast.makeText(this, "Kayıt silinemedi.", Toast.LENGTH_SHORT).show();
                        }
                    } catch (RuntimeException exception) {
                        Toast.makeText(this, "Kayıt silinemedi.", Toast.LENGTH_SHORT).show();
                    }
                })
                .show();
    }

    private void showPrivacyPolicy() {
        new AlertDialog.Builder(this)
                .setTitle(R.string.privacy_policy_title)
                .setMessage(R.string.privacy_policy_text)
                .setPositiveButton(R.string.close, null)
                .show();
    }

    private static String formatElapsed(long elapsedMillis) {
        long totalSeconds = Math.max(0L, elapsedMillis / 1000L);
        long hours = totalSeconds / 3600L;
        long minutes = (totalSeconds % 3600L) / 60L;
        long seconds = totalSeconds % 60L;
        if (hours > 0L) {
            return String.format(Locale.getDefault(), "%d:%02d:%02d", hours, minutes, seconds);
        }
        return String.format(Locale.getDefault(), "%02d:%02d", minutes, seconds);
    }

    private String formatFileSize(long bytes) {
        if (bytes >= 1024L * 1024L) {
            return String.format(Locale.getDefault(), "%.1f MB", bytes / (1024.0 * 1024.0));
        }
        return String.format(Locale.getDefault(), "%.0f KB", Math.max(1.0, bytes / 1024.0));
    }

    private static class Recording {
        final Uri uri;
        final String name;
        final long size;
        final long modifiedAt;

        Recording(Uri uri, String name, long size, long modifiedAt) {
            this.uri = uri;
            this.name = name;
            this.size = size;
            this.modifiedAt = modifiedAt;
        }
    }

    private class RecordingAdapter extends BaseAdapter {
        @Override
        public int getCount() {
            return recordings.size();
        }

        @Override
        public Recording getItem(int position) {
            return recordings.get(position);
        }

        @Override
        public long getItemId(int position) {
            return getItem(position).uri.hashCode();
        }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            ViewHolder holder;
            if (convertView == null) {
                convertView = LayoutInflater.from(MainActivity.this)
                        .inflate(R.layout.item_recording, parent, false);
                holder = new ViewHolder();
                holder.name = convertView.findViewById(R.id.recordingName);
                holder.details = convertView.findViewById(R.id.recordingDetails);
                holder.play = convertView.findViewById(R.id.playButton);
                holder.delete = convertView.findViewById(R.id.deleteButton);
                convertView.setTag(holder);
            } else {
                holder = (ViewHolder) convertView.getTag();
            }

            Recording recording = getItem(position);
            String filename = recording.name == null ? "Kayıt" : recording.name;
            holder.name.setText(filename.endsWith(".m4a")
                    ? filename.substring(0, filename.length() - 4)
                    : filename);

            Date modified = new Date(recording.modifiedAt);
            String date = DateFormat.getMediumDateFormat(MainActivity.this).format(modified);
            String time = DateFormat.getTimeFormat(MainActivity.this).format(modified);
            holder.details.setText(date + " " + time + " • " + formatFileSize(recording.size));
            holder.play.setText(recording.uri.equals(playingUri)
                    ? R.string.stop_playback
                    : R.string.listen);
            holder.play.setOnClickListener(view -> togglePlayback(recording));
            holder.delete.setOnClickListener(view -> confirmDelete(recording));
            return convertView;
        }
    }

    private static class ViewHolder {
        TextView name;
        TextView details;
        Button play;
        ImageButton delete;
    }
}
