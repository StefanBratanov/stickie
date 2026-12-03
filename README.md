# Stickie

One sticky note for the Windows desktop. It stays where you put it, keeps its text
across restarts and shutdowns, and goes away only when you close it.

<img src="docs/screenshot.png" alt="Stickie on the desktop with a short formatted to-do list" width="445">

## Features

- **Edit in place.** Click the note and type. Every change saves within half a second.
- **Formatting:** bold, italic, underline, strikethrough and bullets, from the toolbar
  or the keyboard.
- **Stays put.** Position and size are saved. After a restart or shutdown the note
  comes back at sign-in.
- **Pin** keeps it on top of other windows.
- **Plain paste.** Text pasted from a web page or email takes the note's font. Links
  are clickable.
- **Small.** One 20 KB exe and no installer. It uses the .NET Framework that ships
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
saved, so searching for **Stickie** in the Start menu brings the same note back. Starting it while it
is already open brings the note to the front.

## Install

1. Build it (below) or take `Stickie.exe` from a release.
2. Put it in a permanent folder, for example `%LOCALAPPDATA%\Programs\Stickie`.
3. Run it once. It adds itself to the Start menu, so Windows Search finds it, and
   from then on it starts when you sign in.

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
| Position, size, pin | `%LOCALAPPDATA%\Stickie\window.txt` |
| Start menu shortcut | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Stickie.lnk` |
| Start at sign-in | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `Stickie` |

To uninstall, close the note with ✕, then delete the exe, the Start menu shortcut and
`%LOCALAPPDATA%\Stickie`.
