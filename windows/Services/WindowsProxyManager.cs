using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace NiloofarVPN.Windows.Services;

public sealed class WindowsProxyManager
{
    public const string LocalHttpProxy = "127.0.0.1:1081";
    public const string DefaultProxyServer = "http=127.0.0.1:1081;https=127.0.0.1:1081";

    private const string InternetSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;

    private readonly string _stateDirectory;
    private readonly string _snapshotPath;

    public WindowsProxyManager()
    {
        _stateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NiloofarVPN");
        _snapshotPath = Path.Combine(_stateDirectory, "proxy-backup.json");
    }

    public void RecoverIfNeeded()
    {
        if (File.Exists(_snapshotPath))
            Restore();
    }

    public void EnableSystemProxy()
    {
        Directory.CreateDirectory(_stateDirectory);
        if (!File.Exists(_snapshotPath))
        {
            var snapshot = Capture();
            var json = JsonSerializer.Serialize(snapshot);
            var temporary = _snapshotPath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, _snapshotPath, overwrite: true);
        }

        try
        {
            using var settings = OpenSettings(writable: true);
            settings.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            settings.SetValue("ProxyServer", DefaultProxyServer, RegistryValueKind.String);
            settings.SetValue("ProxyOverride", "<local>", RegistryValueKind.String);
            NotifyInternetSettingsChanged();
        }
        catch
        {
            Restore();
            throw;
        }
    }

    public void Restore()
    {
        if (!File.Exists(_snapshotPath))
            return;

        var json = File.ReadAllText(_snapshotPath);
        var snapshot = JsonSerializer.Deserialize<ProxySnapshot>(json)
            ?? throw new InvalidDataException("فایل پشتیبان تنظیمات پروکسی قابل خواندن نیست.");

        using (var settings = OpenSettings(writable: true))
        {
            RestoreValue(settings, "ProxyEnable", snapshot.ProxyEnable, RegistryValueKind.DWord);
            RestoreValue(settings, "ProxyServer", snapshot.ProxyServer, RegistryValueKind.String);
            RestoreValue(settings, "ProxyOverride", snapshot.ProxyOverride, RegistryValueKind.String);
        }

        NotifyInternetSettingsChanged();
        File.Delete(_snapshotPath);
    }

    private static ProxySnapshot Capture()
    {
        using var settings = OpenSettings(writable: false);
        var enabled = settings.GetValue("ProxyEnable") is int value && value != 0;
        var server = settings.GetValue("ProxyServer") as string;
        var bypass = settings.GetValue("ProxyOverride") as string;
        return new ProxySnapshot(enabled, server, bypass);
    }

    private static RegistryKey OpenSettings(bool writable)
    {
        var key = Registry.CurrentUser.OpenSubKey(InternetSettingsPath, writable);
        if (key is not null)
            return key;

        if (!writable)
            throw new InvalidOperationException("تنظیمات پروکسی حساب ویندوز در دسترس نیست.");

        return Registry.CurrentUser.CreateSubKey(InternetSettingsPath, writable: true)
            ?? throw new InvalidOperationException("امکان بازکردن تنظیمات پروکسی ویندوز وجود ندارد.");
    }

    private static void RestoreValue(RegistryKey key, string name, object? value, RegistryValueKind kind)
    {
        if (value is null)
            key.DeleteValue(name, throwOnMissingValue: false);
        else
            key.SetValue(name, value, kind);
    }

    private static void NotifyInternetSettingsChanged()
    {
        if (!InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
    }

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOption(
        IntPtr internet,
        int option,
        IntPtr buffer,
        int bufferLength);

    private sealed record ProxySnapshot(bool ProxyEnable, string? ProxyServer, string? ProxyOverride);
}
