package com.codebuff.seskaydedici;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.media.MediaRecorder;
import android.net.Uri;
import android.os.Binder;
import android.os.Build;
import android.os.Environment;
import android.os.IBinder;
import android.os.ParcelFileDescriptor;
import android.os.SystemClock;
import android.provider.MediaStore;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

public class RecorderService extends Service {
    public static final String ACTION_START = "com.codebuff.seskaydedici.action.START";
    public static final String ACTION_STOP = "com.codebuff.seskaydedici.action.STOP";

    private static final String CHANNEL_ID = "recording";
    private static final int NOTIFICATION_ID = 1001;
    private static final String STORAGE_DIRECTORY = "SesKaydedici";

    public interface Listener {
        void onRecordingChanged(boolean recording);
        void onRecordingError(String message);
    }

    public class LocalBinder extends Binder {
        public RecorderService getService() {
            return RecorderService.this;
        }
    }

    private final IBinder binder = new LocalBinder();
    private MediaRecorder recorder;
    private Uri currentRecordingUri;
    private ParcelFileDescriptor currentOutput;
    private Listener listener;
    private boolean recording;
    private long startedAt;

    @Override
    public IBinder onBind(Intent intent) {
        return binder;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null) {
            return START_NOT_STICKY;
        }

        if (ACTION_STOP.equals(intent.getAction())) {
            stopRecording();
        } else if (ACTION_START.equals(intent.getAction())) {
            startRecording();
        }
        return START_NOT_STICKY;
    }

    private void startRecording() {
        if (recording) {
            return;
        }

        createNotificationChannel();
        try {
            Notification notification = buildNotification();
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                startForeground(
                        NOTIFICATION_ID,
                        notification,
                        ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
                );
            } else {
                startForeground(NOTIFICATION_ID, notification);
            }
        } catch (RuntimeException exception) {
            notifyError("Kayıt servisi başlatılamadı. Uygulamayı açık tutup tekrar dene.");
            stopSelf();
            return;
        }

        try {
            String timestamp = new SimpleDateFormat("yyyyMMdd_HHmmss_SSS", Locale.US)
                    .format(new Date());
            currentRecordingUri = createRecording(this, "Kayit_" + timestamp + ".m4a");
            currentOutput = getContentResolver().openFileDescriptor(currentRecordingUri, "w");
            if (currentOutput == null) {
                throw new IOException("Kayıt dosyası açılamadı");
            }

            recorder = new MediaRecorder();
            recorder.setAudioSource(MediaRecorder.AudioSource.MIC);
            recorder.setOutputFormat(MediaRecorder.OutputFormat.MPEG_4);
            recorder.setAudioEncoder(MediaRecorder.AudioEncoder.AAC);
            recorder.setAudioChannels(1);
            recorder.setAudioSamplingRate(44100);
            recorder.setAudioEncodingBitRate(128000);
            recorder.setOutputFile(currentOutput.getFileDescriptor());
            recorder.prepare();
            recorder.start();

            startedAt = SystemClock.elapsedRealtime();
            recording = true;
            notifyRecordingChanged();
        } catch (IOException | RuntimeException exception) {
            releaseRecorder();
            closeCurrentOutput();
            deleteCurrentRecording();
            recording = false;
            startedAt = 0L;
            stopForeground(STOP_FOREGROUND_REMOVE);
            notifyError("Kayıt başlatılamadı. Telefon depolamasını ve mikrofonu kontrol edip tekrar dene.");
            notifyRecordingChanged();
            stopSelf();
        }
    }

    public void stopRecording() {
        if (recorder == null && !recording) {
            return;
        }

        boolean stoppedCleanly = true;
        MediaRecorder activeRecorder = recorder;
        recorder = null;

        if (activeRecorder != null) {
            try {
                if (recording) {
                    activeRecorder.stop();
                }
            } catch (RuntimeException exception) {
                stoppedCleanly = false;
            }
            try {
                activeRecorder.reset();
            } catch (RuntimeException ignored) {
                // The recorder may already be in its initial state.
            }
            activeRecorder.release();
        }

        closeCurrentOutput();
        recording = false;
        startedAt = 0L;
        stopForeground(STOP_FOREGROUND_REMOVE);

        if (currentRecordingUri != null) {
            if (stoppedCleanly) {
                try {
                    publishRecording(this, currentRecordingUri);
                } catch (RuntimeException exception) {
                    stoppedCleanly = false;
                }
            }
            if (!stoppedCleanly) {
                deleteCurrentRecording();
            } else {
                currentRecordingUri = null;
            }
        }

        notifyRecordingChanged();
        if (!stoppedCleanly) {
            notifyError("Kayıt düzgün tamamlanamadığı için bozuk dosya silindi.");
        }
        stopSelf();
    }

    private void releaseRecorder() {
        if (recorder != null) {
            try {
                recorder.reset();
            } catch (RuntimeException ignored) {
                // The recorder may already be in its initial state.
            }
            recorder.release();
            recorder = null;
        }
    }

    private void closeCurrentOutput() {
        if (currentOutput != null) {
            try {
                currentOutput.close();
            } catch (IOException ignored) {
                // The recording has already been stopped.
            }
            currentOutput = null;
        }
    }

    private void deleteCurrentRecording() {
        if (currentRecordingUri != null) {
            try {
                getContentResolver().delete(currentRecordingUri, null, null);
            } catch (RuntimeException ignored) {
                // Keep the original recording error if cleanup is not possible.
            }
            currentRecordingUri = null;
        }
    }

    @Override
    public void onDestroy() {
        if (recording || recorder != null) {
            stopRecording();
        }
        listener = null;
        super.onDestroy();
    }

    public boolean isRecording() {
        return recording;
    }

    public long getElapsedMillis() {
        return recording ? SystemClock.elapsedRealtime() - startedAt : 0L;
    }

    public void setListener(Listener listener) {
        this.listener = listener;
    }

    private void notifyRecordingChanged() {
        if (listener != null) {
            listener.onRecordingChanged(recording);
        }
    }

    private void notifyError(String message) {
        if (listener != null) {
            listener.onRecordingError(message);
        }
    }

    private void createNotificationChannel() {
        NotificationManager manager = getSystemService(NotificationManager.class);
        if (manager == null) {
            return;
        }
        NotificationChannel channel = new NotificationChannel(
                CHANNEL_ID,
                getString(R.string.recording_channel),
                NotificationManager.IMPORTANCE_LOW
        );
        channel.setSound(null, null);
        channel.enableVibration(false);
        channel.setShowBadge(false);
        manager.createNotificationChannel(channel);
    }

    private Notification buildNotification() {
        Intent openIntent = new Intent(this, MainActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        PendingIntent openPendingIntent = PendingIntent.getActivity(
                this,
                1,
                openIntent,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE
        );

        Intent stopIntent = new Intent(this, RecorderService.class).setAction(ACTION_STOP);
        PendingIntent stopPendingIntent = PendingIntent.getService(
                this,
                2,
                stopIntent,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE
        );

        return new Notification.Builder(this, CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_stat_mic)
                .setContentTitle(getString(R.string.recording_notification_title))
                .setContentText(getString(R.string.recording_notification_text))
                .setContentIntent(openPendingIntent)
                .addAction(0, getString(R.string.notification_stop), stopPendingIntent)
                .setCategory(Notification.CATEGORY_SERVICE)
                .setOnlyAlertOnce(true)
                .setOngoing(true)
                .build();
    }

    static String getRelativeRecordingsPath() {
        return Environment.DIRECTORY_MUSIC + "/" + STORAGE_DIRECTORY + "/";
    }

    static File getPublicRecordingsDirectory() {
        return new File(
                Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_MUSIC),
                STORAGE_DIRECTORY
        );
    }

    private static Uri createRecording(Context context, String displayName) throws IOException {
        ContentValues values = new ContentValues();
        values.put(MediaStore.MediaColumns.DISPLAY_NAME, displayName);
        values.put(MediaStore.MediaColumns.MIME_TYPE, "audio/mp4");

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            values.put(MediaStore.MediaColumns.RELATIVE_PATH, getRelativeRecordingsPath());
            values.put(MediaStore.MediaColumns.IS_PENDING, 1);
        } else {
            File directory = getPublicRecordingsDirectory();
            if (!directory.exists() && !directory.mkdirs()) {
                throw new IOException("Kayıt klasörü oluşturulamadı");
            }
            File file = new File(directory, displayName);
            values.put(MediaStore.MediaColumns.DATA, file.getAbsolutePath());
        }

        Uri uri = context.getContentResolver().insert(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, values);
        if (uri == null) {
            throw new IOException("Kayıt dosyası oluşturulamadı");
        }
        return uri;
    }

    private static void publishRecording(Context context, Uri uri) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.IS_PENDING, 0);
            context.getContentResolver().update(uri, values, null, null);
        }
    }

    static void migrateLegacyRecordings(Context context) {
        File externalDirectory = context.getExternalFilesDir(Environment.DIRECTORY_MUSIC);
        File[] directories = externalDirectory != null
                ? new File[]{externalDirectory, context.getFilesDir()}
                : new File[]{context.getFilesDir()};
        ContentResolver resolver = context.getContentResolver();
        byte[] buffer = new byte[8192];

        for (File directory : directories) {
            File[] files = directory.listFiles(
                    (dir, name) -> name.toLowerCase(Locale.US).endsWith(".m4a")
            );
            if (files == null) {
                continue;
            }
            for (File file : files) {
                Uri destination = null;
                boolean copied = false;
                try {
                    destination = createRecording(context, file.getName());
                    try (InputStream input = new FileInputStream(file);
                         OutputStream output = resolver.openOutputStream(destination, "w")) {
                        if (output == null) {
                            throw new IOException("Hedef dosya açılamadı");
                        }
                        int count;
                        while ((count = input.read(buffer)) != -1) {
                            output.write(buffer, 0, count);
                        }
                    }
                    publishRecording(context, destination);
                    copied = true;
                    if (!file.delete()) {
                        throw new IOException("Eski dosya silinemedi");
                    }
                } catch (IOException | RuntimeException exception) {
                    if (destination != null && !copied) {
                        try {
                            resolver.delete(destination, null, null);
                        } catch (RuntimeException ignored) {
                            // Leave the original file untouched for a later retry.
                        }
                    }
                }
            }
        }
    }
}
