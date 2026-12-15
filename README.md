# LyricsTP

LyricsTP shows timed lyrics over your Windows desktop while music plays in the Spotify desktop app. It reads the active track and playback position from Windows media controls and sends the track details to LRCLIB to look up timestamped lyrics. No Spotify API key is needed.

## Use the overlay

1. Open `LyricsTP.exe` and play a song in Spotify desktop.
2. Press **Ctrl+Alt+L** to unlock the overlay. You can also double-click the LyricsTP icon in the notification area or choose **Move and resize** from its menu.
3. Drag the top bar to move it or drag the bottom-right corner to resize it. **A−** and **A+** adjust text size. **−** delays the lyrics and **+** advances them, in 0.25-second steps.
4. Click **Lock** or press **Ctrl+Alt+L** again. When locked, the overlay passes clicks to the app underneath it.

Press **Ctrl+Alt+H** to hide or show the overlay. You can also hide, show, or quit it from the notification-area menu. The app saves its position, size, text size, and timing offset locally.

## Build from source

Build with the .NET 10 SDK on Windows.

```powershell
dotnet run --project LyricsTP.csproj
```

Preview with sample lyrics, independent of Spotify and LRCLIB.

```powershell
dotnet run --project LyricsTP.csproj -- --demo
```

## Publish a shareable executable

The Windows x64 release bundles its .NET runtime. Share only `bin/share/win-x64/LyricsTP.exe`.

```powershell
dotnet publish LyricsTP.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o bin/share/win-x64
```
