using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace NiloofarVPN.Windows.Services;

public sealed record CountryOption(string Code, string Name, int Servers)
{
    public override string ToString() => $"{Name} ({Code})";
}

public sealed class FfVpnEngine : IDisposable
{
    private static readonly Regex CountryLine = new(
        @"^\s*(?:\d{2}:\d{2}:\d{2}\s+)?([A-Z]{2,3})\s+(.+?)\s{2,}(\d+)\s+servers?,\s+\d+\s+cit(?:y|ies)(?:\s+\(locked\))?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private Process? _process;
    private string? _activeToken;
    private int _socksPort;
    private int _httpPort;
    private readonly object _processLock = new();

    public event Action<string>? LogReceived;
    public event Action<int>? ProcessExited;

    public bool IsRunning
    {
        get
        {
            lock (_processLock)
                return _process is { HasExited: false };
        }
    }

    public int HttpPort => _httpPort;

    public static IReadOnlyList<CountryOption> ParseCountries(string output)
    {
        var countries = new List<CountryOption>();
        foreach (Match match in CountryLine.Matches(output))
        {
            var servers = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (servers <= 0)
                continue;

            countries.Add(new CountryOption(
                match.Groups[1].Value,
                match.Groups[2].Value.Trim(),
                servers));
        }

        return countries
            .GroupBy(country => country.Code, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(country => country.Name, StringComparer.CurrentCulture)
            .ToArray();
    }

    public async Task<IReadOnlyList<CountryOption>> ListCountriesAsync(
        string enginePath,
        CancellationToken cancellationToken = default)
    {
        var startInfo = CreateStartInfo(enginePath);
        startInfo.ArgumentList.Add("--list-countries");
        startInfo.ArgumentList.Add("--free-only");

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("اجرای موتور برای دریافت فهرست کشورها ناموفق بود.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        var output = (await stdoutTask) + Environment.NewLine + (await stderrTask);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"دریافت فهرست کشورها ناموفق بود: {LastMeaningfulLine(output)}");

        return ParseCountries(output);
    }

    public async Task<string> StartAsync(
        string enginePath,
        string sessionToken,
        string? countryCode,
        CancellationToken cancellationToken = default)
    {
        if (!FirefoxProfileReader.IsValidSessionToken(sessionToken))
            throw new ArgumentException("توکن نشست Firefox معتبر نیست.", nameof(sessionToken));

        if (!string.IsNullOrWhiteSpace(countryCode) &&
            !Regex.IsMatch(countryCode, "^[A-Z]{2,3}$", RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("کد کشور خروجی معتبر نیست.", nameof(countryCode));
        }

        if (IsRunning)
            throw new InvalidOperationException("موتور از قبل در حال اجرا است.");

        await StopAsync();
        _socksPort = ReserveLoopbackPort();
        do
        {
            _httpPort = ReserveLoopbackPort();
        } while (_httpPort == _socksPort);

        var startInfo = CreateStartInfo(enginePath);
        startInfo.ArgumentList.Add("--session-token");
        startInfo.ArgumentList.Add(sessionToken);
        startInfo.ArgumentList.Add("--socks");
        startInfo.ArgumentList.Add($"127.0.0.1:{_socksPort}");
        startInfo.ArgumentList.Add("--http");
        startInfo.ArgumentList.Add($"127.0.0.1:{_httpPort}");

        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            startInfo.ArgumentList.Add("--country");
            startInfo.ArgumentList.Add(countryCode);
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += OnOutput;
        process.ErrorDataReceived += OnOutput;
        process.Exited += OnExited;

        lock (_processLock)
        {
            _activeToken = sessionToken;
            _process = process;
        }

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("اجرای موتور Firefox VPN ناموفق بود.");

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await WaitForHttpListenerAsync(process, _httpPort, cancellationToken);
            return await VerifyTunnelTrafficAsync(_httpPort, cancellationToken);
        }
        catch
        {
            await StopAsync();
            throw;
        }
    }

    public async Task StopAsync()
    {
        Process? process;
        lock (_processLock)
        {
            process = _process;
            _process = null;
            _activeToken = null;
        }

        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            }
        }
        catch (InvalidOperationException)
        {
            // The process exited between the check and the kill.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The process may already have exited or Windows may have denied a redundant termination.
        }
        finally
        {
            process.OutputDataReceived -= OnOutput;
            process.ErrorDataReceived -= OnOutput;
            process.Exited -= OnExited;
            process.Dispose();
        }
    }

    private static ProcessStartInfo CreateStartInfo(string enginePath)
    {
        if (!File.Exists(enginePath))
            throw new FileNotFoundException("موتور Firefox VPN نصب نشده است.", enginePath);

        return new ProcessStartInfo
        {
            FileName = enginePath,
            WorkingDirectory = Path.GetDirectoryName(enginePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
    }

    private static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitForHttpListenerAsync(
        Process process,
        int httpPort,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(50);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new InvalidOperationException("موتور پیش از آماده‌شدن پروکسی متوقف شد. گزارش اتصال را بررسی کن.");

            using var client = new TcpClient();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, httpPort, cancellationToken);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(300, cancellationToken);
            }
        }

        throw new TimeoutException("موتور در ۵۰ ثانیه پورت HTTP محلی را آماده نکرد.");
    }

    private static async Task<string> VerifyTunnelTrafficAsync(int httpPort, CancellationToken cancellationToken)
    {
        var proxyAddress = $"http://127.0.0.1:{httpPort}";
        using var handler = new HttpClientHandler
        {
            Proxy = new WebProxy(proxyAddress),
            UseProxy = true
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };

        var endpoints = new[]
        {
            "https://api.ipify.org",
            "https://ifconfig.me/ip",
            "https://icanhazip.com"
        };

        Exception? lastError = null;
        foreach (var endpoint in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var response = await client.GetAsync(endpoint, cancellationToken);
                response.EnsureSuccessStatusCode();
                var result = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
                if (IPAddress.TryParse(result, out _))
                    return result;

                lastError = new InvalidDataException("سرویس بررسی، نشانی IP معتبر برنگرداند.");
            }
            catch (Exception exception) when (
                exception is HttpRequestException or TaskCanceledException or InvalidDataException)
            {
                lastError = exception;
            }
        }

        throw new InvalidOperationException(
            $"پروکسی محلی فعال شد، اما عبور واقعی ترافیک تأیید نشد: {lastError?.Message}");
    }

    private void OnOutput(object sender, DataReceivedEventArgs eventArgs)
    {
        var line = eventArgs.Data;
        if (string.IsNullOrWhiteSpace(line))
            return;

        string? token;
        lock (_processLock)
            token = _activeToken;

        var safeLine = token is { Length: > 0 }
            ? line.Replace(token, "[REDACTED]", StringComparison.Ordinal)
            : line;

        LogReceived?.Invoke(safeLine);
    }

    private void OnExited(object? sender, EventArgs eventArgs)
    {
        if (sender is not Process process)
            return;

        var exitCode = -1;
        try { exitCode = process.ExitCode; }
        catch (InvalidOperationException) { }

        ProcessExited?.Invoke(exitCode);
    }

    private static string LastMeaningfulLine(string output) =>
        output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .LastOrDefault() ?? "خطای نامشخص";

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
