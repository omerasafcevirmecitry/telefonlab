# TelefonLab

Windows üzerinde **donanım hızlandırmalı bir Android emülatörünü** tek pencereden yöneten bir araç: sistem imajını indirir, sanal telefonu kurar, başlatır, APK kurar ve istersen o emülatörü tam bir telefon gibi kullanmanı sağlayan kendi launcher'ını (**TelefonLab OS**) ana ekran yapar.

Ayrıca içinde **TelefonLab Guard** adlı bir güvenlik katmanı var: indirdiğin APK'ları kurmadan önce tarar, bilinen zararlıların SHA-256 özetini kara listeye alır, emülatör ile Windows arasındaki ağ geçişini Windows Defender Firewall kurallarıyla kapatır ve gerektiğinde sanal telefonu tek tuşla ağdan izole eder.

> Durum: emülatör yönetimi ve APK kurulumu çalışır durumda. Guard, kurulum öncesi **sezgisel** bir tarayıcıdır (imza veritabanı yoktur) — antivirüs yerine geçmez, ayrıntılar [sınırlar](#bilinen-sınırlar) bölümünde.

---

## İçindekiler

- [İndirme ve kurulum](#i̇ndirme-ve-kurulum)
- [Android 15 emülatör akışı](#android-15-emülatör-akışı)
- [TelefonLab OS (launcher)](#telefonlab-os-launcher)
- [TelefonLab Guard güvenlik katmanı](#telefonlab-guard-güvenlik-katmanı)
- [Düğmeler](#düğmeler)
- [Klasör yapısı](#klasör-yapısı)
- [Kaynaktan derleme](#kaynaktan-derleme)
- [Otomatik derleme (GitHub Actions)](#otomatik-derleme-github-actions)
- [Sorun giderme](#sorun-giderme)
- [Bilinen sınırlar](#bilinen-sınırlar)

---

## İndirme ve kurulum

1. [Releases](https://github.com/omerasafcevirmecitry/telefonlab/releases) sayfasından en son `TelefonLab.exe` dosyasını indir.
2. Çalıştır. Dosya imzasız olduğu için SmartScreen uyarı verebilir: **Daha fazla bilgi → Yine de çalıştır**.
3. Program kendi Android SDK'sını (`platform-tools`, `emulator`, sistem imajı) `%LOCALAPPDATA%\TelefonLab` altına indirir; kurulum sırasında birkaç GB indirme olabilir.

**Gereksinimler**

| Gereksinim | Ayrıntı |
|---|---|
| Windows | 10/11, 64-bit |
| Disk | En az **~4,5 GB boş alan** (emülatör veri bölümü için). Daha azsa TelefonLab başlatmayı reddeder ve kaç GB gerektiğini söyler. |
| Donanım hızlandırma | BIOS'ta VT-x/AMD-V açık olmalı. Kapalıysa **Hızlandırmayı Aç** düğmesi Windows Hypervisor Platform komutunu yönetici olarak çalıştırır; sonrasında PC'yi yeniden başlat. |
| Veri konumu | `%LOCALAPPDATA%\TelefonLab`. Başka sürücüye taşımak için: `mklink /J "%LOCALAPPDATA%\TelefonLab" D:\TelefonLab` |

İlk açılışta **1 · Telefonu Kur** düğmesine basmadan hiçbir şey indirilmez; program bunu log alanında da yazar.

## Android 15 emülatör akışı

```
1 · Telefonu Kur  →  2 · Telefonu Başlat  →  TelefonLab OS Kur  →  OS'u Aç
        │                    │                       │
   SDK + imaj indir     AVD oluştur/başlat      launcher'ı kur      ana ekranı aç
```

1. **Sürüm seç.** Üstteki listeden `Android 15 (API 35)` seç. (Desteklenenler: Android 14 / 15 / 16 / 17 — `API 34/35/36/37`.)
   Sürüm değiştirmek sistem imajını yeniden indirir ve **sanal telefondaki verileri sıfırlar**.
2. **1 · Telefonu Kur.** SDK araçlarını, seçilen sistem imajını indirir, AVD'yi oluşturur ve performans ayarlarını yazar. Veri bölümü boyutu, diskteki boş alana sığacak şekilde (en fazla 32 GB) otomatik hesaplanır.
3. **2 · Telefonu Başlat.** Emülatörü başlatır, önyüklemenin bitmesini bekler ve ADB bağlantısını doğrular. Diskte yer yetmezse Türkçe bir hata ve çözüm önerisi gösterir.
4. **TelefonLab OS Kur.** `telefonlab-os` APK'sını emülatöre kurar, `android.app.role.HOME` rolünü verir ve ana ekran aktivitesini ayarlar.
5. **OS'u Aç.** Launcher'ı doğrudan başlatır (kurulum sonrası ana ekran gelmezse bunu kullan).
6. Emülatör açıldıktan sonra **APK Kur** ile kendi uygulamalarını kurabilir, **Ekran Görüntüsü**, **Uygulamalar**, **Cihaz Bilgisi**, **Tanıla** ve **ADB Shell** düğmeleriyle cihazı yönetebilirsin. APK dosyasını pencereye sürükleyip bırakmak da çalışır.

> Emülatörün çalışması için sanallaştırma şarttır. `/dev/kvm` benzeri bir hızlandırma yoksa emülatör açılmaz; TelefonLab bu durumda log alanında nedeni yazar.

## TelefonLab OS (launcher)

`telefonlab-os/` altındaki küçük Android uygulaması (`com.telefonlab.os`, sürüm **1.2**, `versionCode 3`), emülatörü gerçek bir telefon gibi göstermek için yazıldı.

- `HOME` + `LAUNCHER` rollerini taşır, açılışta ana ekran olarak seçilir.
- `minSdk 26`, `targetSdk 35` / `compileSdk 35`, Java 17.
- Durum çubuğu, duvar kağıdı, uygulama ızgarası ve pil/saat göstergesi kendi çizimleriyle gelir; sistem temalarından bağımsızdır.
- Ana ekran yüklenirken bir hata olursa boş ekran yerine nedeni gösteren bir yedek ekran çizer (crash yerine okunabilir mesaj).
- v1.2'de `IllegalStateException: The specified child already has a parent` hatası giderildi (kök layout'a aynı görünüm iki kez ekleniyordu).

APK'yı elle kurmak isterseniz: depodaki `artifacts/TelefonLabOS.apk` dosyasını `adb install -r` ile kurabilirsiniz.

## TelefonLab Guard güvenlik katmanı

Amaç: emülatöre kurduğunuz APK'ların bilgisayarınıza zarar vermesini engellemek. Üç parçadan oluşur.

### 1. APK tarama (`APK Tara` / kurulumdan önce otomatik)

- APK'nın **SHA-256** özetini hesaplar, `AndroidManifest.xml` dosyasını **kendi ikili (AXML) okuyucusuyla** çözer — harici araç (`aapt2`, Java) gerekmez.
- Paket adı, sürüm, izin listesi ve **APK Signing Block** varlığını raporlar.
- İzinlere göre 0'dan başlayan bir **risk puanı** üretir (SMS okuma, arama, konum, `REQUEST_INSTALL_PACKAGES`, `SYSTEM_ALERT_WINDOW`, cihaz yöneticisi, erişilebilirlik servisi ve benzeri yüksek riskli izinler puanı yükseltir).

| Puan | Karar | Davranış |
|---|---|---|
| 0–2 | `TEMİZ GÖRÜNÜYOR` | Kuruluma devam |
| 3–6 | `DİKKAT` | Uyarı gösterilir, onay istemeden kurulmaz |
| ≥ 7 | `YÜKSEK RİSK` | **Engellenir** |
| — | `ENGELLENDİ` | Özet kara listede; hiçbir koşulda kurulmaz |

`APK Kur` düğmesi bu taramayı otomatik yapar; engellenen dosya kurulmaz.

### 2. Kara liste

- Dosya: `%LOCALAPPDATA%\TelefonLab\security\blocklist.txt`
- Biçim: satır başına bir **SHA-256** (64 hex karakter); `#` ile başlayan satırlar yorumdur. İlk çalıştırmada açıklamalı bir şablon oluşturulur.
- Bir APK'nın özetini eklemek için: `certutil -hashfile dosya.apk SHA256` çıktısını dosyaya yazın.

### 3. Ağ koruması

İki bağımsız katman var:

- **Güvenlik Duvarı**: Windows Defender Firewall'a `TelefonLab Guard - Emulator giriş`, `QEMU giriş`, `ADB giriş` adlı gelen (inbound) engelleme kuralları ekler. Yönetici izni (UAC) ister; durum tekrar basınca kaldırılır.
- **Ağ Kilidi**: emülatörün ağını anında keser — uçuş modu açılır, `svc wifi disable` ve `svc data disable` uygulanır ve sonuç ADB ile doğrulanır. Yönetici izni gerekmez, saniyeler içinde etki eder. Tekrar basınca eski hâle döner.

Böylece bir APK şüpheli davranırsa, bilgisayarınıza açılan yolu kapatmadan önce emülatörü ağdan izole edebilirsiniz.

## Düğmeler

| Düğme | İşlev |
|---|---|
| `1 · Telefonu Kur` | SDK + sistem imajı indirir, AVD oluşturur (`Kurulumu Onar` olarak da görünür) |
| `2 · Telefonu Başlat` | Emülatörü başlatır ve ADB bağlantısını doğrular |
| `Durdur` | Emülatörü kapatır |
| `APK Kur` | APK'yı tarar, sonra emülatöre kurar |
| `APK Tara` | Sadece tarama; raporu log alanına yazar |
| `Ağ Kilidi` | Emülatör ağını açar/kapatır |
| `Güvenlik Duvarı` | Firewall kurallarını ekler/kaldırır (UAC) |
| `TelefonLab OS Kur` | Launcher'ı kurar ve HOME rolünü verir |
| `OS'u Aç` | Launcher'ı başlatır |
| `Ekran Görüntüsü` | Emülatör ekranını PNG olarak kaydeder |
| `Uygulamalar` | Kurulu paketleri listeler |
| `Cihaz Bilgisi` | Model, sürüm, API seviyesi vb. |
| `Tanıla` | SDK, AVD, hızlandırma ve ADB durumunu denetler |
| `Hızlandırmayı Aç` | Windows Hypervisor Platform komutunu yönetici olarak çalıştırır |
| `Komutu Çalıştır` | Girilen `adb shell` komutunu çalıştırır |

## Klasör yapısı

```
telefonlab/
├── telefon-lab/                  # Windows uygulaması (C# / .NET 8 WinForms)
│   ├── Program.cs                # Giriş noktası, global hata yakalama
│   ├── MainForm.cs               # Arayüz ve düğme akışları
│   ├── AndroidEngine.cs          # SDK indirme, AVD, emülatör başlatma, ADB işlemleri
│   ├── SecurityGuard.cs          # APK tarama, kara liste, firewall, ağ kilidi
│   ├── AxmlParser.cs             # İkili AndroidManifest (AXML) okuyucu
│   ├── Assets/
│   │   └── TelefonLabOS.apk      # EXE'nin içine gömülen launcher
│   ├── TelefonLab.csproj
│   └── app.manifest
├── telefonlab-os/                # Android launcher (bağımsız Gradle projesi)
│   └── app/src/main/
│       ├── AndroidManifest.xml   # HOME + LAUNCHER
│       ├── java/com/telefonlab/os/
│       │   ├── MainActivity.java # Ana ekran
│       │   ├── AppEntry.java
│       │   ├── IconCache.java
│       │   └── WallpaperView.java
│       └── res/
├── app/                          # SesKaydedici (ayrı Android uygulaması)
├── cloud-oyun/                   # CloudOyun kurulum betikleri (PowerShell/BAT)
├── artifacts/                    # Hazır APK'lar, Release paketi, test betiği
│   ├── TelefonLabOS.apk
│   ├── SesKaydedici.apk
│   ├── CloudOyun-Windows-Kurulum.zip
│   └── TelefonLab-OS-Test.bat    # Launcher'ı test edip log + ekran görüntüsü üretir
├── .github/workflows/            # Windows ve Android otomatik derlemeleri
├── gradle/, gradlew, gradlew.bat # Kök Gradle projesi (SesKaydedici)
└── settings.gradle, build.gradle
```

`telefonlab-os/` kendi `settings.gradle` dosyasına sahip **ayrı** bir Gradle projesidir; kök projedeki `include ':app'` SesKaydedici'yi kapsar.

## Kaynaktan derleme

**Windows uygulaması** (.NET 8 SDK gerekir):

```bash
dotnet build telefon-lab/TelefonLab.csproj -c Release
```

Linux/macOS üzerinde Windows hedefi derlemek için:

```bash
dotnet build telefon-lab/TelefonLab.csproj -c Release -p:EnableWindowsTargeting=true
```

Tek dosyalık EXE:

```bash
dotnet publish telefon-lab/TelefonLab.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/TelefonLab-Windows
```

**Launcher** (JDK 17 + Android SDK, `compileSdk 35`):

```bash
cd telefonlab-os
gradle assembleDebug      # veya kendi wrapper'ınız: ./gradlew assembleDebug
# çıktı: app/build/outputs/apk/debug/app-debug.apk
```

Derledikten sonra APK'yı kopyalamayı unutmayın (EXE gömülü sürümü kullanır):

```bash
cp telefonlab-os/app/build/outputs/apk/debug/app-debug.apk \
   artifacts/TelefonLabOS.apk
cp artifacts/TelefonLabOS.apk telefon-lab/Assets/TelefonLabOS.apk
```

## Otomatik derleme (GitHub Actions)

| İş akışı | Ne yapar |
|---|---|
| [`.github/workflows/windows.yml`](.github/workflows/windows.yml) | `windows-latest` üzerinde .NET 8 ile derler, tek dosyalık `TelefonLab.exe` üretir ve derleme çıktısını artifact olarak yükler |
| [`.github/workflows/android.yml`](.github/workflows/android.yml) | `ubuntu-latest` üzerinde JDK 17 + Android SDK 35 kurar, `telefonlab-os` ve kök projeyi (SesKaydedici) derler, iki APK'yı artifact olarak yükler |

Her iki iş akışı `main` dalına yapılan push ve pull request'lerde, ayrıca **Actions → Run workflow** ile elle çalışır.

## Sorun giderme

**"Android emülatörü açılamadı — Not enough space to create userdata partition"**
Diskte yer yok. En az ~4,5 GB boş alan açın; TelefonLab veri bölümünü boş alana göre kendisi küçültür ama minimumun altına inemez.

**"TelefonLab OS — Ana ekran yüklenemedi"**
`artifacts/TelefonLab-OS-Test.bat` dosyasını `TelefonLabOS.apk` ile aynı klasöre koyup çalıştırın. Betik paketi yeniden kurar, HOME rolünü atar, başlatır ve şunları üretir:

- `TelefonLab-OS-Test.log` — sürüm, kurulum, rol ataması, `am start -W`, `pidof`, crash ve uygulama logu
- `TelefonLab-OS-Ekran.png` — ekran görüntüsü

**Emülatör açılmıyor ama disk yeterli**
BIOS'ta sanallaştırma kapalı olabilir. `Tanıla` düğmesi durumu raporlar; `Hızlandırmayı Aç` ardından yeniden başlatma gerekir.

**Güvenlik Duvarı düğmesi işe yaramıyor**
Kurallar `netsh advfirewall` ile yazılır ve yönetici izni ister. UAC penceresini reddettiyseniz kural eklenmez; düğmeye tekrar basıp onaylayın.

## Bilinen sınırlar

- **Guard bir antivirüs değildir.** İmza veritabanı ve bulut taraması yoktur; risk puanı manifest izinlerine ve kara listeye dayanan sezgisel bir değerlendirmedir. Yeni/özel yazılmış zararlıyı kaçırabilir.
- APK **imzası doğrulanmaz**, yalnızca imza blokunun varlığı raporlanır.
- Emülatörün kendisi (QEMU) bir sanal makinedir; ağ kilidi ve firewall kuralları bu katmanı korur, uygulama içi zafiyetleri kapatmaz.
- Emülatör bu deponun CI'sında çalıştırılmaz (KVM gerekir); GitHub Actions yalnızca **derleme** yapar.
- Windows uygulaması imzasız dağıtılır; SmartScreen uyarısı beklenir.
