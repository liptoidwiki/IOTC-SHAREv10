using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Collections.Concurrent;
using IOTC_Share.Storage;
using IOTC_Share.Security;
using IOTC_Share.Network;
using IOTC_Share.Services;

namespace IOTC_Share.Forms;

public sealed class MainForm : Form
{
    private readonly AppSettings _settings = SettingsStore.Load();
    private readonly TextBox _ip = new(), _port = new(), _receive = new(), _deviceName = new();
    private readonly Button _languageButton = new() { Text = "EN / AR" };
    private readonly ListBox _queue = new(), _devices = new(), _managedDevices = new();
    private readonly List<string> _selectedPaths = new();
    private bool _folderSelected;
    private readonly ProgressBar _progress = new();
    private readonly ListBox _activity = new();
    private readonly Label _status = new(), _speed = new(), _eta = new();
    private Button? _pauseButton;
    private readonly CheckBox _dark = new() { Text = "الوضع الداكن" };
    private readonly CheckBox _compress = new() { Text = "ضغط الملفات في ZIP قبل الإرسال (قد يزيد الوقت)" };
    private readonly NotifyIcon _tray = new();
    private readonly IncomingFilesForm _incomingWindow = new();
    private TcpListener? _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _incomingGate = new(1, 1);
    private CancellationTokenSource? _activeTransfer;
    private bool _allowClose;
    private bool _isPaused;
    private TaskCompletionSource _resumeSignal = CompletedSignal();
    private static TaskCompletionSource CompletedSignal() { var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); t.SetResult(); return t; }
    private long _lastBytes;
    private DateTime _lastSample = DateTime.UtcNow;
    private static readonly ConcurrentDictionary<string, (int Count, DateTime BlockedUntil)> PairingFailures = new();

    public MainForm()
    {
        Text = "مشاركة الملفات - IOTC"; Size = new Size(900, 700); MinimumSize = new Size(820, 620);
        StartPosition = FormStartPosition.CenterScreen; AllowDrop = true; RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
        _receive.Text = _settings.ReceiveFolder;
        BuildUi(); ApplyTheme(); LoadDevices();
        Shown += async (_, _) =>
        {
            Opacity = 0;
            using var fade = new System.Windows.Forms.Timer { Interval = 15 };
            fade.Tick += (_, _) => { Opacity = Math.Min(1, Opacity + 0.08); if (Opacity >= 1) fade.Stop(); };
            fade.Start();
            await StartServerAsync();
        };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) { _folderSelected |= files.Any(Directory.Exists); _selectedPaths.AddRange(ExpandPaths(files)); RefreshQueue(); } };
        FormClosing += (_, e) =>
        {
            if (!_allowClose && _settings.MinimizeToTray) { e.Cancel = true; Hide(); _tray.Visible = true; return; }
            _stop.Cancel(); _activeTransfer?.Cancel(); _listener?.Stop(); _tray.Visible = false;
            _settings.PeerIps = _settings.PeerIps.Distinct().ToArray(); SettingsStore.Save(_settings);
        };
    }

    private void BuildUi()
    {
        Text = "مشاركة الملفات - IOTC Share";
        Size = new Size(1050, 780); MinimumSize = new Size(900, 680);
        StartPosition = FormStartPosition.CenterScreen; AllowDrop = true;
        RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
        Font = new Font("Segoe UI", 11F);

        var pages = new TabControl { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12F, FontStyle.Bold), Padding = new Point(18, 8) };
        var sendPage = MakePage("إرسال الملفات  ↗");
        var devicesPage = MakePage("الأجهزة  ▣");
        var receivePage = MakePage("الاستلام  ↓");
        var monitorPage = MakePage("المراقبة  ◷");
        var settingsPage = MakePage("الإعدادات  ⚙");
        var aboutPage = MakePage("حول البرنامج  ⓘ");
        pages.TabPages.AddRange(new[] { sendPage, devicesPage, receivePage, monitorPage, settingsPage, aboutPage });
        Controls.Add(pages);

        var send = MakeStack(sendPage);
        AddHeading(send, "إرسال الملفات", "١. اختر الجهاز من القائمة  ٢. اختر الملفات  ٣. اضغط إرسال");
        AddCaption(send, "اضغط على اسم الجهاز لتحديده. يمكنك تحديد أكثر من جهاز بالضغط مع Ctrl.");
        _devices.SelectionMode = SelectionMode.MultiExtended;
        _devices.HorizontalScrollbar = true; _devices.Font = new Font("Segoe UI", 13F);
        _devices.Height = 190; _devices.Width = 850;
        _devices.SelectedIndexChanged += (_, _) => SetStatus(_devices.SelectedItems.Count == 0 ? "لم يتم اختيار جهاز." : $"تم تحديد {_devices.SelectedItems.Count} جهاز.");
        send.Controls.Add(_devices);
        var fileButtons = MakeRow();
        var selectFiles = MakeButton("📄  اختيار ملفات", 0, 0, 190, 52); selectFiles.Click += (_, _) => ChooseFiles();
        var selectFolder = MakeButton("📁  اختيار مجلد", 0, 0, 190, 52); selectFolder.Click += (_, _) => ChooseFolder();
        var clear = MakeButton("مسح القائمة", 0, 0, 140, 52); clear.Click += (_, _) => { _selectedPaths.Clear(); _folderSelected = false; RefreshQueue(); };
        fileButtons.Controls.AddRange(new Control[] { selectFiles, selectFolder, clear }); send.Controls.Add(fileButtons);
        _queue.Font = new Font("Segoe UI", 11F); _queue.Width = 850; _queue.Height = 150; _queue.HorizontalScrollbar = true;
        var count = new Label { Text = "لم يتم اختيار ملفات", AutoSize = true, Padding = new Padding(4), ForeColor = Color.Gray };
        _queue.Tag = count; send.Controls.Add(count); send.Controls.Add(_queue);
        _compress.AutoSize = true; _compress.Font = new Font("Segoe UI", 11F); send.Controls.Add(_compress);
        var sendButton = MakeButton("إرسال الملفات الآن", 0, 0, 850, 64);
        sendButton.Font = new Font("Segoe UI", 17F, FontStyle.Bold); sendButton.BackColor = Color.FromArgb(0, 120, 215); sendButton.ForeColor = Color.White;
        sendButton.Click += async (_, _) => await SendSelectedAsync(); send.Controls.Add(sendButton);

        var devices = MakeStack(devicesPage);
        AddHeading(devices, "إدارة الأجهزة", "أضف الجهاز الذي تريد الإرسال إليه باستخدام عنوانه والمنفذ.");
        AddCaption(devices, "لن تتم إضافة الأجهزة المكتشفة تلقائياً؛ يجب تأكيد إضافتها بنفسك.");
        AddCaption(devices, "عنوان IP"); _ip.Width = 420; _ip.Height = 38; _ip.Font = new Font("Segoe UI", 13F); _ip.PlaceholderText = "مثال: 100.x.x.x";
        if (_settings.PeerIps.Length > 0) _ip.Text = _settings.PeerIps[0]; devices.Controls.Add(_ip);
        AddCaption(devices, "المنفذ"); _port.Width = 420; _port.Height = 38; _port.Font = new Font("Segoe UI", 13F); _port.Text = _settings.Port.ToString(); devices.Controls.Add(_port);
        _managedDevices.SelectionMode = SelectionMode.MultiExtended; _managedDevices.HorizontalScrollbar = true; _managedDevices.Width = 850; _managedDevices.Height = 190; _managedDevices.Font = new Font("Segoe UI", 11F);
        devices.Controls.Add(_managedDevices);
        AddCaption(devices, "اسم الجهاز"); _deviceName.Width = 420; _deviceName.Height = 38; _deviceName.Font = new Font("Segoe UI", 13F); _deviceName.Text = Environment.MachineName; devices.Controls.Add(_deviceName);
        var deviceButtons = MakeRow();
        var add = MakeButton("＋ إضافة جهاز", 0, 0, 190, 50); add.Click += (_, _) => SavePeer();
        var refresh = MakeButton("البحث عن الأجهزة", 0, 0, 220, 50); refresh.Click += async (_, _) => await DiscoverTailscaleDevicesAsync();
        var remove = MakeButton("حذف الجهاز المحدد", 0, 0, 220, 50); remove.Click += (_, _) => RemoveDevice();
        var block = MakeButton("حظر الجهاز المحدد", 0, 0, 190, 50); block.Click += (_, _) => BlockSelectedDevices();
        var unblock = MakeButton("إلغاء حظر المحدد", 0, 0, 190, 50); unblock.Click += (_, _) => UnblockSelectedDevices();
        var saveDevicePath = MakeButton("مجلد استلام لهذا الجهاز", 0, 0, 230, 50); saveDevicePath.Click += (_, _) => BrowseSelectedDeviceFolder();
        deviceButtons.Controls.AddRange(new Control[] { add, refresh, remove, block, unblock, saveDevicePath }); devices.Controls.Add(deviceButtons);
        AddCaption(devices, "الحظر يستخدم SHA-256 لعنوان Tailscale المخزن. هذا تجزئة للعنوان وليس هوية تشفيرية ثابتة للجهاز.");

        var receive = MakeStack(receivePage);
        AddHeading(receive, "استلام الملفات", "عند وصول طلب جديد ستظهر نافذة قبول أو رفض.");
        var incoming = MakeButton("طلبات الاستلام وسجلها", 0, 0, 500, 58); incoming.Click += (_, _) => _incomingWindow.Show(this);
        var downloads = MakeButton("فتح مجلد الملفات المستلمة", 0, 0, 500, 58); downloads.Click += (_, _) => OpenReceiveFolder();
        receive.Controls.Add(incoming); receive.Controls.Add(downloads);
        _receive.Text = _settings.ReceiveFolder;
        AddCaption(receive, "مكان حفظ الملفات:"); var receivePath = new Label { Text = _settings.ReceiveFolder, AutoSize = true, MaximumSize = new Size(820, 0) }; receive.Controls.Add(receivePath);

        var monitor = MakeStack(monitorPage);
        AddHeading(monitor, "لوحة المراقبة", "تابع تقدم النقل والسرعة وحالة الأجهزة.");
        _progress.Width = 850; _progress.Height = 28; monitor.Controls.Add(_progress);
        _speed.Font = new Font("Segoe UI", 14F, FontStyle.Bold); _eta.Font = new Font("Segoe UI", 14F, FontStyle.Bold);
        monitor.Controls.Add(_speed); monitor.Controls.Add(_eta);
        _status.AutoSize = true; _status.MaximumSize = new Size(850, 0); _status.Text = "جاهز لاستقبال وإرسال الملفات."; monitor.Controls.Add(_status);
        _activity.Width = 850; _activity.Height = 300; _activity.Font = new Font("Segoe UI", 10F); monitor.Controls.Add(_activity);
        var transferControls = MakeRow();
        var pause = MakeButton("إيقاف مؤقت", 0, 0, 190, 50);
        _pauseButton = pause;
        pause.Click += (_, _) =>
        {
            if (_activeTransfer is null) return;
            if (!_isPaused) { _isPaused = true; _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); pause.Text = "استكمال النقل"; SetStatus("النقل متوقف مؤقتاً."); }
            else { _isPaused = false; _resumeSignal.TrySetResult(); pause.Text = "إيقاف مؤقت"; SetStatus("تم استكمال النقل."); }
        };
        var cancel = MakeButton("إلغاء النقل الحالي", 0, 0, 240, 50); cancel.Click += (_, _) => { _activeTransfer?.Cancel(); SetStatus("تم طلب إلغاء النقل."); };
        transferControls.Controls.AddRange(new Control[] { pause, cancel }); monitor.Controls.Add(transferControls);

        var settings = MakeStack(settingsPage);
        AddHeading(settings, "الإعدادات", "إعدادات واضحة وبسيطة.");
        var pairing = MakeButton("🔐 تعيين رمز الاقتران (PIN)", 0, 0, 380, 54);
        pairing.Click += (_, _) => ConfigurePairingSecret();
        settings.Controls.Add(pairing);
        AddCaption(settings, string.IsNullOrEmpty(_settings.PairingKeyVerifier) ? "لم يتم تعيين رمز اقتران بعد؛ الأجهزة الجديدة لن تتمكن من الاتصال." : "رمز الاقتران مضبوط. شاركه فقط مع الأجهزة التي تريد السماح لها.");
        _dark.Checked = _settings.DarkMode; _dark.AutoSize = true; _dark.Font = new Font("Segoe UI", 12F);
        _dark.CheckedChanged += (_, _) => { _settings.DarkMode = _dark.Checked; ApplyTheme(); SettingsStore.Save(_settings); }; settings.Controls.Add(_dark);
        var chooseReceive = MakeButton("اختيار مجلد التنزيلات", 0, 0, 320, 52); chooseReceive.Click += (_, _) => { BrowseReceive(); receivePath.Text = _settings.ReceiveFolder; }; settings.Controls.Add(chooseReceive);
        var history = MakeButton("سجل النقل والتقارير", 0, 0, 320, 52); history.Click += (_, _) => new HistoryDashboardForm().Show(this); settings.Controls.Add(history);
        var tools = MakeButton("إعدادات متقدمة", 0, 0, 320, 52); tools.Click += (_, _) => new ToolsForm(_settings).Show(this); settings.Controls.Add(tools);
        var notify = new CheckBox { Text = "تفعيل إشعارات Windows", AutoSize = true, Checked = _settings.NotificationsEnabled };
        notify.CheckedChanged += (_, _) => { _settings.NotificationsEnabled = notify.Checked; SettingsStore.Save(_settings); }; settings.Controls.Add(notify);
        var copyIp = MakeButton("نسخ Tailscale IP", 0, 0, 320, 48); copyIp.Click += (_, _) => CopyTailscaleIp(); settings.Controls.Add(copyIp);
        var diagnostics = MakeButton("تشخيص الاتصال والإعدادات", 0, 0, 320, 48); diagnostics.Click += async (_, _) => await RunDiagnosticsAsync(); settings.Controls.Add(diagnostics);
        var defaults = MakeButton("استعادة الإعدادات الافتراضية", 0, 0, 320, 48); defaults.Click += (_, _) => RestoreDefaults(); settings.Controls.Add(defaults);
        _languageButton.Width = 180; _languageButton.Height = 48; _languageButton.Text = _settings.Language == "Arabic" ? "EN / AR" : "العربية / English"; _languageButton.Click += (_, _) => ToggleLanguage(); settings.Controls.Add(_languageButton);
        var about = MakeStack(aboutPage);
        AddHeading(about, "IOTC Share", "مشاركة الملفات عبر شبكة Tailscale");
        AddCaption(about, "Programmer: liptoid");
        AddCaption(about, "Usage: C# / .NET 8 / Windows Forms");
        AddCaption(about, "Version: V10 development build");
        AddCaption(about, "Security: PIN pairing, SHA-256 file integrity, and optional trusted-device approval.");

        ApplyLanguage();

        _tray.Icon = SystemIcons.Application; _tray.Text = "مشاركة الملفات";
        _tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; _tray.Visible = false; };
        var menu = new ContextMenuStrip();
        menu.Items.Add("فتح البرنامج", null, (_, _) => { Show(); WindowState = FormWindowState.Normal; _tray.Visible = false; });
        menu.Items.Add("إغلاق", null, (_, _) => { _allowClose = true; Close(); }); _tray.ContextMenuStrip = menu;
    }

    private static TabPage MakePage(string title) => new(title) { BackColor = Color.FromArgb(243, 246, 251), Padding = new Padding(18) };
    private static FlowLayoutPanel MakeStack(Control parent)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(24), BackColor = Color.FromArgb(243, 246, 251) };
        parent.Controls.Add(panel); return panel;
    }
    private static FlowLayoutPanel MakeRow() => new() { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, 8, 0, 8) };
    private static void AddHeading(Control parent, string title, string subtitle)
    {
        parent.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI", 23F, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) });
        parent.Controls.Add(new Label { Text = subtitle, AutoSize = true, ForeColor = Color.Gray, Font = new Font("Segoe UI", 11F), Margin = new Padding(0, 0, 0, 14) });
    }
    private static void AddCaption(Control parent, string text) => parent.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = Color.Gray, Font = new Font("Segoe UI", 10.5F), Margin = new Padding(0, 8, 0, 5) });
    private Button MakeButton(string text, int x, int y, int w, int h) => new() { Text = text, Location = new Point(x, y), Size = new Size(w, h), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 12F, FontStyle.Bold), Margin = new Padding(4), Cursor = Cursors.Hand };
    private void ApplyTheme()
    {
        var bg = _settings.DarkMode ? Color.FromArgb(30, 34, 42) : Color.FromArgb(243, 246, 251);
        var fg = _settings.DarkMode ? Color.Gainsboro : Color.FromArgb(30, 35, 45);
        BackColor = bg; ForeColor = fg;
        foreach (Control c in Controls) ApplyThemeRecursive(c, bg, fg);
    }
    private static void ApplyThemeRecursive(Control parent, Color bg, Color fg)
    {
        foreach (Control c in parent.Controls)
        {
            c.ForeColor = fg;
            if (c is TextBox or ListBox) c.BackColor = bg == Color.FromArgb(30, 34, 42) ? Color.FromArgb(45, 50, 60) : Color.White;
            else if (c is Button) c.BackColor = bg == Color.FromArgb(30, 34, 42) ? Color.FromArgb(55, 62, 75) : Color.White;
            else c.BackColor = bg;
            ApplyThemeRecursive(c, bg, fg);
        }
    }

    private void SavePeer()
    {
        if (!IPAddress.TryParse(_ip.Text.Trim(), out var addr) || addr.AddressFamily != AddressFamily.InterNetwork || !IsTailscaleIp(addr) || !int.TryParse(_port.Text, out int p) || p is < 1024 or > 65535)
        { MessageBox.Show("أدخل عنوان Tailscale صحيحاً والمنفذ بين 1024 و65535."); return; }
        _settings.Port = p; _settings.PeerIps = _settings.PeerIps.Append(addr.ToString()).Distinct().ToArray();
        _settings.DeviceNames[addr.ToString()] = string.IsNullOrWhiteSpace(_deviceName.Text) ? addr.ToString() : _deviceName.Text.Trim();
        SettingsStore.Save(_settings); LoadDevices(); SetStatus("تمت إضافة الجهاز.");
    }

    private async Task StartServerAsync()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, _settings.Port); _listener.Start();
            SetStatus($"البرنامج يستقبل الاتصالات على المنفذ {_settings.Port}. تأكد من اتصال الجهازين بنفس شبكة Tailscale.");
            while (!_stop.IsCancellationRequested) { var client = await _listener.AcceptTcpClientAsync(_stop.Token); _ = Task.Run(() => HandleIncomingAsync(client, _stop.Token)); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetStatus("تعذر تشغيل خدمة الاستقبال: " + ex.Message); }
    }

    private async Task HandleIncomingAsync(TcpClient client, CancellationToken token)
    {
        await _incomingGate.WaitAsync(token);
        client.ReceiveBufferSize = 4 * 1024 * 1024; client.SendBufferSize = 4 * 1024 * 1024; client.NoDelay = true;
        string ip = ((IPEndPoint?)client.Client.RemoteEndPoint)?.Address.ToString() ?? "unknown";
        string name = _settings.DeviceNames.GetValueOrDefault(ip, ip);
        string? temp = null;
        try
        {
            if (!IPAddress.TryParse(ip, out var remoteIp) || !IsTailscaleIp(remoteIp)) throw new UnauthorizedAccessException("تم رفض اتصال غير تابع لشبكة Tailscale.");
            // Tailscale already encrypts traffic between devices (WireGuard).
            // Use the TCP stream directly; application-level TLS is disabled in this build.
            Stream stream = client.GetStream();
            bool trustedPeer = _settings.TrustedIps.Contains(ip);
            bool manuallyBlocked = _settings.BlockedIpHashes.Contains(HashIp(ip), StringComparer.OrdinalIgnoreCase);
            bool temporarilyBlocked = PairingFailures.TryGetValue(ip, out var failureState) && failureState.BlockedUntil > DateTime.UtcNow;
            bool blocked = manuallyBlocked || temporarilyBlocked;
            byte authStatus = await TransferProtocol.AuthenticateIncomingAsync(stream, trustedPeer, blocked, _settings.PairingKeyVerifier, _settings.PairingSaltBase64, token);
            await stream.WriteAsync(new[] { authStatus }, token);
            if (authStatus != 1)
            {
                if (manuallyBlocked)
                {
                    _incomingWindow.AddRequest("(connection)", name, ip, 0, "محظور - محاولة اتصال");
                    AddActivity($"محاولة اتصال من جهاز محظور: {name} ({ip})");
                    NotifyUser("محاولة اتصال محظورة", $"حاول {name} الاتصال رغم أنه محظور.", ToolTipIcon.Warning);
                    TransferHistory.Add(new(DateTime.Now, "Incoming", "(connection)", 0, name, ip, "Blocked", "Blocked IP hash matched"));
                    throw new UnauthorizedAccessException("تم حظرك من هذا الجهاز.");
                }
                if (!temporarilyBlocked)
                {
                    var old = PairingFailures.GetValueOrDefault(ip);
                    int attempts = old.Count + 1;
                    PairingFailures[ip] = attempts >= 5 ? (attempts, DateTime.UtcNow.AddMinutes(10)) : (attempts, DateTime.MinValue);
                }
                throw new UnauthorizedAccessException(temporarilyBlocked ? "تم إيقاف محاولات هذا الجهاز مؤقتاً." : "تم رفض الاتصال: رمز الاقتران غير صحيح أو الجهاز غير موثوق.");
            }
            PairingFailures.TryRemove(ip, out _);
            var h = await TransferProtocol.ReadHeaderAsync(stream, token);
            _incomingWindow.AddRequest(h.Name, name, ip, h.Length, "بانتظار الموافقة");
            NotifyUser("طلب استلام جديد", $"{name} يريد إرسال {h.Name}.", ToolTipIcon.Info);
            if (h.Length > _settings.MaxFileSizeMb * 1024L * 1024L) throw new InvalidDataException("حجم الملف أكبر من الحد المسموح.");
            if (_settings.AllowedExtensions.Length > 0 && !_settings.AllowedExtensions.Contains(Path.GetExtension(h.Name), StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("نوع الملف غير مسموح.");
            int decision;
            if (_settings.AutoAcceptTrusted && _settings.TrustedIps.Contains(ip)) decision = 1;
            else decision = await AskIncomingAsync(h.Name, h.Length, name, ip, token);
            bool accepted = decision > 0;
            if (decision == 2)
            {
                _settings.PeerIps = _settings.PeerIps.Append(ip).Distinct().ToArray();
                _settings.TrustedIps = _settings.TrustedIps.Append(ip).Distinct().ToArray();
                _settings.DeviceNames[ip] = name;
                SettingsStore.Save(_settings);
                UI(LoadDevices);
            }
            await stream.WriteAsync(new byte[] { !accepted ? (byte)0 : decision == 2 ? (byte)2 : (byte)1 }, token);
            _incomingWindow.AddRequest(h.Name, name, ip, h.Length, !accepted ? "تم الرفض" : decision == 2 ? "قُبل وأضيف للموثوقة" : "تم القبول");
            if (!accepted) { TransferHistory.Add(new(DateTime.Now, "Incoming", h.Name, h.Length, name, ip, "Rejected")); NotifyUser("تم رفض الطلب", $"تم رفض ملف {h.Name} من {name}.", ToolTipIcon.Warning); return; }
            NotifyUser("تم قبول الطلب", $"بدأ استلام {h.Name} من {name}.", ToolTipIcon.Info);
            string receiveRoot = _settings.DeviceReceiveFolders.GetValueOrDefault(ip, _settings.ReceiveFolder);
            Directory.CreateDirectory(receiveRoot);
            string dest = FileSafety.UniquePath(receiveRoot, h.Name);
            string hashTag = Convert.ToHexString(h.Hash)[..16];
            temp = dest + "." + hashTag + ".partial";
            var progress = new Progress<long>(v => UpdateProgress(v, h.Length));
            await TransferProtocol.ReceiveBodyAsync(stream, temp, h.Length, token, progress);
            try
            {
                var actual = Convert.FromHexString(await HashManager.Sha256Async(temp, token));
                if (!CryptographicOperations.FixedTimeEquals(actual, h.Hash))
                    throw new InvalidDataException("SHA-256 mismatch: received bytes do not match the sender's file.");

                File.Move(temp, dest); temp = null;
                if (Path.GetFileName(dest).StartsWith("IOTC-transfer-", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(dest).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    string baseFolder = Path.GetFileNameWithoutExtension(dest);
                    string extractFolder = Path.Combine(receiveRoot, baseFolder);
                    for (int suffix = 1; Directory.Exists(extractFolder) || File.Exists(extractFolder); suffix++)
                        extractFolder = Path.Combine(receiveRoot, $"{baseFolder} ({suffix})");
                    Directory.CreateDirectory(extractFolder);
                    CompressionService.ExtractArchiveSafely(dest, extractFolder);
                    File.Delete(dest);
                    AddActivity($"تم فك ضغط الملفات إلى: {extractFolder}");
                }
                await stream.WriteAsync(new byte[] { 1 }, token);
                await stream.FlushAsync(token);
            }
            catch (Exception verificationOrExtractError)
            {
                // Always send a negative acknowledgement when the TLS stream is still usable.
                // This prevents the sender from seeing a misleading TLS EOF while waiting for the final ACK.
                try { await stream.WriteAsync(new byte[] { 0 }, token); await stream.FlushAsync(token); } catch { }
                throw new InvalidDataException("استلم الجهاز البيانات لكنه فشل في التحقق أو فك الضغط: " + verificationOrExtractError.Message, verificationOrExtractError);
            }
            TransferHistory.Add(new(DateTime.Now, "Incoming", h.Name, h.Length, name, ip, "Success"));
            _incomingWindow.AddRequest(h.Name, name, ip, h.Length, "تم الاستلام");
            AddActivity($"تم استلام: {h.Name}  ·  {FormatSize(h.Length)}  ·  {name}");
            NotifyUser("اكتمل الاستلام", $"تم استلام {h.Name} والتحقق من سلامته.", ToolTipIcon.Info);
            SetStatus("تم استلام الملف والتحقق من سلامته: " + Path.GetFileName(dest));
        }
        catch (Exception ex)
        {
            // Keep a valid partial file after network interruptions so the next attempt can resume.
            TransferHistory.Add(new(DateTime.Now, "Incoming", "(request)", 0, name, ip, "Failed", ex.Message));
            SetStatus("فشل الاستلام: " + ex.Message);
            NotifyUser("فشل النقل", ex.Message, ToolTipIcon.Error);
        }
        finally { client.Dispose(); _incomingGate.Release(); }
    }

    // 0 = reject, 1 = accept once, 2 = accept and trust this device.
    private async Task<int> AskIncomingAsync(string file, long size, string device, string ip, CancellationToken token)
    {
        var decision = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        UI(() =>
        {
            if (!Visible) { Show(); WindowState = FormWindowState.Normal; }
            Activate();
            AddActivity($"طلب وارد: {file} - {FormatSize(size)} - {device}");
            SetStatus("يوجد طلب لاستلام ملف.");
            using var dialog = new Form
            {
                Text = "طلب استلام ملف", Width = 520, Height = 260, FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false,
                RightToLeft = RightToLeft.Yes, RightToLeftLayout = true
            };
            var info = new Label { Dock = DockStyle.Fill, Padding = new Padding(18), TextAlign = ContentAlignment.MiddleCenter,
                Text = $"الجهاز: {device}\nالملف: {file}\nالحجم: {FormatSize(size)}\nالعنوان: {ip}\n\nهل تريد استلام هذا الملف؟" };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 55, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
            var trust = new Button { Text = "قبول وإضافة للموثوقة", Width = 175, Height = 38, DialogResult = DialogResult.Retry };
            var accept = new Button { Text = "قبول لهذه المرة", Width = 145, Height = 38, DialogResult = DialogResult.Yes };
            var deny = new Button { Text = "رفض", Width = 90, Height = 38, DialogResult = DialogResult.No };
            buttons.Controls.Add(trust); buttons.Controls.Add(accept); buttons.Controls.Add(deny); dialog.Controls.Add(info); dialog.Controls.Add(buttons);
            dialog.AcceptButton = accept; dialog.CancelButton = deny;
            var result = dialog.ShowDialog(this);
            decision.TrySetResult(result == DialogResult.Retry ? 2 : result == DialogResult.Yes ? 1 : 0);
        });
        try { return await decision.Task.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(_settings.RequestTimeoutSeconds, 10, 3600)), token); }
        catch (TimeoutException) { return 0; }
    }

    private void ConfigurePairingSecret()
    {
        using var form = new Form
        {
            Text = "إعداد رمز الاقتران", Width = 470, Height = 245,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true
        };
        var label = new Label
        {
            Dock = DockStyle.Top, Height = 82, Padding = new Padding(14),
            Text = "عيّن PIN من 8 إلى 12 رقماً، أو عبارة سرية من 20 حرفاً على الأقل.\nأدخل الرمز نفسه في الجهاز المرسل.",
            TextAlign = ContentAlignment.MiddleCenter
        };
        var secret = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 14), Margin = new Padding(14) };
        var confirm = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 14), PlaceholderText = "أعد كتابة الرمز" };
        var save = new Button { Text = "حفظ الرمز", Dock = DockStyle.Bottom, Height = 44, DialogResult = DialogResult.OK };
        form.Controls.Add(confirm); form.Controls.Add(secret); form.Controls.Add(label); form.Controls.Add(save);
        form.AcceptButton = save;
        if (form.ShowDialog(this) != DialogResult.OK) return;
        if (!PairingService.IsValidSecret(secret.Text) || !string.Equals(secret.Text, confirm.Text, StringComparison.Ordinal))
        {
            MessageBox.Show("الرمز غير صالح أو التأكيد غير مطابق. PIN يجب أن يكون 8-12 رقماً أو العبارة 20 حرفاً على الأقل.", "رمز غير صالح", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var salt = PairingService.CreateSalt();
        _settings.PairingSaltBase64 = Convert.ToBase64String(salt);
        _settings.PairingKeyVerifier = PairingService.CreateVerifier(secret.Text, salt);
        SettingsStore.Save(_settings);
        MessageBox.Show("تم حفظ رمز الاقتران. أعطِ الرمز للأجهزة التي تريد السماح لها فقط.", "تم الحفظ", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private string? PromptPairingSecret(string target)
    {
        using var form = new Form
        {
            Text = "رمز اقتران الجهاز", Width = 430, Height = 190,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true
        };
        var label = new Label { Dock = DockStyle.Top, Height = 54, TextAlign = ContentAlignment.MiddleCenter, Text = $"أدخل رمز الاقتران الذي عيّنه الجهاز {target}." };
        var input = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 14) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = "متابعة", Width = 110, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "إلغاء", Width = 100, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel); form.Controls.Add(input); form.Controls.Add(label); form.Controls.Add(buttons);
        form.AcceptButton = ok; form.CancelButton = cancel;
        if (form.ShowDialog(this) != DialogResult.OK) return null;
        if (!PairingService.IsValidSecret(input.Text))
        {
            MessageBox.Show("PIN يجب أن يكون 8-12 رقماً أو العبارة السرية 20 حرفاً على الأقل.");
            return null;
        }
        return input.Text;
    }

    private void ChooseFiles()
    {
        using var d = new OpenFileDialog { Multiselect = true, Filter = "كل الملفات (*.*)|*.*", Title = "اختيار الملفات المراد إرسالها" };
        if (d.ShowDialog() == DialogResult.OK) { _selectedPaths.AddRange(d.FileNames); RefreshQueue(); }
    }

    private void ChooseFolder()
    {
        using var d = new FolderBrowserDialog { Description = "اختيار المجلد المراد إرساله" };
        if (d.ShowDialog() != DialogResult.OK) return;
        _folderSelected = true;
        _selectedPaths.AddRange(Directory.GetFiles(d.SelectedPath, "*", SearchOption.AllDirectories));
        RefreshQueue();
    }

    private void RefreshQueue()
    {
        _selectedPaths.RemoveAll(x => !File.Exists(x));
        var unique = _selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _selectedPaths.Clear(); _selectedPaths.AddRange(unique);
        _queue.Items.Clear();
        foreach (var path in _selectedPaths) _queue.Items.Add($"{Path.GetFileName(path)}   ({FormatSize(new FileInfo(path).Length)})");
        if (_queue.Tag is Label count) count.Text = $"{_selectedPaths.Count} ملف محدد";
    }

    private static IEnumerable<string> ExpandPaths(IEnumerable<string> paths) =>
        paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p, "*", SearchOption.AllDirectories) : File.Exists(p) ? new[] { p } : Array.Empty<string>());

    private async Task SendSelectedAsync()
    {
        var targets = _devices.SelectedIndices.Cast<int>()
            .Where(i => i >= 0 && i < _settings.PeerIps.Length)
            .Select(i => _settings.PeerIps[i]).Distinct().ToArray();
        if (targets.Length == 0) { MessageBox.Show("اختر جهازاً واحداً على الأقل من القائمة.", "لم يتم اختيار جهاز"); return; }
        var files = _selectedPaths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) { MessageBox.Show("اختر ملفات أو مجلداً أولاً.", "لم يتم اختيار ملفات"); return; }

        string? temporaryArchive = null;
        bool alreadyCompressedOnly = files.All(IsAlreadyCompressed);
        if ((_compress.Checked && !alreadyCompressedOnly) || _folderSelected)
        {
            try
            {
                temporaryArchive = Path.Combine(Path.GetTempPath(), $"IOTC-transfer-{Guid.NewGuid():N}.zip");
                IOTC_Share.Services.CompressionService.CreateArchive(files, temporaryArchive, System.IO.Compression.CompressionLevel.Optimal);
                files = new[] { temporaryArchive };
            }
            catch (Exception ex) { MessageBox.Show("تعذر ضغط الملفات: " + ex.Message); return; }
        }
        else if (_compress.Checked && alreadyCompressedOnly)
        {
            AddActivity("تم تخطي الضغط لأن الملفات المحددة مضغوطة مسبقاً أو بصيغ مضغوطة.");
        }

        _isPaused = false; _resumeSignal = CompletedSignal();
        if (_pauseButton is not null) _pauseButton.Text = "إيقاف مؤقت";
        _activeTransfer = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        int totalSent = 0;
        try
        {
            foreach (var target in targets)
            {
                if (!IPAddress.TryParse(target, out var ip)) continue;
                bool trustedTarget = _settings.OutgoingTrustedIps.Contains(target);
                string? pairingSecret = trustedTarget ? null : PromptPairingSecret(target);
                if (!trustedTarget && string.IsNullOrEmpty(pairingSecret))
                {
                    AddActivity($"تم إلغاء الإرسال إلى {target}: لم يتم إدخال رمز الاقتران.");
                    continue;
                }
                foreach (var path in files)
                {
                    _activeTransfer.Token.ThrowIfCancellationRequested();
                    var info = new FileInfo(path);
                    if (info.Length > _settings.MaxFileSizeMb * 1024L * 1024L) { AddActivity($"تم تخطي الملف لتجاوز الحجم المسموح: {info.Name}"); continue; }
                    try
                    {
                        using var client = new TcpClient { SendBufferSize = 4 * 1024 * 1024, ReceiveBufferSize = 4 * 1024 * 1024, NoDelay = true };
                        await client.ConnectAsync(ip, _settings.Port, _activeTransfer.Token);
                        var sw = Stopwatch.StartNew(); _lastBytes = 0; _lastSample = DateTime.UtcNow;
                        // Direct TCP stream inside the encrypted Tailscale tunnel; no app TLS.
                        using var networkStream = client.GetStream();
                        bool receiverTrustedSender = await TransferProtocol.SendAsync(networkStream, path,
                            new Progress<long>(v => UpdateProgress(v, info.Length)),
                            _activeTransfer.Token, 0, pairingSecret, WaitIfPausedAsync); // full speed; pause gate is cooperative
                        if (receiverTrustedSender)
                        {
                            _settings.OutgoingTrustedIps = _settings.OutgoingTrustedIps.Append(target).Distinct().ToArray();
                            SettingsStore.Save(_settings);
                        }
                        TransferHistory.Add(new(DateTime.Now, "Outgoing", info.Name, info.Length,
                            _settings.DeviceNames.GetValueOrDefault(target, target), target, "Success"));
                        AddActivity($"تم إرسال {info.Name} إلى {_settings.DeviceNames.GetValueOrDefault(target, target)}");
                        SetStatus($"تم إرسال {info.Name} إلى {_settings.DeviceNames.GetValueOrDefault(target, target)}");
                        NotifyUser("اكتمل الإرسال", $"تم إرسال {info.Name} إلى {_settings.DeviceNames.GetValueOrDefault(target, target)}.", ToolTipIcon.Info);
                        totalSent++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        TransferHistory.Add(new(DateTime.Now, "Outgoing", info.Name, info.Length, target, target, "Failed", ex.Message));
                        AddActivity($"فشل إرسال {info.Name} إلى {target}: {ex.Message}");
                        NotifyUser("فشل الإرسال أو رفضه", $"{info.Name}: {ex.Message}", ToolTipIcon.Warning);
                        if (ex is UnauthorizedAccessException) UI(() => MessageBox.Show(ex.Message, "رفض أو حظر الاتصال", MessageBoxButtons.OK, MessageBoxIcon.Warning));
                    }
                }
            }
            SetStatus($"اكتمل الإرسال. {totalSent} ملف إلى {targets.Length} جهاز/أجهزة.");
        }
        catch (OperationCanceledException) { SetStatus("تم إلغاء النقل."); }
        finally
        {
            _activeTransfer.Dispose(); _activeTransfer = null;
            _isPaused = false; _resumeSignal.TrySetResult();
            if (_pauseButton is not null) UI(() => _pauseButton.Text = "إيقاف مؤقت");
            if (temporaryArchive != null) try { File.Delete(temporaryArchive); } catch { }
        }
    }

    private static bool IsAlreadyCompressed(string file)
    {
        string[] extensions = [".zip", ".rar", ".7z", ".gz", ".bz2", ".xz", ".jpg", ".jpeg", ".png", ".webp", ".mp3", ".mp4", ".mkv", ".mov", ".avi", ".heic"];
        return extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);
    }

    private Task WaitIfPausedAsync(CancellationToken token) => _isPaused ? _resumeSignal.Task.WaitAsync(token) : Task.CompletedTask;

    private void UpdateProgress(long done, long total)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { UI(() => UpdateProgress(done, total)); return; }
        _progress.Value = total <= 0 ? 0 : (int)Math.Clamp(done * 100 / total, 0, 100);
        var now = DateTime.UtcNow; var seconds = Math.Max(.001, (now - _lastSample).TotalSeconds); var speed = Math.Max(0, done - _lastBytes) / seconds;
        _speed.Text = $"السرعة: {FormatSize((long)speed)}/ث"; var remaining = speed > 0 ? TimeSpan.FromSeconds(Math.Max(0, total - done) / speed) : TimeSpan.Zero;
        _eta.Text = $"الوقت المتبقي: {(speed > 0 ? remaining.ToString(@"hh\:mm\:ss") : "يتم الحساب...")}";
        if (seconds >= .5) { _lastSample = now; _lastBytes = done; }
    }

    private async Task DiscoverTailscaleDevicesAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("tailscale", "status --json") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi) ?? throw new IOException("Tailscale CLI not found."); string json = await p.StandardOutput.ReadToEndAsync(); await p.WaitForExitAsync();
            using var doc = JsonDocument.Parse(json); var peers = doc.RootElement.GetProperty("Peer");
            foreach (var peer in peers.EnumerateObject())
            {
                var v = peer.Value; if (!v.TryGetProperty("TailscaleIPs", out var ips) || ips.GetArrayLength() == 0) continue;
                string address = ips[0].GetString() ?? ""; if (!IPAddress.TryParse(address, out var a) || !IsTailscaleIp(a)) continue;
                if (_settings.PeerIps.Contains(address)) continue;
                string discoveredName = v.TryGetProperty("HostName", out var hn) ? hn.GetString() ?? address : address;
                var choice = MessageBox.Show($"تم العثور على جهاز جديد:\n{discoveredName}\n{address}\n\nهل تريد إضافته إلى قائمتك؟", "جهاز جديد", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (choice != DialogResult.Yes) continue;
                _settings.PeerIps = _settings.PeerIps.Append(address).ToArray();
                _settings.DeviceNames[address] = discoveredName;
            }
            SettingsStore.Save(_settings); LoadDevices(); SetStatus("تم تحديث قائمة الأجهزة.");
        }
        catch (Exception ex) { SetStatus("تعذر البحث عن الأجهزة: " + ex.Message); }
    }


    private static string HashIp(string ip) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ip.Trim())));

    private void BlockSelectedDevices()
    {
        var selected = _managedDevices.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < _settings.PeerIps.Length).Select(i => _settings.PeerIps[i]).Distinct().ToArray();
        if (selected.Length == 0) { MessageBox.Show("اختر جهازاً واحداً على الأقل."); return; }
        foreach (var ip in selected) _settings.BlockedIpHashes = _settings.BlockedIpHashes.Append(HashIp(ip)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        SettingsStore.Save(_settings); LoadDevices();
        AddActivity($"تم حظر {selected.Length} جهاز/أجهزة.");
    }

    private void UnblockSelectedDevices()
    {
        var selected = _managedDevices.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < _settings.PeerIps.Length).Select(i => _settings.PeerIps[i]).Distinct().ToArray();
        if (selected.Length == 0) { MessageBox.Show("اختر جهازاً واحداً على الأقل."); return; }
        var hashes = selected.Select(HashIp).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _settings.BlockedIpHashes = _settings.BlockedIpHashes.Where(h => !hashes.Contains(h)).ToArray();
        foreach (var ip in selected) PairingFailures.TryRemove(ip, out _);
        SettingsStore.Save(_settings); LoadDevices(); AddActivity($"تم إلغاء حظر {selected.Length} جهاز/أجهزة.");
    }

    private void BrowseSelectedDeviceFolder()
    {
        var index = _managedDevices.SelectedIndex;
        if (index < 0 || index >= _settings.PeerIps.Length) { MessageBox.Show("اختر جهازاً من القائمة أولاً."); return; }
        string ip = _settings.PeerIps[index];
        using var folder = new FolderBrowserDialog { Description = "اختر مجلد حفظ الملفات الواردة من هذا الجهاز" };
        if (folder.ShowDialog() != DialogResult.OK) return;
        _settings.DeviceReceiveFolders[ip] = folder.SelectedPath; SettingsStore.Save(_settings);
        MessageBox.Show($"تم تعيين مجلد الاستلام للجهاز {ip}.");
    }

    private void ToggleLanguage()
    {
        _settings.Language = _settings.Language == "Arabic" ? "English" : "Arabic";
        SettingsStore.Save(_settings);
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        bool en = _settings.Language == "English";
        var englishMap = new Dictionary<string, string>
        {
            ["إرسال الملفات  ↗"] = "Send Files  ↗", ["الأجهزة  ▣"] = "Devices  ▣", ["الاستلام  ↓"] = "Requests  ↓", ["المراقبة  ◷"] = "Monitor  ◷", ["الإعدادات  ⚙"] = "Options  ⚙", ["حول البرنامج  ⓘ"] = "About  ⓘ",
            ["إرسال الملفات"] = "Send Files", ["١. اختر الجهاز من القائمة  ٢. اختر الملفات  ٣. اضغط إرسال"] = "1. Select devices  2. Select files  3. Click Send", ["اضغط على اسم الجهاز لتحديده. يمكنك تحديد أكثر من جهاز بالضغط مع Ctrl."] = "Select one or multiple destination devices (Ctrl+click).",
            ["📄  اختيار ملفات"] = "📄  Select Files", ["📁  اختيار مجلد"] = "📁  Select Folder", ["مسح القائمة"] = "Clear List", ["لم يتم اختيار ملفات"] = "No files selected", ["إرسال الملفات الآن"] = "Send Files Now",
            ["إدارة الأجهزة"] = "Manage Devices", ["أضف الجهاز الذي تريد الإرسال إليه باستخدام عنوانه والمنفذ."] = "Add a destination using its Tailscale IP and port.", ["عنوان IP"] = "Tailscale IP", ["المنفذ"] = "Port", ["اسم الجهاز"] = "Machine Name", ["＋ إضافة جهاز"] = "＋ Add Device", ["البحث عن الأجهزة"] = "Discover Tailscale Devices", ["حذف الجهاز المحدد"] = "Remove Selected", ["حظر الجهاز المحدد"] = "Block Selected", ["إلغاء حظر المحدد"] = "Unblock Selected", ["مجلد استلام لهذا الجهاز"] = "Device Save Path",
            ["استلام الملفات"] = "File Requests", ["عند وصول طلب جديد ستظهر نافذة قبول أو رفض."] = "Incoming transfers require approval unless trusted auto-accept is enabled.", ["طلبات الاستلام وسجلها"] = "Incoming Requests & Log", ["فتح مجلد الملفات المستلمة"] = "Open Received Files Folder", ["مكان حفظ الملفات:"] = "Save Location:",
            ["لوحة المراقبة"] = "Monitor Dashboard", ["تابع تقدم النقل والسرعة وحالة الأجهزة."] = "Track transfer progress, speed and device status.", ["إلغاء النقل الحالي"] = "Cancel Current Transfer", ["الإعدادات"] = "Options", ["إعدادات واضحة وبسيطة."] = "Simple application settings.", ["🔐 تعيين رمز الاقتران (PIN)"] = "🔐 Set Pairing PIN", ["الوضع الداكن"] = "Dark Mode", ["اختيار مجلد التنزيلات"] = "Choose Downloads Folder", ["سجل النقل والتقارير"] = "Transfer History & Reports", ["إعدادات متقدمة"] = "Advanced Settings",
            ["IOTC Share"] = "IOTC Share", ["مشاركة الملفات عبر شبكة Tailscale"] = "Secure file sharing over Tailscale",
            ["الحظر يستخدم SHA-256 لعنوان Tailscale المخزن. هذا تجزئة للعنوان وليس هوية تشفيرية ثابتة للجهاز."] = "Blocking uses SHA-256 of the saved Tailscale IP. This is an address hash, not a stable cryptographic device identity."
        };
        var map = en ? englishMap : englishMap.ToDictionary(kv => kv.Value, kv => kv.Key);
        foreach (TabPage page in Controls.OfType<TabControl>().SelectMany(t => t.TabPages.Cast<TabPage>()))
        {
            if (map.TryGetValue(page.Text, out var translated)) page.Text = translated;
            TranslateChildren(page, map);
        }
        _languageButton.Text = en ? "العربية / English" : "EN / AR";
    }

    private static void TranslateChildren(Control parent, Dictionary<string, string> map)
    {
        foreach (Control child in parent.Controls)
        {
            if (map.TryGetValue(child.Text, out var translated)) child.Text = translated;
            if (child.HasChildren) TranslateChildren(child, map);
        }
    }

    private void LoadDevices()
    {
        _devices.Items.Clear(); _managedDevices.Items.Clear(); foreach (var ip in _settings.PeerIps)
        {
            bool trusted = _settings.TrustedIps.Contains(ip);
            bool blocked = _settings.BlockedIpHashes.Contains(HashIp(ip), StringComparer.OrdinalIgnoreCase);
            string folder = _settings.DeviceReceiveFolders.GetValueOrDefault(ip, _settings.ReceiveFolder);
            string trustLabel = blocked ? (_settings.Language == "English" ? "Blocked" : "محظور") : trusted ? (_settings.Language == "English" ? "Trusted" : "موثوق") : (_settings.Language == "English" ? "Untrusted" : "غير موثوق");
            string line = $"{_settings.DeviceNames.GetValueOrDefault(ip, ip)}  |  {ip}  |  {trustLabel}  |  {folder}";
            _devices.Items.Add(line); _managedDevices.Items.Add(line);
        }
        _devices.SelectionMode = SelectionMode.MultiExtended; _managedDevices.SelectionMode = SelectionMode.MultiExtended;
    }
    private void RemoveDevice()
    {
        var selected = _managedDevices.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < _settings.PeerIps.Length).Select(i => _settings.PeerIps[i]).ToHashSet();
        if (selected.Count == 0) return;
        _settings.PeerIps = _settings.PeerIps.Where(x => !selected.Contains(x)).ToArray();
        foreach (var ip in selected) _settings.DeviceNames.Remove(ip);
        _settings.TrustedIps = _settings.TrustedIps.Where(x => !selected.Contains(x)).ToArray();
        _settings.OutgoingTrustedIps = _settings.OutgoingTrustedIps.Where(x => !selected.Contains(x)).ToArray();
        SettingsStore.Save(_settings); LoadDevices();
    }
    private void BrowseReceive() { using var d = new FolderBrowserDialog(); if (d.ShowDialog() == DialogResult.OK) { _receive.Text = d.SelectedPath; _settings.ReceiveFolder = d.SelectedPath; SettingsStore.Save(_settings); } }
    private void OpenReceiveFolder() { Directory.CreateDirectory(_receive.Text); Process.Start(new ProcessStartInfo(_receive.Text) { UseShellExecute = true }); }
    private void ExportHistory()
    {
        if (!File.Exists(TransferHistory.LogPath)) { MessageBox.Show("لا يوجد سجل نقل بعد."); return; }
        using var d = new SaveFileDialog { Filter = "ملف CSV|*.csv", FileName = "سجل-النقل.csv" };
        if (d.ShowDialog() == DialogResult.OK) File.Copy(TransferHistory.LogPath, d.FileName, true);
    }
    private void NotifyUser(string title, string message, ToolTipIcon icon)
    {
        if (!_settings.NotificationsEnabled || IsDisposed || !IsHandleCreated) return;
        UI(() => { _tray.Visible = true; _tray.ShowBalloonTip(3500, title, message, icon); });
    }

    private void CopyTailscaleIp()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("tailscale", "ip -4") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (process is null) throw new IOException("Tailscale CLI unavailable.");
            string ip = process.StandardOutput.ReadToEnd().Trim(); process.WaitForExit();
            if (!IPAddress.TryParse(ip.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), out var address) || !IsTailscaleIp(address)) throw new IOException("No Tailscale IPv4 address found.");
            Clipboard.SetText(address.ToString()); MessageBox.Show("تم نسخ عنوان Tailscale.");
        }
        catch (Exception ex) { MessageBox.Show("تعذر نسخ عنوان Tailscale: " + ex.Message); }
    }

    private async Task RunDiagnosticsAsync()
    {
        var lines = new List<string> { "IOTC Share Diagnostics", $"Time: {DateTime.Now:G}", $"Port: {_settings.Port}", $"TLS: enabled (TLS 1.2/1.3)", $"PIN configured: {!string.IsNullOrWhiteSpace(_settings.PairingKeyVerifier)}", $"Devices: {_settings.PeerIps.Length}" };
        try
        {
            using var p = Process.Start(new ProcessStartInfo("tailscale", "status --json") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
            if (p is null) throw new IOException("Tailscale CLI not found.");
            string output = await p.StandardOutput.ReadToEndAsync(); await p.WaitForExitAsync();
            lines.Add($"Tailscale CLI exit code: {p.ExitCode}"); lines.Add($"Tailscale status available: {p.ExitCode == 0}");
        }
        catch (Exception ex) { lines.Add("Tailscale check: " + ex.Message); }
        lines.Add("Firewall and remote peer checks must be tested on both Windows devices.");
        MessageBox.Show(string.Join(Environment.NewLine, lines), "Diagnostics");
    }

    private void RestoreDefaults()
    {
        if (MessageBox.Show("سيتم استعادة إعدادات الواجهة والخيارات الافتراضية. لن تُحذف قائمة الأجهزة أو سجلات النقل. متابعة؟", "تأكيد", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _settings.DarkMode = false; _settings.NotificationsEnabled = true; _settings.AutoAcceptTrusted = false; _settings.AskEveryTime = true; _settings.TransferLimitMbps = 0;
        SettingsStore.Save(_settings); ApplyTheme(); MessageBox.Show("تمت استعادة الإعدادات الافتراضية المحددة.");
    }

    private void AddActivity(string text) { if (IsDisposed) return; if (InvokeRequired) { UI(() => AddActivity(text)); return; } _activity.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}"); while (_activity.Items.Count > 500) _activity.Items.RemoveAt(_activity.Items.Count - 1); }
    private void UI(Action action) { if (IsDisposed || !IsHandleCreated) return; if (InvokeRequired) BeginInvoke(action); else action(); }
    private void SetStatus(string value) { UI(() => _status.Text = value); }
    private static string FormatSize(long b) => b >= 1024L * 1024 * 1024 ? $"{b / 1024d / 1024 / 1024:0.##} غيغابايت" : b >= 1024 * 1024 ? $"{b / 1024d / 1024:0.##} ميغابايت" : $"{b / 1024d:0.##} كيلوبايت";
    private static bool IsTailscaleIp(IPAddress ip) { var b = ip.GetAddressBytes(); return b.Length == 4 && b[0] == 100 && b[1] >= 64 && b[1] <= 127; }
}
