# Pixquill

![Pixquill – Capture. Mark up. Share.](Art/readme-banner.png)

A free screenshot and markup tool for Windows. Capture any part of the screen, mark it
up, pin it on top, capture whole scrolling pages, record the screen as a video or GIF,
copy the text out of it, and search every capture you've ever taken by the words in it.

Pixquill is made by **Pierce Productions**. It is free and open source under the MIT licence (see `LICENSE`). It is not
affiliated with TechSmith (Snagit) or Microsoft (Snipping Tool). This is **version 0.9.3 Beta**;
see `CHANGELOG.md` for what's new.

> **Beta software.** Pixquill works well day to day, but it is still a beta: features may change
> between builds, you may hit bugs, and it is provided as-is with no warranty (MIT licence). Keep
> your own copy of any capture that matters, and please report problems with a short description
> and, if you can, a screenshot.

## Getting started

Run `Pixquill.exe`. It sits in the system tray. Press **Ctrl+Shift+X** (you can change
this in Settings), or click the tray icon.

New to it? Tray menu → **Practice the editor** opens a practice picture with a checklist that
ticks itself off as you try each tool.

On the capture screen:

| Do this | To |
|---|---|
| Drag | Capture an area |
| Click a window | Capture that window |
| Space | Capture the whole screen |
| R | Capture the same area as last time |
| Click **↓ Scrolling capture** on a window | Capture the whole scrolling page automatically |
| S, then drag | Scroll it yourself, then click Done |
| T, then drag | Copy the text instead of a picture |
| P, then drag | Pin the area on top of everything |
| V, then drag | Record a video or GIF of the area (see below) |
| Arrow keys | Nudge the pointer by 1 pixel (10 with Shift) |
| X | Turn the crosshair on or off |
| G | Show or hide a grid |
| Esc | Cancel |

The crosshair runs across the whole screen through the pointer, so you can line an area up with
things far away. Grid lines are 50 pixels apart, stronger every 100. Neither ends up in the picture,
and Pixquill remembers your choice.

Every capture is saved, copied to the clipboard and opened in the editor.

Tray menu → **Capture after a delay** waits 3 to 30 seconds first, so you can open a menu.

## Recording the screen

Press **V** on the capture screen (or tray menu → **Record the screen**) and drag the area. Then
pick **MP4** or **GIF**, the microphone and whether the mouse pointer shows, and click
**Record**. Stop with **Stop** or the capture hotkey. Afterwards you can play the recording, copy
the file to paste into a chat or email, or make a GIF from an MP4.

Recording is built in: Pixquill uses the video engine that comes with Windows (Media Foundation),
so there is nothing else to download or install. Only a microphone is recorded; sound playing on
the PC itself isn't.

## Editor

Press **F1** in the editor to see every shortcut. **More → Show tool names** puts short
names under the toolbar icons.

| Tool | Key | | Tool | Key |
|---|---|---|---|---|
| Select / move / resize | V | | Callout bubble | K |
| Arrow | A | | Text | T |
| Box | R | | Numbered steps | N |
| Oval | O | | Stamp (✔ ✘ ⚠ ★ ? i NEW) | P |
| Star | S | | Highlighter | H |
| Line | L | | Magnifier callout | M |
| Filled shapes on/off | F | | Spotlight | G |
| Crop | C | | Blur an area | B |
| Blur all text | Shift+B | | Blur private details | Ctrl+Shift+B |
| Curved arrow | Shift+A | | Pen (freehand) | D |
| Eraser | E | | | |

- Any tool can grab an existing shape: click it, then drag it or its handles.
- Shift keeps squares, circles and even stars, and snaps lines to 45°.
- Drag the middle handle of any arrow or line to bend it.
- **Image** rotates (Ctrl+R / Ctrl+Shift+R), flips, and resizes the picture or its canvas (Ctrl+Shift+S).
- Keys 1–8 pick a colour. Delete removes the selected shape. Esc steps back one thing at a time.
- Ctrl+Z / Ctrl+Y undo and redo. Ctrl+C copies. Ctrl+P pins. Ctrl+Shift+C copies the text.
  Ctrl+Enter saves, copies and closes.
- **Zoom** with − / + / Fit at the bottom right, the + and − keys, Ctrl+1 (100%), Ctrl+0 (fit),
  or Ctrl+mouse wheel. Hold **Space and drag** (or drag with the middle button) to move around.
- **More → Show grid** (Ctrl+G) puts a grid over the picture to help line things up. It is never saved
  or copied with the picture.
- **Effects** adds a border, drop shadow, rounded corners or a torn edge, and can make the
  saved or copied picture smaller for email and chat.
- **Blur private details** looks for dates, phone numbers, emails and ID numbers. It can't
  spot names or addresses, so always check before sharing.

## Recent captures

The strip on the right of the editor shows your newest captures (F9 hides it).

- Click one to edit it. Type in the search box to find words inside your captures.
- Drag a thumbnail out to share it as a file. Ctrl/Shift-click to pick several, then drag,
  delete, copy or **Combine** them into one picture (right-click).
- Click the ☆ on a thumbnail to keep it at the top. Hover for a bigger preview.
- Point at one and press Delete to delete it; **Undo** appears for a few seconds.
- Alt+↑ / Alt+↓ steps to the newer / older capture.

## Library

Tray menu → **Library**. It shows thumbnails of every capture. You can search by any words
that appear in the pictures, by file name or by date.

## Building from source

It needs only Windows 10 or 11, with no SDK or downloads. In PowerShell:

```powershell
.\Build.ps1
```

This compiles `Pixquill.cs` with the .NET Framework compiler built into Windows, then
starts the app. The pictures in `Art\app` are built into the exe; `Tools\Cut-Art.ps1`
makes them from the originals in `Art\originals`.

Self-tests that don't touch your screen:

- `Pixquill.exe selftest <folder>` draws test pictures of each window.
- `Pixquill.exe stitchtest <folder>` checks that scrolling capture joins pages exactly.
- `Pixquill.exe practicetest <folder>` runs through the practice checklist and saves pictures of it.

## Notes

- Pixquill never sends your pictures anywhere. See `PRIVACY.md`.
- Antivirus or Windows SmartScreen may warn about an app that captures the screen and
  uses a global hotkey. The beta exe is signed with a self-signed Pierce Productions
  certificate, which Windows doesn't trust yet, so it still shows "Unknown publisher".
  The full source is here to check.
- Scrolling capture works best when you select just the part that scrolls. Pages with
  videos or animations can stop it early.
