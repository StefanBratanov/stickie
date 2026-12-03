# Stickie

One sticky note for the Windows desktop. It stays where you put it, keeps its text
across restarts and shutdowns, and goes away only when you close it.

<img src="docs/screenshot.png" alt="Three Stickie notes in yellow, blue and charcoal with formatted lists" width="100%">

## Features

- **Edit in place.** Click the note and type. Every change saves within half a second.
- **Formatting:** bold, italic, underline, strikethrough and bullets, from the toolbar
  or the keyboard.
- **Colours.** The palette button picks yellow, green, pink, purple, blue, gray or
  charcoal.
- **Stays put.** Position, size and colour are saved. After a restart or shutdown
  the note comes back at sign-in.
- **Pin** keeps it on top of other windows.
- **Plain paste.** Text pasted from a web page or email takes the note's font. Links
  are clickable.
- **Small.** One 30 KB exe and no installer. It uses the .NET Framework that ships
  with Windows.

| Shortcut | Action |
|---|---|
| Ctrl+B | Bold |
| Ctrl+I | Italic |
| Ctrl+U | Underline |
| Ctrl+T | Strikethrough |
| Ctrl+Shift+L | Bullets |
| Ctrl+Z | Undo |

Drag the top bar to move the note and any edge to resize it.

**✕ closes the note for good**, and it won't start at the next sign-in. The text stays
saved, so searching for **Stickie** in the Start menu brings the same note back.
Starting it while it is already open brings the note to the front.

## Install

1. Download `Stickie.exe` from [Releases](../../releases/latest), or build it (below).
2. Put it in a permanent folder, for example `%LOCALAPPDATA%\Programs\Stickie`.
3. Run it once. It adds itself to the Start menu, so Windows Search finds it, and
   from then on it starts when you sign in.

The exe is not code-signed, so on the first run Windows may show "Windows protected
your PC". Click **More info**, then **Run anyway**.

## Build

```cmd
build.cmd
```

This compiles `Stickie.cs` with the C# compiler that ships with Windows
(`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`). No SDK is needed.

## Where things are

| What | Where |
|---|---|
| The note | `%LOCALAPPDATA%\Stickie\note.rtf` |
| Position, size, pin, colour | `%LOCALAPPDATA%\Stickie\window.txt` |
| Start menu shortcut | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Stickie.lnk` |
| Start at sign-in | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `Stickie` |

To uninstall, close the note with ✕, then delete the exe, the Start menu shortcut and
`%LOCALAPPDATA%\Stickie`.

## License

[MIT](LICENSE)
