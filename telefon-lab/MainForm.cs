namespace TelefonLab;

public sealed class MainForm : Form
{
    private readonly AndroidEngine _engine;
    private readonly TextBox _log = new();
    private readonly TextBox _shellCommand = new();
    private readonly ComboBox _versionBox = new();
    private readonly Label _status = new();
    private readonly Button _setupButton = new();
    private readonly List<Control> _actionControls = [];
    private bool _busy;

    public MainForm()
    {
        _engine = new AndroidEngine(Log);
        Text = "TelefonLab — Android Telefon";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(900, 650);
        Size = new Size(1040, 760);
        BackColor = Color.FromArgb(17, 24, 39);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10F);
        AllowDrop = true;
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(20),
            ColumnCount = 1,
            RowCount = 7,
            BackColor = BackColor
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        Controls.Add(root);

        var heading = new Label
        {
            Text = "TELEFONLAB",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 23F, FontStyle.Bold),
            ForeColor = Color.FromArgb(96, 165, 250),
            TextAlign = ContentAlignment.MiddleLeft
        };
        root.Controls.Add(heading, 0, 0);

        var versionPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            BackColor = BackColor
        };
        versionPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        versionPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 215));
        versionPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var versionLabel = new Label
        {
            Text = "Android sürümü:",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(191, 219, 254)
        };
        _versionBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _versionBox.FlatStyle = FlatStyle.Flat;
        _versionBox.BackColor = Color.FromArgb(31, 41, 55);
        _versionBox.ForeColor = Color.White;
        _versionBox.Dock = DockStyle.Fill;
        _versionBox.DrawMode = DrawMode.OwnerDrawFixed;
        _versionBox.ItemHeight = 22;
        _versionBox.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            using var background = new SolidBrush(selected
                ? Color.FromArgb(37, 99, 235)
                : Color.FromArgb(31, 41, 55));
            e.Graphics.FillRectangle(background, e.Bounds);
            TextRenderer.DrawText(e.Graphics,
                _versionBox.Items[e.Index]?.ToString() ?? string.Empty,
                _versionBox.Font, e.Bounds, Color.White,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        };
        foreach (var version in AndroidEngine.Versions) _versionBox.Items.Add(version.Label);
        var selectedIndex = 0;
        for (var i = 0; i < AndroidEngine.Versions.Count; i++)
        {
            if (AndroidEngine.Versions[i].ApiPrefix != _engine.SelectedVersion.ApiPrefix) continue;
            selectedIndex = i;
            break;
        }
        _versionBox.SelectedIndex = selectedIndex;
        _versionBox.SelectedIndexChanged += (_, _) =>
        {
            if (_versionBox.SelectedIndex < 0) return;
            _engine.SelectVersion(AndroidEngine.Versions[_versionBox.SelectedIndex]);
            Log("Android sürümü seçildi: " + _engine.SelectedVersion.Label +
                ". Kurmak için 'Telefonu Kur' düğmesine bas; sanal telefon bu sürümle yeniden oluşturulur ve emülatör verileri silinir.");
            RefreshStatus();
        };
        var versionHint = new Label
        {
            Text = "Sürüm değiştirilirse sistem imajı yeniden indirilir; sanal telefondaki veriler sıfırlanır.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(156, 163, 175)
        };
        versionPanel.Controls.Add(versionLabel, 0, 0);
        versionPanel.Controls.Add(_versionBox, 1, 0);
        versionPanel.Controls.Add(versionHint, 2, 0);
        root.Controls.Add(versionPanel, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.FromArgb(24, 34, 53),
            Padding = new Padding(8)
        };
        root.Controls.Add(buttons, 0, 2);

        _setupButton.Text = "1 · Telefonu Kur";
        AddButton(buttons, _setupButton, async () =>
            await RunOperationAsync("Android telefon kuruluyor…", _engine.SetupAsync));
        AddButton(buttons, CreateButton("2 · Telefonu Başlat"), async () =>
            await RunOperationAsync("Telefon açılıyor…", _engine.StartPhoneAsync));
        AddButton(buttons, CreateButton("Durdur"), async () =>
            await RunOperationAsync("Telefon kapatılıyor…", _engine.StopPhoneAsync));
        AddButton(buttons, CreateButton("APK Kur"), async () => await InstallApkAsync());
        AddButton(buttons, CreateButton("APK Tara"), async () => await ScanApkAsync());
        AddButton(buttons, CreateButton("Ağ Kilidi"), async () => await ToggleNetworkLockAsync());
        AddButton(buttons, CreateButton("Güvenlik Duvarı"), async () => await ToggleFirewallAsync());
        AddButton(buttons, CreateButton("TelefonLab OS Kur"), async () =>
            await RunOperationAsync("TelefonLab OS kuruluyor…", _engine.InstallTelefonLabOsAsync));
        AddButton(buttons, CreateButton("OS'u Aç"), async () =>
            await RunOperationAsync("TelefonLab OS açılıyor…", _engine.OpenTelefonLabOsAsync));
        AddButton(buttons, CreateButton("Ekran Görüntüsü"), async () => await SaveScreenshotAsync());
        AddButton(buttons, CreateButton("Uygulamalar"), async () =>
            await RunOperationAsync("Uygulamalar okunuyor…", _engine.ListPackagesAsync));
        AddButton(buttons, CreateButton("Cihaz Bilgisi"), async () =>
            await RunOperationAsync("Cihaz bilgisi okunuyor…", _engine.ShowDeviceInfoAsync));
        AddButton(buttons, CreateButton("Tanıla"), async () =>
            await RunOperationAsync("Tanılama çalışıyor…", _engine.DiagnoseAsync));
        AddButton(buttons, CreateButton("Hızlandırmayı Aç"), () =>
        {
            _engine.EnableAcceleration();
            Log("Windows Hypervisor Platform komutu yönetici penceresinde çalıştırıldı. İşlem bitince PC'yi yeniden başlat.");
        });

        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.ForeColor = Color.FromArgb(191, 219, 254);
        root.Controls.Add(_status, 0, 3);

        var shellPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            BackColor = BackColor
        };
        shellPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        shellPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shellPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 135));
        var shellLabel = new Label
        {
            Text = "ADB Shell komutu:",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _shellCommand.Dock = DockStyle.Fill;
        _shellCommand.BackColor = Color.FromArgb(31, 41, 55);
        _shellCommand.ForeColor = Color.White;
        _shellCommand.PlaceholderText = "Örnek: getprop ro.product.model";
        var shellButton = CreateButton("Komutu Çalıştır");
        shellButton.Dock = DockStyle.Fill;
        shellButton.Click += async (_, _) => await RunShellAsync();
        _actionControls.Add(shellButton);
        shellPanel.Controls.Add(shellLabel, 0, 0);
        shellPanel.Controls.Add(_shellCommand, 1, 0);
        shellPanel.Controls.Add(shellButton, 2, 0);
        root.Controls.Add(shellPanel, 0, 4);

        _log.Dock = DockStyle.Fill;
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.BackColor = Color.FromArgb(3, 7, 18);
        _log.ForeColor = Color.FromArgb(209, 250, 229);
        _log.Font = new Font("Consolas", 9.5F);
        root.Controls.Add(_log, 0, 5);

        var footer = new Label
        {
            Text = "APK dosyasını bu pencereye de bırakabilirsin. Telefon verileri %LOCALAPPDATA%\\TelefonLab altında tutulur.",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(156, 163, 175),
            TextAlign = ContentAlignment.MiddleLeft
        };
        root.Controls.Add(footer, 0, 6);

        Shown += (_, _) => RefreshStatus();
        Log("TelefonLab hazır. İlk kullanımda 'Telefonu Kur' düğmesine bas; indirme birkaç GB olabilir.");
        RefreshStatus();
    }

    private static Button CreateButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MinimumSize = new Size(120, 38),
        Margin = new Padding(5),
        Padding = new Padding(9, 3, 9, 3),
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(37, 99, 235),
        ForeColor = Color.White,
        Cursor = Cursors.Hand
    };

    private void AddButton(FlowLayoutPanel panel, Button button, Action action)
    {
        button.Click += (_, _) => action();
        panel.Controls.Add(button);
        _actionControls.Add(button);
    }

    private void AddButton(FlowLayoutPanel panel, Button button, Func<Task> action)
    {
        button.Click += async (_, _) => await action();
        panel.Controls.Add(button);
        _actionControls.Add(button);
    }

    private async Task RunOperationAsync(string message, Func<Task> operation)
    {
        if (_busy) return;
        SetBusy(true, message);
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            Log("HATA: " + ex.Message);
            MessageBox.Show(this, ex.Message, "TelefonLab", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private async Task InstallApkAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Kurulacak APK dosyasını seç",
            Filter = "Android uygulaması (*.apk)|*.apk",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await InstallApkAsync(dialog.FileName);
    }

    private async Task InstallApkAsync(string path)
    {
        await RunOperationAsync("APK taranıyor ve kuruluyor…", async () => await ScanAndInstallAsync(path));
    }

    private async Task ScanApkAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Taranacak APK dosyasını seç",
            Filter = "Android uygulaması (*.apk)|*.apk",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await RunOperationAsync("APK taranıyor…", async () => await ScanAndInstallAsync(dialog.FileName));
    }

    /// <summary>APK'yı kurmadan önce TelefonLab Guard ile tarar; riskli ise kurmaz.</summary>
    private async Task ScanAndInstallAsync(string path)
    {
        ApkReport report;
        try
        {
            report = await Task.Run(() => SecurityGuard.Scan(path, _engine.BlocklistPath));
        }
        catch (Exception ex)
        {
            Log("Güvenlik taraması yapılamadı: " + ex.Message);
            MessageBox.Show(this, "APK taranamadı, güvenlik nedeniyle kurulmadı:\n" + ex.Message,
                "TelefonLab Guard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Log($"Guard: {Path.GetFileName(path)} → {report.Verdict} (risk puanı {report.Score})");
        foreach (var finding in report.Findings) Log($"  [{finding.Level}] {finding.Text}");

        if (report.Blocked)
        {
            MessageBox.Show(this, SecurityGuard.FormatReport(report) +
                "\nBu dosya kurulmadı. Kara listeye eklemek/çıkarmak için:\n" + _engine.BlocklistPath,
                "TelefonLab Guard — kurulum engellendi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var answer = MessageBox.Show(this, SecurityGuard.FormatReport(report) +
            "\n\nBu APK'yı sanal telefona kurmak istiyor musun?",
            "TelefonLab Guard — tarama sonucu", MessageBoxButtons.YesNo,
            report.Score >= 3 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        if (answer != DialogResult.Yes)
        {
            Log("Kurulum kullanıcı tarafından iptal edildi.");
            return;
        }
        await _engine.InstallApkAsync(path);
    }

    private async Task ToggleNetworkLockAsync()
    {
        var locked = await _engine.IsGuestNetworkLockedAsync();
        if (locked == null)
        {
            MessageBox.Show(this, "Telefon çalışmıyor. Önce 'Telefonu Başlat' düğmesine bas.",
                "TelefonLab Guard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var target = !locked.Value;
        await RunOperationAsync(target ? "Ağ kilidi açılıyor…" : "Ağ kilidi kaldırılıyor…",
            async () => await _engine.SetGuestNetworkLockedAsync(target));
    }

    private async Task ToggleFirewallAsync()
    {
        var state = await Task.Run(SecurityGuard.GetFirewallState);
        if (state.EmulatorBlocked)
        {
            var remove = MessageBox.Show(this,
                "TelefonLab Guard güvenlik duvarı kuralları etkin: emülatörün ağ erişimi kapalı.\n\nKuralları kaldırmak ister misin?",
                "TelefonLab Guard", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (remove != DialogResult.Yes) return;
            await RunOperationAsync("Güvenlik duvarı kaldırılıyor…",
                async () => await SecurityGuard.RemoveFirewallAsync(Log));
            return;
        }

        var apply = MessageBox.Show(this,
            "Emülatörün internet ve yerel ağ erişimi Windows güvenlik duvarıyla engellenecek.\n" +
            "Yönetici izni istenir. Play Store ve güncellemeler çalışmaz.\n\nKurulsun mu?",
            "TelefonLab Guard", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (apply != DialogResult.Yes) return;
        await RunOperationAsync("Güvenlik duvarı kuruluyor…",
            async () => await SecurityGuard.ApplyFirewallAsync(_engine.Sdk, Log));
    }

    private async Task SaveScreenshotAsync()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Ekran görüntüsünü kaydet",
            Filter = "PNG görüntüsü (*.png)|*.png",
            FileName = $"TelefonLab-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await RunOperationAsync("Ekran görüntüsü alınıyor…", async () =>
            await _engine.SaveScreenshotAsync(dialog.FileName));
    }

    private async Task RunShellAsync()
    {
        var command = _shellCommand.Text.Trim();
        if (command.Length == 0) return;
        await RunOperationAsync("ADB komutu çalıştırılıyor…", async () =>
            await _engine.ShellAsync(command));
    }

    private void SetBusy(bool busy, string? message)
    {
        _busy = busy;
        foreach (var control in _actionControls) control.Enabled = !busy;
        _shellCommand.Enabled = !busy;
        _versionBox.Enabled = !busy;
        UseWaitCursor = busy;
        if (message != null) _status.Text = message;
        else RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (_busy) return;
        _setupButton.Text = _engine.IsReady ? "Kurulumu Onar" : "1 · Telefonu Kur";
        _status.Text = _engine.IsReady
            ? $"Telefon kurulu ({_engine.SelectedVersion.Label}) · APK kurmak için önce telefonu başlat · ADB kontrolü hazır"
            : $"Kurulum gerekli ({_engine.SelectedVersion.Label}) · En az 25 GB boş disk alanı ve internet bağlantısı önerilir";
    }

    private void Log(string message)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => Log(message));
            return;
        }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (_busy || e.Data?.GetData(DataFormats.FileDrop) is not string[] files) return;
        var apk = files.FirstOrDefault(path => path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase));
        if (apk != null) await InstallApkAsync(apk);
    }
}
