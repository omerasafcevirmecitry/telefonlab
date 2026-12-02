using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TelefonLab;

internal sealed record SecurityFinding(string Level, string Text);

internal sealed record ApkReport(
    string Path,
    string Sha256,
    string PackageName,
    string VersionName,
    string MinSdk,
    string TargetSdk,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<SecurityFinding> Findings,
    int Score,
    bool Signed,
    bool InBlocklist)
{
    public string Verdict => InBlocklist ? "ENGELLENDİ" : Score >= 7 ? "YÜKSEK RİSK" : Score >= 3 ? "DİKKAT" : "TEMİZ GÖRÜNÜYOR";
    public bool Blocked => InBlocklist || Score >= 7;
}

/// <summary>
/// TelefonLab Guard: APK'ları kurulmadan önce inceler, ağ kilidi ve Windows güvenlik duvarı
/// kurallarıyla sanal telefonu bilgisayardan ve ağdan yalıtır.
/// Not: bu bir imza tabanlı antivirüs motoru değildir; izin/niyet analizi ve yerel kara listedir.
/// </summary>
internal static class SecurityGuard
{
    private const string FirewallRuleEmulator = "TelefonLab Guard - Emulator";
    private const string FirewallRuleQemu = "TelefonLab Guard - QEMU";
    private const string FirewallRuleAdb = "TelefonLab Guard - ADB giris";

    private static readonly Dictionary<string, (int Weight, string Explanation)> PermissionRisks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["android.permission.SEND_SMS"] = (4, "SMS gönderebilir (ücretli servis dolandırıcılığı)"),
        ["android.permission.RECEIVE_SMS"] = (3, "Gelen SMS'leri okuyabilir (doğrulama kodu hırsızlığı)"),
        ["android.permission.READ_SMS"] = (4, "SMS'leri okuyabilir (doğrulama kodu hırsızlığı)"),
        ["android.permission.CALL_PHONE"] = (2, "İzin olmadan telefon araması başlatabilir"),
        ["android.permission.READ_CALL_LOG"] = (2, "Arama geçmişini okuyabilir"),
        ["android.permission.RECEIVE_BOOT_COMPLETED"] = (2, "Cihaz açılır açılmaz kendiliğinden başlar"),
        ["android.permission.SYSTEM_ALERT_WINDOW"] = (3, "Diğer uygulamaların üstüne pencere çizebilir (tıklama hilesi)"),
        ["android.permission.REQUEST_INSTALL_PACKAGES"] = (4, "Başka uygulama kurabilir (kendi kendini güncelleme / truva atı)"),
        ["android.permission.BIND_ACCESSIBILITY_SERVICE"] = (5, "Erişilebilirlik servisi: ekranı okuyup tıklayabilir (bankacılık truva atı davranışı)"),
        ["android.permission.BIND_DEVICE_ADMIN"] = (4, "Cihaz yöneticisi olabilir (kaldırılmayı engeller)"),
        ["android.permission.READ_CONTACTS"] = (2, "Kişileri okuyabilir"),
        ["android.permission.RECORD_AUDIO"] = (2, "Mikrofonu dinleyebilir"),
        ["android.permission.CAMERA"] = (2, "Kameraya erişebilir"),
        ["android.permission.ACCESS_FINE_LOCATION"] = (2, "Konumu izleyebilir"),
        ["android.permission.READ_PHONE_STATE"] = (1, "Cihaz/hat bilgilerini okuyabilir"),
        ["android.permission.MANAGE_EXTERNAL_STORAGE"] = (3, "Tüm dosyalara erişebilir"),
        ["android.permission.QUERY_ALL_PACKAGES"] = (1, "Kurulu tüm uygulamaları listeleyebilir"),
        ["android.permission.READ_EXTERNAL_STORAGE"] = (1, "Depolamadaki dosyaları okuyabilir")
    };

    public static ApkReport Scan(string apkPath, string blocklistPath)
    {
        var fullPath = Path.GetFullPath(apkPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("APK bulunamadı.", fullPath);

        var findings = new List<SecurityFinding>();
        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fullPath))).ToLowerInvariant();
        var blocklist = ReadBlocklist(blocklistPath);
        var inBlocklist = blocklist.Contains(sha);
        if (inBlocklist)
            findings.Add(new SecurityFinding("KRITIK", "Bu dosyanın SHA-256 özeti kara listede: bilinen zararlı olarak işaretli."));

        var permissions = new List<string>();
        var packageName = "?";
        var versionName = "?";
        var minSdk = "?";
        var targetSdk = "?";
        var signed = false;

        try
        {
            using var zip = ZipFile.OpenRead(fullPath);

            var manifestEntry = zip.GetEntry("AndroidManifest.xml")
                ?? throw new InvalidOperationException("APK içinde AndroidManifest.xml yok; dosya bozuk olabilir.");
            using (var manifestStream = manifestEntry.Open())
            {
                var elements = AxmlParser.ReadElements(manifestStream);
                var manifest = elements.FirstOrDefault(e => e.Name == "manifest")
                    ?? throw new InvalidOperationException("Manifest kökü okunamadı.");
                packageName = manifest.Attributes.GetValueOrDefault("package") ?? "?";
                versionName = manifest.Attributes.GetValueOrDefault("versionName") ?? "?";
                var usesSdk = elements.FirstOrDefault(e => e.Name == "uses-sdk");
                minSdk = manifest.Attributes.GetValueOrDefault("minSdkVersion")
                         ?? usesSdk?.Attributes.GetValueOrDefault("minSdkVersion") ?? "?";
                targetSdk = manifest.Attributes.GetValueOrDefault("targetSdkVersion")
                            ?? usesSdk?.Attributes.GetValueOrDefault("targetSdkVersion") ?? "?";

                foreach (var element in elements.Where(e => e.Name is "uses-permission" or "uses-permission-sdk-23"))
                {
                    var name = element.Attributes.GetValueOrDefault("name");
                    if (!string.IsNullOrWhiteSpace(name) && !permissions.Contains(name))
                        permissions.Add(name);
                }

                foreach (var element in elements.Where(e => e.Name is "permission"))
                {
                    var name = element.Attributes.GetValueOrDefault("name");
                    if (!string.IsNullOrWhiteSpace(name) && !permissions.Contains(name))
                        permissions.Add(name);
                }

                var exported = elements
                    .Where(e => e.Name is "activity" or "service" or "receiver" or "provider")
                    .Where(e => string.Equals(e.Attributes.GetValueOrDefault("exported"), "true", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Attributes.GetValueOrDefault("name") ?? "?")
                    .ToList();
                if (exported.Count > 0)
                    findings.Add(new SecurityFinding("BILGI",
                        $"Dışa açık bileşen sayısı: {exported.Count} ({string.Join(", ", exported.Take(4))})"));

                if (string.Equals(manifest.Attributes.GetValueOrDefault("debuggable"), "true", StringComparison.OrdinalIgnoreCase))
                {
                    findings.Add(new SecurityFinding("UYARI", "Uygulama hata ayıklanabilir (debuggable=true) olarak derlenmiş."));
                }
            }

            // APK Signing Block v2/v3 işareti: imza bloğu yoksa APK imzasızdır.
            signed = HasSigningBlock(fullPath);

            var nativeLibs = zip.Entries.Count(e => e.FullName.StartsWith("lib/") && e.FullName.EndsWith(".so"));
            if (nativeLibs > 0)
                findings.Add(new SecurityFinding("BILGI", $"İçinde {nativeLibs} yerel kütüphane (.so) var."));

            // classes.dex / classes2.dex … normal çoklu dex yapısıdır; assets altındaki veya
            // alışılmadık adlı dex dosyaları gizleme girişimi olarak işaretlenir.
            var oddDex = zip.Entries.Count(e =>
                e.FullName.EndsWith(".dex", StringComparison.OrdinalIgnoreCase) && !IsStandardDexName(e.FullName));
            if (oddDex > 0)
                findings.Add(new SecurityFinding("UYARI", $"Alışılmadık konumda/adlanda {oddDex} dex dosyası var (kod gizleme olabilir)."));

            if (zip.Entries.Any(e => e.FullName.Contains("assets/") && e.FullName.Contains("payload", StringComparison.OrdinalIgnoreCase)) ||
                zip.Entries.Any(e => e.FullName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)))
            {
                findings.Add(new SecurityFinding("UYARI", "APK içinde gömülü başka APK/yük (payload) var; kendini güncelleyen yapı olabilir."));
            }
        }
        catch (InvalidDataException)
        {
            findings.Add(new SecurityFinding("KRITIK", "Dosya geçerli bir APK arşivi değil."));
        }

        if (!signed)
            findings.Add(new SecurityFinding("UYARI", "APK imza bloğu bulunamadı (imzasız veya sadece eski v1 imzası)."));

        var score = 0;
        foreach (var permission in permissions)
        {
            if (!PermissionRisks.TryGetValue(permission, out var risk)) continue;
            score += risk.Weight;
            findings.Add(new SecurityFinding("IZIN", $"{permission} — {risk.Explanation}"));
        }

        if (permissions.Contains("android.permission.SYSTEM_ALERT_WINDOW") &&
            permissions.Contains("android.permission.BIND_ACCESSIBILITY_SERVICE"))
        {
            score += 4;
            findings.Add(new SecurityFinding("KRITIK",
                "Erişilebilirlik + üstte pencere kombinasyonu: ekranı okuyup sahte tıklama yapabilen truva atı kalıbı."));
        }

        if (score == 0)
            findings.Add(new SecurityFinding("BILGI", "Bilinen riskli izin yok."));

        return new ApkReport(fullPath, sha, packageName, versionName, minSdk, targetSdk,
            permissions, findings, score, signed, inBlocklist);
    }

    public static string FormatReport(ApkReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Dosya      : {Path.GetFileName(report.Path)}");
        builder.AppendLine($"SHA-256    : {report.Sha256}");
        builder.AppendLine($"Paket      : {report.PackageName}");
        builder.AppendLine($"Sürüm      : {report.VersionName}  (minSdk {report.MinSdk}, targetSdk {report.TargetSdk})");
        builder.AppendLine($"İmza       : {(report.Signed ? "var (APK Signing Block)" : "bulunamadı")}");
        builder.AppendLine($"Risk puanı : {report.Score}  →  {report.Verdict}");
        builder.AppendLine();
        builder.AppendLine("Bulgular:");
        foreach (var finding in report.Findings)
            builder.AppendLine($"  [{finding.Level}] {finding.Text}");
        builder.AppendLine();
        builder.AppendLine("Not: tarama izin/niyet analizi ve yerel kara listeye dayanır;");
        builder.AppendLine("imza tabanlı antivirüs motoru değildir. Şüpheli dosyaları kurmayın.");
        return builder.ToString();
    }

    public static HashSet<string> ReadBlocklist(string path)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return result;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var hash = line.Split(' ', '\t')[0].Trim();
                if (hash.Length == 64) result.Add(hash);
            }
        }
        catch
        {
            // kara liste okunamazsa tarama yine devam eder
        }
        return result;
    }

    private static bool IsStandardDexName(string entryName)
    {
        var name = Path.GetFileName(entryName);
        if (!name.StartsWith("classes", StringComparison.OrdinalIgnoreCase)) return false;
        var number = name["classes".Length..^4];
        return name.EndsWith(".dex", StringComparison.OrdinalIgnoreCase) &&
               (number.Length == 0 || number.All(char.IsDigit));
    }

    private static bool HasSigningBlock(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var buffer = new byte[Math.Min(stream.Length, 4 * 1024 * 1024)];
            stream.Seek(Math.Max(0, stream.Length - buffer.Length), SeekOrigin.Begin);
            var read = stream.Read(buffer, 0, buffer.Length);
            return Encoding.ASCII.GetString(buffer, 0, read).Contains("APK Sig Block 42", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    public sealed record FirewallState(bool EmulatorBlocked, bool AdbBlocked);

    public static FirewallState GetFirewallState()
    {
        var emulator = RuleExists(FirewallRuleEmulator) && RuleExists(FirewallRuleQemu);
        var adb = RuleExists(FirewallRuleAdb);
        return new FirewallState(emulator, adb);
    }

    private static bool RuleExists(string name)
    {
        try
        {
            var result = RunNetsh($"advfirewall firewall show rule name=\"{name}\"");
            return result.Contains(name, StringComparison.OrdinalIgnoreCase) &&
                   !result.Contains("No rules match", StringComparison.OrdinalIgnoreCase) &&
                   !result.Contains("Kural bulunamadı", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Emülatörün ağını Windows güvenlik duvarıyla keser (yönetici izni ister).</summary>
    public static async Task<bool> ApplyFirewallAsync(string sdkRoot, Action<string> log)
    {
        var emulator = Path.Combine(sdkRoot, "emulator", "emulator.exe");
        var qemu = Path.Combine(sdkRoot, "emulator", "qemu", "windows-x86_64", "qemu-system-x86_64.exe");
        var adb = Path.Combine(sdkRoot, "platform-tools", "adb.exe");

        var script = new StringBuilder();
        script.AppendLine("@echo off");
        script.AppendLine($"netsh advfirewall firewall delete rule name=\"{FirewallRuleEmulator}\" >nul 2>&1");
        script.AppendLine($"netsh advfirewall firewall delete rule name=\"{FirewallRuleQemu}\" >nul 2>&1");
        script.AppendLine($"netsh advfirewall firewall delete rule name=\"{FirewallRuleAdb}\" >nul 2>&1");
        if (File.Exists(emulator))
        {
            script.AppendLine($"netsh advfirewall firewall add rule name=\"{FirewallRuleEmulator}\" dir=out program=\"{emulator}\" action=block enable=yes profile=any");
            script.AppendLine($"netsh advfirewall firewall add rule name=\"{FirewallRuleEmulator}\" dir=in program=\"{emulator}\" action=block enable=yes profile=any");
        }
        if (File.Exists(qemu))
        {
            script.AppendLine($"netsh advfirewall firewall add rule name=\"{FirewallRuleQemu}\" dir=out program=\"{qemu}\" action=block enable=yes profile=any");
            script.AppendLine($"netsh advfirewall firewall add rule name=\"{FirewallRuleQemu}\" dir=in program=\"{qemu}\" action=block enable=yes profile=any");
        }
        if (File.Exists(adb))
        {
            script.AppendLine($"netsh advfirewall firewall add rule name=\"{FirewallRuleAdb}\" dir=in program=\"{adb}\" action=block enable=yes profile=any");
        }
        script.AppendLine("exit /b 0");

        var ok = await RunElevatedAsync(script.ToString(), log);
        if (!ok)
        {
            log("Güvenlik duvarı kuralları eklenemedi (yönetici izni verilmedi veya netsh hatası).");
            return false;
        }

        var state = GetFirewallState();
        log(state.EmulatorBlocked
            ? "Güvenlik duvarı: emülatörün ağ erişimi engellendi."
            : "Güvenlik duvarı kuralları doğrulanamadı.");
        return state.EmulatorBlocked;
    }

    /// <summary>TelefonLab Guard güvenlik duvarı kurallarını kaldırır (yönetici izni ister).</summary>
    public static async Task<bool> RemoveFirewallAsync(Action<string> log)
    {
        var script = new StringBuilder();
        script.AppendLine("@echo off");
        foreach (var rule in new[] { FirewallRuleEmulator, FirewallRuleQemu, FirewallRuleAdb })
            script.AppendLine($"netsh advfirewall firewall delete rule name=\"{rule}\" >nul 2>&1");
        script.AppendLine("exit /b 0");

        var ok = await RunElevatedAsync(script.ToString(), log);
        if (!ok)
        {
            log("Güvenlik duvarı kuralları kaldırılamadı.");
            return false;
        }
        var state = GetFirewallState();
        log(state.EmulatorBlocked ? "Kurallar hâlâ etkin görünüyor." : "Güvenlik duvarı kuralları kaldırıldı.");
        return !state.EmulatorBlocked;
    }

    private static async Task<bool> RunElevatedAsync(string script, Action<string> log)
    {
        var path = Path.Combine(Path.GetTempPath(), "telefonlab-guard-" + Guid.NewGuid().ToString("N") + ".bat");
        try
        {
            await File.WriteAllTextAsync(path, script, Encoding.ASCII);
            var info = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c \"" + path + "\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Minimized
            };
            using var process = Process.Start(info);
            if (process == null) return false;
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            log("Yönetici izni verilmedi: " + ex.Message);
            return false;
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static string RunNetsh(string arguments)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) return "";
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(8000);
            return output;
        }
        catch
        {
            return "";
        }
    }
}
