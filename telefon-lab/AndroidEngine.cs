using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;

namespace TelefonLab;

public sealed class AndroidEngine
{
    private const string AvdName = "TelefonLab";
    private const string CommandToolsUrl =
        "https://dl.google.com/android/repository/commandlinetools-win-11076708_latest.zip";
    private const string JdkUrl =
        "https://aka.ms/download-jdk/microsoft-jdk-17-windows-x64.zip";

    private readonly Action<string> _log;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromHours(3) };
    private Process? _emulatorProcess;
    private string? _serial;
    private string? _installedImage;
    private string _emulatorError = "";
    private readonly object _emulatorErrorLock = new();

    public AndroidEngine(Action<string> log)
    {
        _log = log;
        Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TelefonLab");
        Sdk = Path.Combine(Root, "android-sdk");
        JavaHome = Path.Combine(Root, "jdk-17");
        AvdHome = Path.Combine(Root, "avd");
        Downloads = Path.Combine(Root, "downloads");

        var config = ReadConfig();
        if (config.TryGetValue("image", out var image) && !string.IsNullOrWhiteSpace(image))
            _installedImage = image;
        if (config.TryGetValue("version", out var version) &&
            Versions.FirstOrDefault(v => v.ApiPrefix.Equals(version, StringComparison.OrdinalIgnoreCase)) is { } saved)
            SelectedVersion = saved;
    }

    public sealed record AndroidVersion(string Label, string ApiPrefix);

    public static IReadOnlyList<AndroidVersion> Versions { get; } =
    [
        new("Android 13 (API 33)", "android-33"),
        new("Android 14 (API 34)", "android-34"),
        new("Android 15 (API 35)", "android-35"),
        new("Android 16 (API 36)", "android-36"),
        new("Android 17 (API 37)", "android-37")
    ];

    public AndroidVersion SelectedVersion { get; private set; } = Versions[0];

    public void SelectVersion(AndroidVersion version)
    {
        SelectedVersion = version;
        var config = ReadConfig();
        config["version"] = version.ApiPrefix;
        WriteConfig(config);
    }

    public string Root { get; }
    public string Sdk { get; }
    public string JavaHome { get; }
    public string AvdHome { get; }
    public string Downloads { get; }
    public string SecurityRoot => Path.Combine(Root, "security");
    public string BlocklistPath => Path.Combine(SecurityRoot, "blocklist.txt");

    private string Adb => Path.Combine(Sdk, "platform-tools", "adb.exe");
    private string Emulator => Path.Combine(Sdk, "emulator", "emulator.exe");
    private string SdkManager => Path.Combine(Sdk, "cmdline-tools", "latest", "bin", "sdkmanager.bat");
    private string AvdManager => Path.Combine(Sdk, "cmdline-tools", "latest", "bin", "avdmanager.bat");
    private string AvdConfig => Path.Combine(AvdHome, AvdName + ".avd", "config.ini");
    private string ConfigPath => Path.Combine(Root, "telefonlab.ini");
    private static string HostAbi =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64-v8a" : "x86_64";
    private string ImageDirectory => _installedImage != null
        ? Path.Combine(Sdk, _installedImage.Replace(';', Path.DirectorySeparatorChar))
        : Path.Combine(Sdk, "system-images", SelectedVersion.ApiPrefix, "google_apis_playstore", HostAbi);

    public bool IsReady =>
        File.Exists(Adb) &&
        File.Exists(Emulator) &&
        File.Exists(AvdConfig) &&
        ImageDirectoryLooksInstalled(ImageDirectory) &&
        (_installedImage == null || ImageMatches(_installedImage, SelectedVersion));

    public async Task SetupAsync()
    {
        EnsureWindows();
        EnsureFolders();
        WarnAboutDiskSpace();

        _log("Kurulum klasörü: " + Root);
        if (!File.Exists(Path.Combine(JavaHome, "bin", "java.exe")))
            await InstallJavaAsync();
        else
            _log("JDK 17 zaten kurulu.");

        if (!File.Exists(SdkManager))
            await InstallCommandLineToolsAsync();
        else
            _log("Android komut satırı araçları zaten kurulu.");

        _log("Android SDK lisansları kabul ediliyor…");
        await RunAsync(SdkManager, ["--sdk_root=" + Sdk, "--licenses"],
            env: BuildEnvironment(), input: Repeat("y", 200), timeout: TimeSpan.FromMinutes(10));

        var previousImage = _installedImage ?? ReadAvdImage();
        var image = await InstallSystemImageAsync();
        _log("Sistem imajı hazır: " + image);

        if (File.Exists(AvdConfig) && previousImage != null &&
            !previousImage.Equals(image, StringComparison.OrdinalIgnoreCase))
        {
            _log("Android sürümü değişti; sanal telefon yeniden oluşturuluyor.");
            _log("UYARI: Emülatör içindeki uygulamalar ve veriler silinecek.");
            DeleteAvd();
        }

        if (!File.Exists(AvdConfig))
            await CreateAvdAsync(image);
        else
            _log("TelefonLab sanal cihazı zaten mevcut; mevcut veriler korunuyor.");

        _installedImage = image;
        var config = ReadConfig();
        config["image"] = image;
        config["version"] = SelectedVersion.ApiPrefix;
        WriteConfig(config);

        ApplyPerformanceSettings();
        _log("Kurulum tamamlandı. Telefonu Başlat düğmesine basabilirsiniz.");
    }

    public async Task StartPhoneAsync()
    {
        EnsureWindows();
        if (!IsReady)
            throw new InvalidOperationException("Telefon kurulu değil. Önce 'Telefonu Kur' düğmesine basın.");

        var existing = await FindPhoneSerialAsync();
        if (existing != null)
        {
            _serial = existing;
            _log("Telefon zaten çalışıyor. Açılışın tamamlanması bekleniyor…");
        }
        else
        {
            await LogAccelerationAsync();
            EnsureFreeSpaceForEmulator();
            _log($"{SelectedVersion.Label} sanal telefonu başlatılıyor. İlk açılış birkaç dakika sürebilir…");
            if (!await LaunchEmulatorWithFallbackAsync())
                throw new InvalidOperationException(BuildEmulatorFailureMessage());
        }

        try
        {
            _serial = await WaitForBootAsync(TimeSpan.FromMinutes(15));
        }
        catch (TimeoutException)
        {
            _log("Telefon zamanında açılmadı; kayıtlı açılış görüntüsü kullanılmadan soğuk açılış denenecek…");
            KillEmulatorProcess();
            if (!await LaunchEmulatorWithFallbackAsync(coldBoot: true))
                throw new InvalidOperationException(BuildEmulatorFailureMessage());
            _serial = await WaitForBootAsync(TimeSpan.FromMinutes(15));
        }

        _log("Telefon hazır. Cihaz: " + _serial);
        _log("APK kurabilir, ADB Shell komutları çalıştırabilir veya ekran görüntüsü alabilirsiniz.");
    }

    private async Task<bool> LaunchEmulatorWithFallbackAsync(bool coldBoot = false)
    {
        var common = new List<string>
        {
            "-avd", AvdName,
            "-no-boot-anim",
            "-no-audio",
            "-accel", "auto"
        };
        if (coldBoot) common.Add("-no-snapshot-load");

        string[][] attempts =
        [
            [.. common, "-gpu", "auto"],
            [.. common, "-gpu", "swiftshader_indirect"]
        ];

        foreach (var arguments in attempts)
        {
            _emulatorError = "";
            _log("Emülatör başlatılıyor: emulator " + string.Join(' ', arguments));
            var process = new Process
            {
                StartInfo = CreateProcessInfo(Emulator, arguments, BuildEnvironment()),
                EnableRaisingEvents = true
            };
            if (!process.Start())
            {
                _log("Emülatör süreci başlatılamadı.");
                continue;
            }

            _emulatorProcess = process;
            _ = PumpOutputAsync(process.StandardOutput);
            _ = PumpOutputAsync(process.StandardError);

            if (!await WaitForExitWithinAsync(process, TimeSpan.FromSeconds(35)))
                return true;

            _log($"Emülatör açılamadı (çıkış kodu {process.ExitCode}).");
            LogEmulatorErrorTail();
            _emulatorProcess = null;
            process.Dispose();
        }
        return false;
    }

    private void LogEmulatorErrorTail()
    {
        string detail;
        lock (_emulatorErrorLock) detail = _emulatorError;
        if (string.IsNullOrWhiteSpace(detail)) return;
        foreach (var line in detail.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                     .TakeLast(15)) _log("Emülatör: " + line.Trim());
    }

    private string BuildEmulatorFailureMessage()
    {
        var details = "";
        var diskProblem = false;
        lock (_emulatorErrorLock)
        {
            if (!string.IsNullOrWhiteSpace(_emulatorError))
            {
                details = "\n\nEmülatör çıktısı:\n" + Tail(_emulatorError);
                diskProblem = _emulatorError.Contains("Not enough space", StringComparison.OrdinalIgnoreCase) ||
                              _emulatorError.Contains("no space left", StringComparison.OrdinalIgnoreCase);
            }
        }

        if (diskProblem)
            return "Android emülatörü açılamadı: disk alanı yetersiz (sanal telefon diski oluşturulamadı)." + details +
                   "\n\nÇözümler:\n" +
                   "• C: sürücüsünde en az ~5 GB boş yer aç (Ayarlar > Sistem > Depolama > Geçici dosyalar; %TEMP% ve İndirilenler).\n" +
                   "• Başka sürücüye taşımak için: %LOCALAPPDATA%\\TelefonLab klasörünü (ör. D:\\TelefonLab) taşı, sonra yönetici komut isteminde: mklink /J \"%LOCALAPPDATA%\\TelefonLab\" D:\\TelefonLab\n" +
                   "• Eski sanal telefonu silmek için 'Kurulumu Onar' düğmesini kullan (sanal telefondaki veriler silinir).\n" +
                   "• Yer açtıktan sonra 'Telefonu Başlat' düğmesine tekrar bas.";

        return "Android emülatörü açılamadı." + details +
               "\n\nOlası nedenler ve çözümler:\n" +
               "• Sanallaştırma kapalı: 'Hızlandırmayı Aç' düğmesine bas, PC'yi yeniden başlat (BIOS'ta VT-x/AMD-V açık olmalı).\n" +
               "• Ekran kartı sürücüsü: emülatör yazılım render ile yeniden denendi; sürücüyü güncellemek de yardımcı olur.\n" +
               "• Bozuk sanal telefon: 'Kurulumu Onar' düğmesi cihazı yeniden oluşturur (sanal telefondaki veriler silinir).\n" +
               "• Ayrıntı için 'Tanıla' düğmesine bas ve günlüğü paylaş.";
    }

    private static async Task<bool> WaitForExitWithinAsync(Process process, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void KillEmulatorProcess()
    {
        var process = _emulatorProcess;
        if (process == null) return;
        TryKill(process);
        try { process.Dispose(); } catch { }
        _emulatorProcess = null;
    }

    private async Task LogAccelerationAsync()
    {
        if (!File.Exists(Emulator)) return;
        var text = await ReadToolAsync(Emulator, ["-accel-check"], TimeSpan.FromSeconds(45));
        var first = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (!string.IsNullOrEmpty(first)) _log("Hızlandırma denetimi: " + first);
        if (text.Contains("not installed", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("not enabled", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("başarısız", StringComparison.OrdinalIgnoreCase))
            _log("UYARI: Donanım hızlandırma etkin görünmüyor. 'Hızlandırmayı Aç' düğmesini kullanıp PC'yi yeniden başlatın.");
    }

    private async Task<string> ReadToolAsync(string fileName, string[] arguments, TimeSpan timeout)
    {
        try
        {
            var result = await RunAsync(fileName, arguments, BuildEnvironment(),
                timeout: timeout, logOutput: false);
            return (result.StandardOutput + "\n" + result.StandardError).Trim();
        }
        catch (Exception ex)
        {
            return ex.Message.Trim();
        }
    }

    public async Task DiagnoseAsync()
    {
        EnsureWindows();
        _log("— Tanılama —");
        _log("Windows: " + Environment.OSVersion.VersionString + " · " + RuntimeInformation.OSArchitecture);
        _log("İşlemci çekirdeği: " + Environment.ProcessorCount + " · Bellek: " +
             GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024 / 1024 + " GB");
        _log("Kurulum klasörü: " + Root);
        _log("ADB: " + (File.Exists(Adb) ? "var" : "YOK") +
             " · Emülatör: " + (File.Exists(Emulator) ? "var" : "YOK") +
             " · SDK araçları: " + (File.Exists(SdkManager) ? "var" : "YOK"));
        _log("Seçili sürüm: " + SelectedVersion.Label);
        _log("Sistem imajı kaydı: " + (_installedImage ?? "(kayıt yok)"));
        _log("İmaj klasörü: " + ImageDirectory + " → " +
             (ImageDirectoryLooksInstalled(ImageDirectory) ? "kurulu" : "EKSİK"));
        _log("Sanal cihaz: " + (File.Exists(AvdConfig) ? "var" : "YOK") + " (" + AvdConfig + ")");
        if (File.Exists(AvdConfig))
        {
            foreach (var line in File.ReadAllLines(AvdConfig))
                if (line.StartsWith("image.sysdir", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("hw.cpu", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("hw.ram", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("hw.gpu", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("playstore", StringComparison.OrdinalIgnoreCase))
                    _log("  " + line);
            var snapshotDirectory = Path.Combine(AvdHome, AvdName + ".avd", "snapshots");
            _log("  Kayıtlı açılış görüntüsü: " + (Directory.Exists(snapshotDirectory) ? "var" : "yok"));
        }
        if (File.Exists(Emulator))
        {
            var version = await ReadToolAsync(Emulator, ["-version"], TimeSpan.FromSeconds(45));
            foreach (var line in version.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(4))
                _log("  " + line.Trim());
            var accel = await ReadToolAsync(Emulator, ["-accel-check"], TimeSpan.FromSeconds(45));
            foreach (var line in accel.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(6))
                _log("  " + line.Trim());
            var avds = await ReadToolAsync(Emulator, ["-list-avds"], TimeSpan.FromSeconds(45));
            _log("  Tanımlı sanal cihazlar: " +
                 string.Join(", ", avds.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim())));
        }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Root)!);
            _log("Boş disk alanı: " + drive.AvailableFreeSpace / 1024 / 1024 / 1024 + " GB");
        }
        catch
        {
        }
        _log("Çalışan sanal telefon: " + (await FindPhoneSerialAsync() ?? "yok"));
        _log("— Tanılama bitti. Bu günlüğü paylaşırsan sorunu netleştirebilirim. —");
    }

    public async Task StopPhoneAsync()
    {
        EnsureWindows();
        var serial = await FindPhoneSerialAsync();
        if (serial == null)
        {
            _serial = null;
            _log("Telefon zaten kapalı.");
            return;
        }

        _log("Telefon kapatılıyor…");
        try
        {
            await RunAsync(Adb, ["-s", serial, "emu", "kill"], env: BuildEnvironment(),
                timeout: TimeSpan.FromSeconds(30));
        }
        catch (Exception ex)
        {
            _log("Kapatma komutu: " + ex.Message);
        }

        if (_emulatorProcess != null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await _emulatorProcess.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                _log("Emülatör kapanışı henüz tamamlanmadı; arka planda kapanıyor olabilir.");
            }
            finally
            {
                _emulatorProcess.Dispose();
                _emulatorProcess = null;
            }
        }

        _serial = null;
        _log("Telefon kapatıldı.");
    }

    public async Task InstallApkAsync(string path)
    {
        EnsureWindows();
        var apk = Path.GetFullPath(path);
        if (!File.Exists(apk))
            throw new FileNotFoundException("APK dosyası bulunamadı.", apk);
        if (!apk.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Seçilen dosya bir .apk dosyası değil.");

        var serial = await RequireRunningPhoneAsync();
        _log("APK kuruluyor: " + Path.GetFileName(apk));
        var result = await RunAsync(Adb, ["-s", serial, "install", "-r", "-t", apk],
            env: BuildEnvironment(), timeout: TimeSpan.FromMinutes(15));
        if (!result.Combined.Contains("Success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("APK kurulumu başarısız.\n" + result.Combined);
        _log("APK başarıyla kuruldu.");
    }

    public async Task InstallTelefonLabOsAsync()
    {
        EnsureWindows();
        var serial = await RequireRunningPhoneAsync();
        var apk = ExtractBundledApk();
        _log("TelefonLab OS kuruluyor…");

        var install = await RunSoftAsync(serial, ["install", "-r", "-d", apk], TimeSpan.FromMinutes(5));
        if (!LooksLikeSuccess(install))
        {
            _log("İlk kurulum başarısız: " + FirstLine(install));
            _log("Eski TelefonLab OS sürümü kaldırılıp yeniden kuruluyor…");
            var uninstall = await RunSoftAsync(serial, ["uninstall", "com.telefonlab.os"], TimeSpan.FromMinutes(2));
            _log("Kaldırma sonucu: " + FirstLine(uninstall));
            install = await RunSoftAsync(serial, ["install", "-r", apk], TimeSpan.FromMinutes(5));
        }

        if (!LooksLikeSuccess(install))
            throw new InvalidOperationException("TelefonLab OS kurulamadı.\n" + Tail(install));
        _log("TelefonLab OS paketi kuruldu.");

        var packageInfo = await RunSoftAsync(serial,
            ["shell", "dumpsys", "package", "com.telefonlab.os"], TimeSpan.FromMinutes(1));
        if (packageInfo.Contains("Unable to find package", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Kurulum başarılı görünüyor ama paket telefonda bulunamadı.");
        var version = packageInfo.Split('\n').Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("versionName=", StringComparison.OrdinalIgnoreCase));
        if (version != null) _log("Kurulu sürüm: " + version);

        await EnsureOsHomeActivityAsync(serial);
        await LaunchOsAsync(serial);
    }

    public async Task OpenTelefonLabOsAsync()
    {
        EnsureWindows();
        var serial = await RequireRunningPhoneAsync();
        await LaunchOsAsync(serial);
    }

    private async Task EnsureOsHomeActivityAsync(string serial)
    {
        var role = await RunSoftAsync(serial,
            ["shell", "cmd", "role", "add-role-holder", "--user", "0", "android.app.role.HOME",
                "com.telefonlab.os"], TimeSpan.FromMinutes(1));
        if (role.Length > 0) _log("Ana ekran rolü: " + FirstLine(role));

        var assigned = false;
        foreach (var component in new[]
                 {
                     "com.telefonlab.os/.MainActivity",
                     "com.telefonlab.os/com.telefonlab.os.MainActivity"
                 })
        {
            var set = await RunSoftAsync(serial,
                ["shell", "cmd", "package", "set-home-activity", component], TimeSpan.FromMinutes(1));
            if (set.Contains("Success", StringComparison.OrdinalIgnoreCase))
            {
                assigned = true;
                break;
            }
            _log("Ana ekran atanamadı (" + component + "): " + FirstLine(set));
        }

        var resolved = await RunSoftAsync(serial,
            ["shell", "cmd", "package", "resolve-activity", "--brief", "-a", "android.intent.action.MAIN",
                "-c", "android.intent.category.HOME"], TimeSpan.FromMinutes(1));
        if (resolved.Contains("com.telefonlab.os", StringComparison.OrdinalIgnoreCase))
            _log("TelefonLab OS varsayılan ana ekran.");
        else if (assigned)
            _log("Ana ekran atandı; telefon ilk açılışta seçim sorabilir.");
        else
            _log("Varsayılan ana ekran otomatik ayarlanamadı. TelefonLab OS yine de açılacak; " +
                 "kalıcı ana ekran için Ayarlar > Uygulamalar > Varsayılan uygulamalar bölümünü kullan.");
    }

    private async Task LaunchOsAsync(string serial)
    {
        _log("TelefonLab OS başlatılıyor…");
        var start = await RunSoftAsync(serial,
            ["shell", "am", "start", "-W", "-n", "com.telefonlab.os/.MainActivity"],
            TimeSpan.FromMinutes(2));
        if (!start.Contains("Status: ok", StringComparison.OrdinalIgnoreCase))
            _log("Başlatma çıktısı: " + FirstLine(start));

        for (var attempt = 0; attempt < 15; attempt++)
        {
            var pid = (await RunSoftAsync(serial, ["shell", "pidof", "com.telefonlab.os"],
                TimeSpan.FromSeconds(20))).Trim();
            if (pid.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(part => part.All(char.IsDigit)))
            {
                _log("TelefonLab OS açıldı ve çalışıyor (PID " + pid + ").");
                await ReportForegroundAsync(serial);
                _log("Klasik ana ekrana dönmek için Ayarlar > Uygulamalar > Varsayılan uygulamalar bölümünü kullan.");
                return;
            }
            await Task.Delay(1000);
        }

        var crash = FilterCrashLog(await RunSoftAsync(serial,
            ["shell", "logcat", "-d", "-b", "crash", "-t", "300"], TimeSpan.FromMinutes(1)));
        if (crash.Length > 0)
        {
            _log("TelefonLab OS açılışta çöktü. Telefondan alınan hata kaydı:");
            foreach (var line in crash.Split('\n')) _log("  " + line.TrimEnd());
        }
        else
        {
            _log("TelefonLab OS başlatılamadı; çökme kaydı bulunamadı.");
            _log("Logcat özeti: " + FirstLine(await RunSoftAsync(serial,
                ["shell", "logcat", "-d", "-t", "120", "*:E"], TimeSpan.FromMinutes(1))));
        }

        throw new InvalidOperationException(crash.Length > 0
            ? "TelefonLab OS açılışta çöktü. Hata kaydı yukarıdaki günlükte."
            : "TelefonLab OS açılmadı. Ayarlar > Uygulamalar > Varsayılan uygulamalar bölümünden " +
              "TelefonLab OS'u ana ekran olarak seçip yeniden dene.");
    }

    private async Task ReportForegroundAsync(string serial)
    {
        var activities = await RunSoftAsync(serial,
            ["shell", "dumpsys", "activity", "activities"], TimeSpan.FromMinutes(1));
        var resumed = activities.Split('\n').Select(line => line.Trim()).FirstOrDefault(line =>
            line.Contains("mResumedActivity", StringComparison.Ordinal) ||
            line.Contains("topResumedActivity", StringComparison.Ordinal));
        if (resumed != null) _log("Ön plandaki ekran: " + resumed);
    }

    private static string FilterCrashLog(string log)
    {
        if (string.IsNullOrWhiteSpace(log)) return "";
        var lines = log.Split('\n');
        var start = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("com.telefonlab.os", StringComparison.OrdinalIgnoreCase)) continue;
            if (lines[i].Contains("FATAL", StringComparison.OrdinalIgnoreCase)) { start = i; break; }
            if (start < 0) start = i;
        }
        if (start < 0) return "";
        var builder = new StringBuilder();
        for (var i = start; i < lines.Length && i < start + 30; i++) builder.AppendLine(lines[i]);
        return builder.ToString().Trim();
    }

    private async Task<string> RunSoftAsync(string serial, string[] arguments, TimeSpan timeout)
    {
        var full = new string[arguments.Length + 2];
        full[0] = "-s";
        full[1] = serial;
        arguments.CopyTo(full, 2);
        try
        {
            var result = await RunAsync(Adb, full, env: BuildEnvironment(), timeout: timeout, logOutput: false);
            return result.Combined.Trim();
        }
        catch (Exception error)
        {
            return error.Message.Trim();
        }
    }

    private static bool LooksLikeSuccess(string output) =>
        output.Contains("Success", StringComparison.OrdinalIgnoreCase) &&
        !output.Contains("Failure", StringComparison.OrdinalIgnoreCase);

    private string ExtractBundledApk()
    {
        Directory.CreateDirectory(Root);
        var target = Path.Combine(Root, "TelefonLabOS.apk");
        using var stream = typeof(AndroidEngine).Assembly.GetManifestResourceStream("TelefonLabOS.apk")
            ?? throw new InvalidOperationException("TelefonLab OS paketi EXE içinde bulunamadı.");
        using var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.CopyTo(file);
        return target;
    }

    /// <summary>Sanal telefonun ağını kapatır/açar (uçuş modu + wifi + mobil veri).</summary>
    public async Task<bool> SetGuestNetworkLockedAsync(bool locked)
    {
        EnsureWindows();
        var serial = await RequireRunningPhoneAsync();
        var mode = locked ? "enable" : "disable";
        await RunSoftAsync(serial, ["shell", "cmd", "connectivity", "airplane-mode", mode], TimeSpan.FromSeconds(40));
        await RunSoftAsync(serial, ["shell", "settings", "put", "global", "airplane_mode_on", locked ? "1" : "0"],
            TimeSpan.FromSeconds(20));
        await RunSoftAsync(serial, ["shell", "svc", "wifi", locked ? "disable" : "enable"], TimeSpan.FromSeconds(20));
        await RunSoftAsync(serial, ["shell", "svc", "data", locked ? "disable" : "enable"], TimeSpan.FromSeconds(20));

        var state = (await RunSoftAsync(serial, ["shell", "settings", "get", "global", "airplane_mode_on"],
            TimeSpan.FromSeconds(20))).Trim();
        var active = state.Contains('1');
        _log(active == locked
            ? (locked ? "Ağ kilidi AÇIK: sanal telefon çevrimdışı, uygulamalar internete/LAN'a çıkamaz."
                      : "Ağ kilidi KAPALI: sanal telefonun ağ erişimi geri açıldı.")
            : "Ağ kilidi durumu doğrulanamadı (uçuş modu ayarı okunamadı).");
        return active == locked;
    }

    public async Task<bool?> IsGuestNetworkLockedAsync()
    {
        try
        {
            var serial = await RequireRunningPhoneAsync();
            var state = await RunSoftAsync(serial, ["shell", "settings", "get", "global", "airplane_mode_on"],
                TimeSpan.FromSeconds(20));
            if (state.Contains('1')) return true;
            if (state.Contains('0')) return false;
            return null;
        }
        catch
        {
            return null;
        }
    }

    public async Task ListPackagesAsync()
    {
        EnsureWindows();
        var serial = await RequireRunningPhoneAsync();
        var result = await RunAsync(Adb, ["-s", serial, "shell", "pm list packages -3"],
            env: BuildEnvironment(), timeout: TimeSpan.FromMinutes(2), logOutput: false);
        var packages = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        if (packages.Count == 0)
        {
            _log("Kurulu kullanıcı uygulaması bulunamadı.");
            return;
        }
        _log($"Kurulu kullanıcı uygulamaları ({packages.Count}):");
        foreach (var package in packages) _log("  " + package);
    }

    public async Task ShowDeviceInfoAsync()
    {
        EnsureWindows();
        var serial = await RequireRunningPhoneAsync();
        var result = await RunAsync(Adb, ["-s", serial, "shell", "getprop"],
            env: BuildEnvironment(), timeout: TimeSpan.FromMinutes(1), logOutput: false);
        var props = ParseProperties(result.StandardOutput);
        _log("Cihaz bilgisi:");
        _log("  ADB cihazı: " + serial);
        _log("  Üretici: " + Prop(props, "ro.product.manufacturer"));
        _log("  Model: " + Prop(props, "ro.product.model"));
        _log("  Android: " + Prop(props, "ro.build.version.release"));
        _log("  API seviyesi: " + Prop(props, "ro.build.version.sdk"));
        _log("  İşlemci mimarisi: " + Prop(props, "ro.product.cpu.abi"));
        _log("  Emülatör: " + (Prop(props, "ro.kernel.qemu") == "1" ? "Evet" : "Bilinmiyor"));
        _log("  Sanal AVD: " + Prop(props, "ro.kernel.qemu.avd_name"));
    }

    public async Task SaveScreenshotAsync(string path)
    {
        EnsureWindows();
        var serial = await RequireRunningPhoneAsync();
        var destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        _log("Ekran görüntüsü alınıyor…");
        var bytes = await RunBinaryAsync(Adb, ["-s", serial, "exec-out", "screencap", "-p"],
            BuildEnvironment(), TimeSpan.FromMinutes(2));
        if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != 0x50 ||
            bytes[2] != 0x4E || bytes[3] != 0x47)
            throw new InvalidOperationException("Telefondan geçerli bir PNG görüntüsü alınamadı.");
        await File.WriteAllBytesAsync(destination, bytes);
        _log("Ekran görüntüsü kaydedildi: " + destination);
    }

    public async Task ShellAsync(string command)
    {
        EnsureWindows();
        if (string.IsNullOrWhiteSpace(command))
            throw new InvalidOperationException("Bir ADB Shell komutu yazın.");
        var serial = await RequireRunningPhoneAsync();
        _log("$ adb shell " + command);
        var result = await RunAsync(Adb, ["-s", serial, "shell", command],
            env: BuildEnvironment(), timeout: TimeSpan.FromMinutes(2), logOutput: false);
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                _log(line.TrimEnd('\r'));
        if (!string.IsNullOrWhiteSpace(result.StandardError))
            _log("stderr: " + result.StandardError.Trim());
    }

    public void EnableAcceleration()
    {
        EnsureWindows();
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var dism = Path.Combine(system, "dism.exe");
        var info = new ProcessStartInfo(dism)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = "/online /enable-feature /featurename:HypervisorPlatform /all /norestart"
        };
        try
        {
            Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _log("Yönetici onayı verilmedi. Hızlandırma etkinleştirilmedi.");
        }
    }

    private async Task InstallJavaAsync()
    {
        _log("Microsoft JDK 17 indiriliyor…");
        var archive = Path.Combine(Downloads, "microsoft-jdk-17-windows-x64.zip");
        await DownloadAsync(JdkUrl, archive);
        var temp = NewTempDirectory("jdk");
        try
        {
            _log("JDK arşivi açılıyor…");
            ZipFile.ExtractToDirectory(archive, temp, true);
            var java = Directory.EnumerateFiles(temp, "java.exe", SearchOption.AllDirectories)
                .FirstOrDefault(p => Path.GetFileName(Path.GetDirectoryName(p)) == "bin");
            if (java == null)
                throw new InvalidOperationException("JDK arşivinde java.exe bulunamadı.");
            var source = Directory.GetParent(Directory.GetParent(java)!.FullName)!.FullName;
            ReplaceDirectory(source, JavaHome);
            _log("JDK 17 kuruldu.");
        }
        catch
        {
            TryDelete(archive);
            throw;
        }
        finally { TryDelete(temp); }
    }

    private async Task InstallCommandLineToolsAsync()
    {
        _log("Android komut satırı araçları indiriliyor…");
        var archive = Path.Combine(Downloads, "commandlinetools-win.zip");
        await DownloadAsync(CommandToolsUrl, archive);
        var temp = NewTempDirectory("cmdline");
        try
        {
            _log("Komut satırı araçları açılıyor…");
            ZipFile.ExtractToDirectory(archive, temp, true);
            var manager = Directory.EnumerateFiles(temp, "sdkmanager.bat", SearchOption.AllDirectories).FirstOrDefault();
            if (manager == null)
                throw new InvalidOperationException("Arşivde sdkmanager.bat bulunamadı.");
            var source = Directory.GetParent(Directory.GetParent(manager)!.FullName)!.FullName;
            ReplaceDirectory(source, Path.Combine(Sdk, "cmdline-tools", "latest"));
            _log("Android komut satırı araçları kuruldu.");
        }
        catch
        {
            TryDelete(archive);
            throw;
        }
        finally { TryDelete(temp); }
    }

    private async Task CreateAvdAsync(string image)
    {
        _log("Pixel 6 profiliyle TelefonLab sanal telefonu oluşturuluyor…");
        await RunAsync(AvdManager,
            ["create", "avd", "--name", AvdName, "--package", image, "--device", "pixel_6", "--force"],
            env: BuildEnvironment(), input: "no\n", timeout: TimeSpan.FromMinutes(3));
        if (!File.Exists(AvdConfig))
            throw new InvalidOperationException("Sanal telefon yapılandırması oluşturulamadı.");
    }

    private void ApplyPerformanceSettings()
    {
        if (!File.Exists(AvdConfig)) return;
        var totalRamMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024;
        var ramMb = (int)Math.Clamp(totalRamMb / 2, 4096, 12288);
        ramMb = ramMb / 1024 * 1024;
        var cores = Math.Clamp(Environment.ProcessorCount, 2, 6);
        var dataPartition = FittingDataPartitionSize();
        var settings = new Dictionary<string, string>
        {
            ["hw.ramSize"] = ramMb.ToString(),
            ["hw.cpu.ncore"] = cores.ToString(),
            ["hw.lcd.width"] = "1080",
            ["hw.lcd.height"] = "2400",
            ["hw.lcd.density"] = "420",
            ["disk.dataPartition.size"] = dataPartition,
            ["hw.gpu.enabled"] = "yes",
            ["hw.gpu.mode"] = "host",
            ["hw.keyboard"] = "yes",
            ["showDeviceFrame"] = "yes"
        };
        var lines = File.ReadAllLines(AvdConfig)
            .Where(line => !settings.Keys.Any(key =>
                line.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))).ToList();
        lines.AddRange(settings.Select(pair => pair.Key + "=" + pair.Value));
        File.WriteAllLines(AvdConfig, lines);
        _log($"Performans ayarları uygulandı: {ramMb} MB RAM, {cores} CPU çekirdeği, {dataPartition} veri alanı.");
        _log("Windows Hypervisor Platform kapalıysa 'Hızlandırmayı Aç' düğmesini kullanıp PC'yi yeniden başlatın.");
    }

    private const long MbBytes = 1024L * 1024;

    private long AvdFreeMb()
    {
        try
        {
            var root = Path.GetPathRoot(AvdHome);
            if (string.IsNullOrEmpty(root)) return -1;
            return new DriveInfo(root).AvailableFreeSpace / MbBytes;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Boş alana sığan veri bölümü boyutu (en fazla 32 GB).</summary>
    private string FittingDataPartitionSize()
    {
        var freeMb = AvdFreeMb();
        if (freeMb < 0) return "32G";
        var fitsMb = Math.Max(0, freeMb - 4096) / 512 * 512; // en az 4 GB boş kalsın
        var sizeMb = Math.Min(32 * 1024L, Math.Max(2048L, fitsMb));
        return sizeMb >= 32 * 1024L ? "32G" : sizeMb + "M";
    }

    /// <summary>Emülatörü başlatmadan önce disk alanını kontrol eder ve anlaşılır hata verir.</summary>
    private void EnsureFreeSpaceForEmulator()
    {
        var freeMb = AvdFreeMb();
        if (freeMb < 0) return;
        const long requiredMb = 4500; // veri bölümü (~2-4 GB) + geçici dosyalar
        if (freeMb >= requiredMb)
        {
            _log($"Boş disk alanı: {freeMb / 1024.0:0.0} GB (yeterli).");
            return;
        }

        _log($"UYARI: Boş disk alanı {freeMb / 1024.0:0.0} GB; sanal telefon için en az ~4,5 GB gerekiyor.");
        throw new InvalidOperationException(
            "Sanal telefon açılamıyor: disk alanı yetersiz.\n" +
            $"Boş alan: {freeMb / 1024.0:0.0} GB — en az ~4,5 GB gerekiyor.\n\n" +
            "Çözümler:\n" +
            "• C: sürücüsünde yer aç: Ayarlar > Sistem > Depolama > Geçici dosyalar; %TEMP% ve İndirilenler klasörlerini temizle.\n" +
            "• Başka sürücüye taşımak için: %LOCALAPPDATA%\\TelefonLab klasörünü (ör. D:\\TelefonLab) taşı, sonra yönetici komut isteminde: mklink /J \"%LOCALAPPDATA%\\TelefonLab\" D:\\TelefonLab\n" +
            "• Gerekmiyorsa eski sanal telefonu 'Kurulumu Onar' ile silip yeniden oluştur (sanal telefondaki veriler silinir).\n" +
            "• Yer açtıktan sonra 'Telefonu Başlat' düğmesine tekrar bas.");
    }

    private async Task<string> InstallSystemImageAsync()
    {
        var candidates = await ResolveSystemImageCandidatesAsync();
        Exception? lastError = null;
        foreach (var image in candidates)
        {
            _log($"{SelectedVersion.Label} sistem imajı kuruluyor: {image}");
            _log("Bu adım internet hızına göre uzun sürebilir; pencereyi kapatmayın.");
            try
            {
                await RunAsync(SdkManager, ["--sdk_root=" + Sdk, "platform-tools", "emulator", image],
                    env: BuildEnvironment(), input: Repeat("y", 200), timeout: TimeSpan.FromHours(2));
                var directory = Path.Combine(Sdk, image.Replace(';', Path.DirectorySeparatorChar));
                if (ImageDirectoryLooksInstalled(directory)) return image;
                _log("İmaj indirildi ancak klasörde sistem dosyaları bulunamadı: " + directory);
            }
            catch (Exception ex)
            {
                lastError = ex;
                _log("Bu imaj kurulamadı: " + FirstLine(ex.Message));
            }
        }

        throw new InvalidOperationException(
            "Sistem imajı kurulumu tamamlanmadı. İnternet bağlantısını ve boş disk alanını kontrol edip 'Kurulumu Onar' ile yeniden deneyin." +
            (lastError == null ? "" : "\n" + Tail(lastError.Message)));
    }

    private async Task<List<string>> ResolveSystemImageCandidatesAsync()
    {
        var ordered = new List<string>();
        try
        {
            var list = await RunAsync(SdkManager, ["--sdk_root=" + Sdk, "--list"],
                env: BuildEnvironment(), timeout: TimeSpan.FromMinutes(10), logOutput: false);
            var matches = list.Combined
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("system-images", StringComparison.OrdinalIgnoreCase))
                .Select(line => line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!.Replace('/', ';').TrimEnd(';'))
                .Where(name =>
                {
                    var parts = name.Split(';');
                    if (parts.Length < 4) return false;
                    if (!parts[^1].Equals(HostAbi, StringComparison.OrdinalIgnoreCase)) return false;
                    return parts[1].Equals(SelectedVersion.ApiPrefix, StringComparison.OrdinalIgnoreCase) ||
                           parts[1].StartsWith(SelectedVersion.ApiPrefix + ".", StringComparison.OrdinalIgnoreCase);
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => new { Name = name, Parts = name.Split(';') })
                // Play Store'lu imajlar tercih edilir.
                .OrderByDescending(item => item.Parts[2].Contains("playstore", StringComparison.OrdinalIgnoreCase))
                // 16 KB sayfa boyutlu (ps16k) imajlar birçok Windows makinesinde açılmıyor;
                // Android 17'de standart imaj varsa o seçilir.
                .ThenByDescending(item => !item.Parts[2].Contains("ps16k", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(item => !item.Parts[1].Contains("beta", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(item => VersionRank(item.Parts[1]))
                .Select(item => item.Name)
                .ToList();
            ordered.AddRange(matches);
        }
        catch (Exception ex)
        {
            _log("Sistem imajı listesi okunamadı: " + FirstLine(ex.Message));
        }

        foreach (var api in new[] { SelectedVersion.ApiPrefix, SelectedVersion.ApiPrefix + ".0" })
        {
            var fallback = $"system-images;{api};google_apis_playstore;{HostAbi}";
            if (!ordered.Contains(fallback, StringComparer.OrdinalIgnoreCase)) ordered.Add(fallback);
        }
        return ordered;
    }

    private static double VersionRank(string api)
    {
        var text = api.StartsWith("android-", StringComparison.OrdinalIgnoreCase) ? api[8..] : api;
        var core = text.Split('-')[0];
        return double.TryParse(core, NumberStyles.Float, CultureInfo.InvariantCulture, out var rank) ? rank : 0;
    }

    private static readonly string[] ImageMarkers =
        ["system.img", "system-qemu.img", "vendor.img", "build.prop", "package.xml"];

    private static bool ImageDirectoryLooksInstalled(string directory)
    {
        if (!Directory.Exists(directory)) return false;
        return ImageMarkers.Any(marker => File.Exists(Path.Combine(directory, marker)));
    }

    private static string FirstLine(string value)
    {
        var line = value.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? value;
        return line.Trim();
    }

    private static bool ImageMatches(string image, AndroidVersion version)
    {
        var parts = image.Split(';');
        if (parts.Length < 2) return false;
        return parts[1].Equals(version.ApiPrefix, StringComparison.OrdinalIgnoreCase) ||
               parts[1].StartsWith(version.ApiPrefix + ".", StringComparison.OrdinalIgnoreCase);
    }

    private string? ReadAvdImage()
    {
        if (!File.Exists(AvdConfig)) return null;
        try
        {
            foreach (var line in File.ReadAllLines(AvdConfig))
            {
                if (!line.StartsWith("image.sysdir.1=", StringComparison.OrdinalIgnoreCase)) continue;
                var relative = line[(line.IndexOf('=') + 1)..]
                    .Trim().Replace('\\', ';').Replace('/', ';').TrimEnd(';');
                if (relative.Length == 0) return null;
                return relative.StartsWith("system-images", StringComparison.OrdinalIgnoreCase)
                    ? relative
                    : "system-images;" + relative;
            }
        }
        catch
        {
        }
        return null;
    }

    private void DeleteAvd()
    {
        TryDelete(Path.Combine(AvdHome, AvdName + ".avd"));
        TryDelete(Path.Combine(AvdHome, AvdName + ".ini"));
        TryDelete(Path.Combine(Root, "android-user", "avd", AvdName + ".avd"));
        TryDelete(Path.Combine(Root, "android-user", "avd", AvdName + ".ini"));
    }

    private Dictionary<string, string> ReadConfig()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(ConfigPath)) return result;
            foreach (var line in File.ReadAllLines(ConfigPath))
            {
                var index = line.IndexOf('=');
                if (index <= 0) continue;
                result[line[..index].Trim()] = line[(index + 1)..].Trim();
            }
        }
        catch
        {
        }
        return result;
    }

    private void WriteConfig(Dictionary<string, string> values)
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllLines(ConfigPath, values.Select(pair => pair.Key + "=" + pair.Value));
        }
        catch
        {
        }
    }

    private async Task<string> RequireRunningPhoneAsync()
    {
        var serial = await FindPhoneSerialAsync();
        if (serial == null)
            throw new InvalidOperationException("Telefon çalışmıyor. Önce 'Telefonu Başlat' düğmesine basın.");
        var boot = await RunAsync(Adb, ["-s", serial, "shell", "getprop", "sys.boot_completed"],
            env: BuildEnvironment(), timeout: TimeSpan.FromSeconds(20), logOutput: false);
        if (boot.StandardOutput.Trim() != "1")
        {
            _log("Telefonun açılışı sürüyor; bekleniyor…");
            serial = await WaitForBootAsync(TimeSpan.FromMinutes(3));
        }
        _serial = serial;
        return serial;
    }

    private async Task<string?> FindPhoneSerialAsync()
    {
        if (!File.Exists(Adb)) return null;
        ProcessResult devices;
        try
        {
            devices = await RunAsync(Adb, ["devices"], env: BuildEnvironment(),
                timeout: TimeSpan.FromSeconds(30), logOutput: false);
        }
        catch
        {
            return null;
        }

        var serials = devices.StandardOutput.Split('\n')
            .Select(line => line.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && parts[1] == "device" && parts[0].StartsWith("emulator-"))
            .Select(parts => parts[0]).ToList();
        if (serials.Count == 0) return null;
        if (_serial != null && serials.Contains(_serial)) return _serial;

        foreach (var serial in serials)
        {
            try
            {
                var name = await RunAsync(Adb, ["-s", serial, "shell", "getprop", "ro.kernel.qemu.avd_name"],
                    env: BuildEnvironment(), timeout: TimeSpan.FromSeconds(15), logOutput: false);
                if (name.StandardOutput.Trim() == AvdName) return serial;
                var consoleName = await RunAsync(Adb, ["-s", serial, "emu", "avd", "name"],
                    env: BuildEnvironment(), timeout: TimeSpan.FromSeconds(15), logOutput: false);
                if (consoleName.StandardOutput.Split('\n').FirstOrDefault()?.Trim() == AvdName) return serial;
            }
            catch
            {
                // Bu emülatör yanıt vermiyorsa diğer emülatörleri denemeye devam et.
            }
        }
        return null;
    }

    private async Task<string> WaitForBootAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (_emulatorProcess is { HasExited: true })
            {
                string detail;
                lock (_emulatorErrorLock) detail = _emulatorError;
                throw new InvalidOperationException(
                    $"Emülatör beklenmedik biçimde kapandı (çıkış kodu {_emulatorProcess.ExitCode})." +
                    (string.IsNullOrWhiteSpace(detail) ? "" : "\n" + Tail(detail)));
            }
            var serial = await FindPhoneSerialAsync();
            if (serial != null)
            {
                try
                {
                    var boot = await RunAsync(Adb,
                        ["-s", serial, "shell", "getprop", "sys.boot_completed"],
                        env: BuildEnvironment(), timeout: TimeSpan.FromSeconds(15), logOutput: false);
                    if (boot.StandardOutput.Trim() == "1") return serial;
                }
                catch
                {
                    // Açılış sırasında ADB geçici olarak yanıt vermeyebilir.
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
        throw new TimeoutException(
            "Telefon zamanında açılmadı. 'Tanıla' düğmesiyle hızlandırma durumunu ve günlüğü kontrol edin.");
    }

    private async Task DownloadAsync(string url, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + ".download";
        TryDelete(temporary);
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, useAsync: true);
        var buffer = new byte[81920];
        long received = 0;
        var nextReport = 0;
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read));
            received += read;
            if (total is > 0)
            {
                var percent = (int)(received * 100 / total.Value);
                if (percent >= nextReport)
                {
                    _log($"İndiriliyor: %{percent} ({received / 1024 / 1024} MB)");
                    nextReport = percent + 10;
                }
            }
        }
        await output.FlushAsync();
        output.Close();
        File.Move(temporary, destination, true);
        _log("İndirme tamamlandı: " + Path.GetFileName(destination));
    }

    private async Task<ProcessResult> RunAsync(string fileName, string[] arguments,
        Dictionary<string, string>? env = null, string? input = null,
        TimeSpan? timeout = null, bool logOutput = true)
    {
        var info = CreateProcessInfo(fileName, arguments, env);
        using var process = new Process { StartInfo = info };
        if (!process.Start())
            throw new InvalidOperationException(Path.GetFileName(fileName) + " başlatılamadı.");

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var outputTask = PumpTextAsync(process.StandardOutput, stdout, logOutput);
        var errorTask = PumpTextAsync(process.StandardError, stderr, logOutput);
        var inputTask = WriteInputAsync(process, input);
        using var cancellation = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(10));
        try
        {
            await process.WaitForExitAsync(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw new TimeoutException(Path.GetFileName(fileName) + " zaman aşımına uğradı.");
        }

        await Task.WhenAll(outputTask, errorTask, inputTask);
        var result = new ProcessResult(stdout.ToString(), stderr.ToString());
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"{Path.GetFileName(fileName)} başarısız oldu (çıkış kodu {process.ExitCode}).\n{Tail(result.Combined)}");
        return result;
    }

    private async Task<byte[]> RunBinaryAsync(string fileName, string[] arguments,
        Dictionary<string, string> env, TimeSpan timeout)
    {
        var info = CreateProcessInfo(fileName, arguments, env);
        using var process = new Process { StartInfo = info };
        if (!process.Start())
            throw new InvalidOperationException(Path.GetFileName(fileName) + " başlatılamadı.");
        await using var memory = new MemoryStream();
        var copyTask = process.StandardOutput.BaseStream.CopyToAsync(memory);
        var errorTask = process.StandardError.ReadToEndAsync();
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancellation.Token);
            await copyTask;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw new TimeoutException("Ekran görüntüsü zaman aşımına uğradı.");
        }
        var error = await errorTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Ekran görüntüsü alınamadı.\n" + error.Trim());
        return memory.ToArray();
    }

    private static ProcessStartInfo CreateProcessInfo(string fileName, string[] arguments,
        Dictionary<string, string>? env)
    {
        var isBatch = fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                      fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var executable = isBatch
            ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe"
            : fileName;
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        if (isBatch)
        {
            info.ArgumentList.Add("/d");
            info.ArgumentList.Add("/c");
        }
        if (isBatch) info.ArgumentList.Add(fileName);
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (env != null)
            foreach (var pair in env) info.Environment[pair.Key] = pair.Value;
        return info;
    }

    private async Task PumpTextAsync(StreamReader reader, StringBuilder buffer, bool log)
    {
        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
        {
            lock (buffer)
            {
                if (buffer.Length < 2_000_000) buffer.AppendLine(line);
            }
            if (log && !string.IsNullOrWhiteSpace(line))
            {
                // sdkmanager ilerleme çubuğunu çok sık yeniler; yalnızca anlamlı satırları göster.
                var clean = line.Replace("\r", "").Trim();
                if (clean.Length > 0 && clean.Length < 1500) _log(clean);
            }
        }
    }

    private static async Task WriteInputAsync(Process process, string? input)
    {
        try
        {
            if (!string.IsNullOrEmpty(input))
            {
                await process.StandardInput.WriteAsync(input);
                await process.StandardInput.FlushAsync();
            }
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Süreç girişi beklemeden kapanmış olabilir.
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task PumpOutputAsync(StreamReader reader)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var trimmed = line.Trim();
                lock (_emulatorErrorLock)
                    if (_emulatorError.Length < 20_000) _emulatorError += trimmed + "\n";
                _log("Emülatör: " + trimmed);
            }
        }
        catch (Exception ex)
        {
            _log("Emülatör çıktısı okunamadı: " + ex.Message);
        }
    }

    private Dictionary<string, string> BuildEnvironment()
    {
        var path = string.Join(';', new[]
        {
            Path.Combine(JavaHome, "bin"),
            Path.Combine(Sdk, "platform-tools"),
            Path.Combine(Sdk, "emulator"),
            Environment.GetEnvironmentVariable("PATH") ?? ""
        });
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["JAVA_HOME"] = JavaHome,
            ["ANDROID_HOME"] = Sdk,
            ["ANDROID_SDK_ROOT"] = Sdk,
            ["ANDROID_AVD_HOME"] = AvdHome,
            ["ANDROID_USER_HOME"] = Path.Combine(Root, "android-user"),
            ["PATH"] = path
        };
    }

    private void EnsureFolders()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Sdk);
        Directory.CreateDirectory(AvdHome);
        Directory.CreateDirectory(Downloads);
        Directory.CreateDirectory(Path.Combine(Root, "android-user"));
        Directory.CreateDirectory(Path.Combine(Root, "temp"));
        Directory.CreateDirectory(SecurityRoot);
        Directory.CreateDirectory(Path.Combine(SecurityRoot, "quarantine"));
        if (!File.Exists(BlocklistPath))
        {
            try
            {
                File.WriteAllText(BlocklistPath,
                    "# TelefonLab Guard kara listesi\n" +
                    "# Her satıra bir SHA-256 ekleyin (64 karakter). '#' ile başlayan satırlar yorumdur.\n" +
                    "# Örnek: 0123456789abcdef... (64 hex)\n");
            }
            catch
            {
            }
        }
    }

    private void WarnAboutDiskSpace()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Root)!);
            if (drive.AvailableFreeSpace < 25L * 1024 * 1024 * 1024)
                _log("UYARI: 25 GB'dan az boş alan var. Android kurulumu ve sanal disk için yer gerekir.");
            else
                _log($"Boş disk alanı: {drive.AvailableFreeSpace / 1024 / 1024 / 1024} GB");
        }
        catch
        {
        }
    }

    private string NewTempDirectory(string prefix)
    {
        var path = Path.Combine(Root, "temp", prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void ReplaceDirectory(string source, string destination)
    {
        if (Directory.Exists(destination)) Directory.Delete(destination, true);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(source, destination);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch
        {
        }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(true); } catch { }
    }

    private static string Repeat(string value, int count) =>
        string.Join('\n', Enumerable.Repeat(value, count)) + "\n";

    private static Dictionary<string, string> ParseProperties(string output)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('[')) continue;
            var separator = trimmed.IndexOf("]: [", StringComparison.Ordinal);
            if (separator <= 1) continue;
            var key = trimmed[1..separator];
            var valueStart = separator + 4;
            var valueEnd = trimmed.LastIndexOf(']');
            if (valueEnd <= valueStart) continue;
            result[key] = trimmed[valueStart..valueEnd];
        }
        return result;
    }

    private static string Prop(Dictionary<string, string> properties, string key) =>
        properties.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : "Bilinmiyor";

    private static string Tail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "(ek çıktı yok)";
        const int limit = 4000;
        return value.Length <= limit ? value.Trim() : value[^limit..].Trim();
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("TelefonLab yalnızca Windows 10/11 üzerinde çalışır.");
    }

    private sealed record ProcessResult(string StandardOutput, string StandardError)
    {
        public string Combined => string.Join(Environment.NewLine,
            new[] { StandardOutput, StandardError }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}
