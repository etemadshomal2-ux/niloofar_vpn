using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using NiloofarVPN.Windows.Services;

namespace NiloofarVPN.Windows;

public partial class MainWindow : Window
{
    private readonly FfVpnEngine _engine = new();
    private readonly WindowsProxyManager _proxyManager = new();
    private bool _isConnected;
    private bool _isBusy;
    private bool _allowClose;
    private bool _proxyRecoveryFailed;

    public MainWindow()
    {
        InitializeComponent();
        _engine.LogReceived += OnEngineLogReceived;
        _engine.ProcessExited += OnEngineExited;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _proxyManager.RecoverIfNeeded();
            AppendLog("تنظیمات پروکسی باقی‌مانده از اجرای قبلی بررسی شد.");
        }
        catch (Exception exception)
        {
            _proxyRecoveryFailed = true;
            AppendLog($"بازیابی تنظیمات پروکسی ناموفق بود: {exception.Message}");
            SetStatus("نیازمند بررسی", "تنظیمات پروکسی قبلی بازیابی نشده؛ تا رفع مشکل اتصال غیرفعال است.", Colors.DarkRed);
        }

        RefreshProfiles();
        if (await FfVpnDownloader.IsInstalledAndVerifiedAsync())
        {
            EngineText.Text = $"موتور بررسی‌شده: Firefox VPN {FfVpnDownloader.EngineVersion}";
            await RefreshCountriesAsync();
        }
        else
        {
            EngineText.Text = "موتور نصب نیست یا اعتبار SHA-256 آن تأیید نشد؛ برای دریافت امن کلیک کن.";
        }
    }

    private void RefreshProfiles()
    {
        try
        {
            var previous = ProfileCombo.SelectedItem as FirefoxProfile;
            var profiles = FirefoxProfileReader.FindProfiles();
            ProfileCombo.ItemsSource = profiles;
            if (previous is not null)
                ProfileCombo.SelectedItem = profiles.FirstOrDefault(profile => profile.DirectoryPath == previous.DirectoryPath);
            if (ProfileCombo.SelectedIndex < 0 && profiles.Count > 0)
                ProfileCombo.SelectedIndex = 0;

            AppendLog(profiles.Count == 0
                ? "پروفایل دارای نشست فعال Firefox پیدا نشد. ابتدا در Firefox وارد حساب شو."
                : $"{profiles.Count} پروفایل دارای توکن نشست قابل‌خواندن پیدا شد.");
        }
        catch (Exception exception)
        {
            AppendLog($"خواندن پروفایل Firefox ناموفق بود: {exception.Message}");
        }

        UpdateControls();
    }

    private async Task RefreshCountriesAsync()
    {
        try
        {
            var countries = await _engine.ListCountriesAsync(FfVpnDownloader.EnginePath);
            var options = new List<CountryOption>
            {
                new("AUTO", "انتخاب خودکار", 0)
            };
            options.AddRange(countries);
            CountryCombo.ItemsSource = options;
            CountryCombo.DisplayMemberPath = nameof(CountryOption.Name);
            CountryCombo.SelectedIndex = 0;
            AppendLog($"فهرست {countries.Count} کشور قابل‌انتخاب بارگذاری شد.");
        }
        catch (Exception exception)
        {
            CountryCombo.ItemsSource = new[] { new CountryOption("AUTO", "انتخاب خودکار", 0) };
            CountryCombo.DisplayMemberPath = nameof(CountryOption.Name);
            CountryCombo.SelectedIndex = 0;
            AppendLog($"فهرست کشورها دریافت نشد؛ اتصال خودکار همچنان قابل استفاده است: {exception.Message}");
        }
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        SetBusy(true, "در حال دریافت و اعتبارسنجی موتور…");
        try
        {
            var progress = new Progress<double>(value =>
            {
                StatusDetail.Text = $"دریافت موتور: {value:P0}";
            });
            await FfVpnDownloader.EnsureInstalledAsync(progress);
            EngineText.Text = $"موتور رسمی Firefox VPN {FfVpnDownloader.EngineVersion} نصب و SHA-256 آن تأیید شد.";
            AppendLog($"موتور Firefox VPN {FfVpnDownloader.EngineVersion} با SHA-256 ثابت بررسی شد.");
            await RefreshCountriesAsync();
            SetStatus("آماده اتصال", "پروفایل Firefox را انتخاب و اتصال را شروع کن.", Colors.DarkSeaGreen);
        }
        catch (Exception exception)
        {
            AppendLog($"دریافت موتور ناموفق بود: {exception.Message}");
            SetStatus("خطا در دریافت موتور", exception.Message, Colors.IndianRed);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isConnected)
            return;

        if (_proxyRecoveryFailed)
        {
            SetStatus("اتصال غیرفعال است", "ابتدا بازیابی پروکسی قبلی باید با موفقیت انجام شود.", Colors.DarkRed);
            return;
        }

        if (ProfileCombo.SelectedItem is not FirefoxProfile profile)
        {
            SetStatus("حساب Firefox پیدا نشد", "ابتدا در مرورگر Firefox وارد حساب شو و دوباره پروفایل‌ها را بازخوانی کن.", Colors.DarkOrange);
            return;
        }

        SetBusy(true, "در حال آماده‌سازی موتور و اتصال…");
        try
        {
            var enginePath = await FfVpnDownloader.EnsureInstalledAsync();
            var country = CountryCombo.SelectedItem as CountryOption;
            var countryCode = country is { Code: not "AUTO" } ? country.Code : null;
            AppendLog($"شروع اتصال؛ پروفایل={profile.Name}، کشور={(countryCode ?? "auto")}.");

            var exitIp = await _engine.StartAsync(enginePath, profile.SessionToken, countryCode);
            try
            {
                _proxyManager.EnableSystemProxy(_engine.HttpPort);
            }
            catch
            {
                await _engine.StopAsync();
                throw;
            }

            _isConnected = true;
            ExitIpText.Text = exitIp;
            SetStatus("متصل و بررسی‌شده", "ترافیک HTTPS آزمایشی از پروکسی عبور کرد؛ پروکسی Windows فعال است.", Colors.SeaGreen);
            AppendLog($"عبور واقعی ترافیک تأیید شد. IP خروجی: {exitIp}");
            AppendLog("پروکسی HTTP/HTTPS سیستم Windows فعال شد. فقط برنامه‌های سازگار از این تنظیم پیروی می‌کنند.");
        }
        catch (Exception exception)
        {
            _isConnected = false;
            try { _proxyManager.Restore(); }
            catch (Exception restoreException) { AppendLog($"بازیابی پروکسی هم خطا داد: {restoreException.Message}"); }

            AppendLog($"اتصال ناموفق بود: {exception.Message}");
            SetStatus("اتصال ناموفق", exception.Message, Colors.IndianRed);
        }
        finally
        {
            SetBusy(false);
            UpdateControls();
        }
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e) => await DisconnectAsync();

    private async Task DisconnectAsync()
    {
        if (_isBusy)
            return;

        SetBusy(true, "در حال قطع اتصال و بازیابی پروکسی قبلی…");
        try
        {
            await _engine.StopAsync();
            _proxyManager.Restore();
            _isConnected = false;
            ExitIpText.Text = "—";
            SetStatus("قطع شد", "موتور متوقف و تنظیمات پروکسی قبلی Windows بازیابی شد.", Colors.Gray);
            AppendLog("اتصال قطع شد و تنظیمات پروکسی پیشین بازیابی شد.");
        }
        catch (Exception exception)
        {
            AppendLog($"خطا هنگام قطع اتصال یا بازیابی تنظیمات: {exception.Message}");
            SetStatus("بازیابی نیازمند بررسی", exception.Message, Colors.IndianRed);
        }
        finally
        {
            SetBusy(false);
            UpdateControls();
        }
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
            return;

        e.Cancel = true;
        if (_isBusy)
        {
            AppendLog("بستن پنجره تا پایان عملیات جاری به تعویق افتاد.");
            return;
        }

        SetBusy(true, "در حال پاک‌سازی پیش از خروج…");
        try
        {
            await _engine.StopAsync();
            _proxyManager.Restore();
        }
        catch (Exception exception)
        {
            AppendLog($"پاک‌سازی هنگام خروج کامل نشد: {exception.Message}");
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    private void OnEngineLogReceived(string line) =>
        Dispatcher.InvokeAsync(() => AppendLog(line));

    private void OnEngineExited(int exitCode)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!_isConnected)
                return;

            _isConnected = false;
            try { _proxyManager.Restore(); }
            catch (Exception exception) { AppendLog($"بازیابی پروکسی پس از توقف موتور ناموفق بود: {exception.Message}"); }

            SetStatus("موتور متوقف شد", $"کد خروج: {exitCode}. پروکسی Windows بازیابی شد.", Colors.IndianRed);
            ExitIpText.Text = "—";
            UpdateControls();
        });
    }

    private void RefreshProfiles_Click(object sender, RoutedEventArgs e) => RefreshProfiles();

    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    private void SetBusy(bool busy, string? detail = null)
    {
        _isBusy = busy;
        BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(detail))
            StatusDetail.Text = detail;
        UpdateControls();
    }

    private void UpdateControls()
    {
        DownloadButton.IsEnabled = !_isBusy && !_isConnected;
        ConnectButton.IsEnabled = !_isBusy && !_isConnected && !_proxyRecoveryFailed &&
                                  ProfileCombo.SelectedItem is FirefoxProfile;
        DisconnectButton.IsEnabled = !_isBusy && _isConnected;
        ProfileCombo.IsEnabled = !_isBusy && !_isConnected;
        CountryCombo.IsEnabled = !_isBusy && !_isConnected;
    }

    private void SetStatus(string title, string detail, Color color)
    {
        StatusText.Text = title;
        StatusDetail.Text = detail;
        StatusDot.Fill = new SolidColorBrush(color);
    }

    private void AppendLog(string message)
    {
        var safeMessage = message.Replace(Environment.NewLine, " ").Trim();
        if (safeMessage.Length == 0)
            return;

        var timestamp = DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        LogBox.AppendText($"[{timestamp}] {safeMessage}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }
}
