# LyricsTP

A Windows overlay that follows the song playing in Spotify desktop. It reads the playback position from Windows media controls and looks up timestamped lyrics through LRCLIB.

## Run

Install the .NET 10 SDK on Windows, then run from the repository root.

```powershell
dotnet run --project LyricsTP.csproj
```

To try the overlay with sample lyrics and no Spotify session:

```powershell
dotnet run --project LyricsTP.csproj -- --demo
```

**Ctrl+Alt+L** switches between moving the overlay and letting clicks pass through. **Ctrl+Alt+H** hides or shows it. When unlocked, drag the edge to resize, use **A− / A+** to adjust text size, or use **− / +** to change lyric timing in quarter-second steps.

## Implementation

[`SpotifyPlayback.cs`](SpotifyPlayback.cs) reads the active Spotify session. [`Lyrics.cs`](Lyrics.cs) matches the song against LRCLIB and parses the timed lines. A binary search selects the last line at or before the current playback position, so seeking works in either direction.

The lookup sends track metadata to LRCLIB. No Spotify API key is needed. Tracks with no timed lyrics may have nothing to display.

## Build a Windows executable

```powershell
dotnet publish LyricsTP.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o bin/share/win-x64
```

The file to share is `bin/share/win-x64/LyricsTP.exe`.
