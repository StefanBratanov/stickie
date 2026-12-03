# Stickie

Sticky notes for the Windows desktop. They stay where you put them, keep their text
across restarts and shutdowns, and go away only when you close them.

<img src="docs/screenshot.png" alt="Three Stickie notes in yellow, pink and charcoal, with the colour picker open on the yellow one" width="100%">

## Why Stickie

Microsoft Sticky Notes is built around a notes list and a Microsoft account. Recent
versions run inside OneNote, and at sign-in they can open the list or a docked panel
along with your notes. Stickie is for people who want the notes and nothing else.

- **Only your notes at sign-in.** The notes you left open come back exactly where you
  left them. No list, no panel, no app window to dismiss.
- **No account and no sync.** Notes stay on your PC as plain RTF files in
  `%LOCALAPPDATA%\Stickie`, ready to back up, search or open in Word. Stickie never
  connects to the network.
- **Lightweight.** A single 45 KB executable on the .NET Framework built into Windows.
  No installer, no Store package and no background service.
- **Closing means closing.** ✕ takes a note off your desktop for good, and the
  Closed notes list brings it back if you change your mind.

## Features

- **As many notes as you like.** **＋** or Ctrl+N opens a new note next to the current
  one, in the same colour.
- **Edit in place.** Click a note and type. Every change saves within half a second.
- **Formatting:** bold, italic, underline, strikethrough and bullets, from the toolbar
  or the keyboard.
- **Colours.** The palette button picks yellow, green, pink, purple, blue, gray or
  charcoal.
- **Stays put.** Each note's position, size and colour are saved. After a restart or
  shutdown your open notes come back at sign-in.
- **Closed notes** come back from a list with previews.
- **Pin** keeps a note on top of other windows.
- **Plain paste.** Text pasted from a web page or email takes the note's font. Links
  are clickable.
- **Small.** One 45 KB exe and no installer. It uses the .NET Framework that ships
  with Windows.

| Shortcut | Action |
|---|---|
| Ctrl+N | New note |
| Ctrl+Shift+T | Reopen the last closed note |
| Ctrl+B | Bold |
| Ctrl+I | Italic |
| Ctrl+U | Underline |
| Ctrl+T | Strikethrough |
| Ctrl+Shift+L | Bullets |
| Ctrl+Z | Undo |

Drag the top bar to move a note and any edge to resize it.

**✕ closes a note.** It won't come back at the next sign-in; the notes you leave open
do. When you close the last one, Stickie stops starting at sign-in.

Closed one by mistake? The **Closed notes** button (the clock next to the palette)
lists the notes you closed, newest first, each with its colour, first line and when you
closed it. Click one to bring it back where it was. **Ctrl+Shift+T** reopens the last
one straight away. Stickie keeps the last 50 closed notes that had text; empty ones are
deleted.

<img src="docs/closed-notes.png" alt="The Closed notes list open under a yellow note, showing four closed notes with previews" width="100%">

Search for **Stickie** in the Start menu to bring your notes to the front, or to start
a new note when none is open.

## Install

1. Download `Stickie.exe` from [Releases](../../releases/latest), or build it (below).
2. Put it in a permanent folder, for example `%LOCALAPPDATA%\Programs\Stickie`.
3. Run it once. It adds itself to the Start menu, so Windows Search finds it, and
   from then on it starts when you sign in.

The exe is not code-signed, so on the first run Windows may show "Windows protected
your PC". Click **More info**, then **Run anyway**.

## Update

1. Run `Stickie.exe --exit` in its folder. This quits Stickie and keeps every note
   open for the next start.
2. Replace the exe and start it.

Notes from Stickie 0.1 move to the new layout on the first start.

## Build

```cmd
build.cmd
```

This compiles `Stickie.cs` with the C# compiler that ships with Windows
(`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`). No SDK is needed.

## Where things are

| What | Where |
|---|---|
| Open notes | `%LOCALAPPDATA%\Stickie\notes`: `<id>.rtf` (text) and `<id>.txt` (position, size, pin, colour) |
| Closed notes | `%LOCALAPPDATA%\Stickie\closed` |
| Start menu shortcut | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Stickie.lnk` |
| Start at sign-in | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `Stickie` |

To uninstall, close every note with ✕, then delete the exe, the Start menu shortcut
and `%LOCALAPPDATA%\Stickie`.

## License

[MIT](LICENSE)
