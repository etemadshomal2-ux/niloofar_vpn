# Niloofar VPN for Windows

This native Windows desktop client is separate from the Android Gradle project.

## Scope and limitations

The current firefox-vpn-go engine implements TCP CONNECT over a local proxy. The Windows application starts its SOCKS5 and HTTP CONNECT listeners and enables the Windows per-user HTTP/HTTPS proxy setting.

This is not a full-device VPN tunnel. UDP, applications that ignore Windows proxy settings, DNS outside proxied HTTPS requests, and services that do not honor WinINET proxy settings are not covered. Do not describe this build as a system-wide VPN.

Guardian checks entitlement and supported region on the server. A Firefox Account alone is not sufficient: the account must have a valid Mozilla VPN entitlement and be in a supported region. These checks cannot be bypassed by the app.

## Requirements

- Windows 10/11 x64.
- A Firefox browser profile signed in to the Firefox Account used for IP Protection.
- A valid Mozilla VPN entitlement in a supported region.
- Internet access for the first engine download.

The app discovers accountData.sessionToken in Firefox's signedInUser.json. It does not write the token to its own settings or logs. The selected token is passed to the existing engine process for the duration of a connection; the engine's current CLI accepts it as a command-line argument, so other processes running under the same Windows account with sufficient process-inspection rights may be able to inspect it. Do not use a shared Windows account.

## Build and test

Install the .NET 10 SDK. Run these commands from the repository root:

    dotnet restore windows/NiloofarVPN.Windows.csproj
    dotnet test windows/tests/NiloofarVPN.Windows.Tests.csproj -c Release
    dotnet publish windows/NiloofarVPN.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o windows/publish

The publish folder contains the Windows executable.

## Engine provenance

The engine is the published ffvpn-windows-amd64.exe from FossilizedProgrammer/firefox-vpn-go, release v1.1.2. The app downloads it over HTTPS and checks the published SHA-256 digest before atomically installing it under %LOCALAPPDATA%/NiloofarVPN/engine.

## Proxy recovery

Before changing proxy settings, the app saves the current ProxyEnable, ProxyServer, ProxyOverride, AutoDetect and AutoConfigURL values. It restores them when the user disconnects, when the engine stops, and on the next launch if a previous run ended unexpectedly. Closing the app attempts a clean stop and restoration.

## Configuration

No API key or password is required. The Firefox session token is read from the signed-in profile and held in memory while connecting. Do not commit credentials, private tokens, or signing keys.
