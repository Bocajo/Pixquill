# Pixquill changelog

## 0.9.3 Beta – 16 December 2026

- Pixquill now names its maker, **Pierce Productions**: a small wordmark on the welcome / About window,
  Company and Copyright in the exe's file details, and a line in the README, LICENSE, user guide, handbook and
  IT fact sheet. Nothing else changed: same features, same files touched, still no network code.
- The exe is now signed (Authenticode) with a self-signed **Pierce Productions** certificate. Windows
  doesn't trust a self-signed certificate, so it still says "Unknown publisher" until it is signed
  with a certificate from a certificate authority.

## 0.9.2 Beta – 14 December 2026

- **Crosshair** on the capture screen: lines run across the whole screen through the pointer, so you can
  line an area up with things far away. **X** turns it off or on.
- **Grid** on the capture screen (**G**) and in the editor (**Ctrl+G**, or More → Show grid), with a line
  every 50 pixels and a stronger one every 100. It is never part of the saved or copied picture.
- The bar of keys at the top of the capture screen shrinks to fit small or scaled-up screens.

## 0.9.1 Beta – 8 December 2026

### Recording is built in
- **No more ffmpeg.** Video and GIF recording now use Media Foundation, the video engine that comes
  with Windows, so there is nothing else to download or install. MP4s are H.264 video with AAC sound.
- The graphics card's video encoder is used when there is one, with Windows' own encoder as a fallback.
- GIFs are made by Pixquill itself: only the parts of the picture that change are stored, so they
  are smaller.
- If the microphone can't be used, the video is still recorded and the record bar and the
  "recording saved" window say why.

## 0.9 Beta – 8 December 2026

The first build shared outside home. It is a **beta**: it works, but features may still change and
you may find bugs. This build was called 1.2 for a day; the two earlier private test builds
(then 1.0 and 1.1) are now listed as 0.7 and 0.8. Please report anything odd.

### Record the screen
- **Record a video or GIF**: press **V** on the capture screen (or tray menu → **Record the screen**),
  drag the area, pick MP4 or GIF, then click **Record**. A 3-2-1 countdown runs first.
- Stop with **Stop** or the capture hotkey again. A window then shows the first frame with
  Play, Show in folder, Copy file (paste it into chat or email), Make a GIF and Delete.
- Optional **microphone** sound in MP4s, and you can show or hide the mouse pointer. Sound playing
  on the PC itself isn't recorded yet.
- Recording uses **ffmpeg**, a free tool Pixquill doesn't include. If it isn't found, Pixquill
  says how to get it (`winget install Gyan.FFmpeg`) or lets you pick `ffmpeg.exe`.
- `Pixquill.exe record` starts a recording from a shortcut or launcher.

### Editor
- **Pen** (D): draw freehand. Drag the corners of a stroke to stretch it.
- **Eraser** (E): rub over marks to remove them. Ctrl+Z brings them back.
- **Curved arrow** (Shift+A). Every arrow and line now has a middle handle: drag it to bend
  the line, or drag it back onto the straight line to straighten it again.
- **Image** menu: rotate right (Ctrl+R) or left (Ctrl+Shift+R), flip, and
  **Resize picture or canvas** (Ctrl+Shift+S) by pixels or percent, or add space around it.

### Capturing
- **Capture after a delay**: 3, 5, 10, 15 or 30 seconds, with a countdown in the corner of the
  screen (click it to cancel).

### Practice
- **Practice the editor** (tray menu, or **Practice** on the welcome window) opens a made-up order
  screen with a checklist of 8 things to try: arrow, box, numbered steps, a note, blur, highlight,
  bending an arrow, and undo/redo. Each step ticks itself when you do it. Nothing is saved.

### New icons
- New Gemini-drawn icons for the Pen, Eraser and Curved arrow tools, the Image menu (rotate,
  flip, resize), the recording bar (Record, Stop, pointer, microphone) and the tray's
  **Record the screen**. The Record button is now dark with a red outline, so its red dot shows.


## 0.8 – 5 December 2026 (private test build, was "1.1")

### New look
- New app icon, tray icon and toolbar and menu icons.
- A welcome window the first time you start it (also in the tray menu as **About Pixquill**).
- The tool you're using is shown in blue.

### Recent captures beside the editor
- A **Recent** strip on the right of the editor shows your newest captures under day headings
  (Today, Yesterday, This week…), with a short title taken from the words in each picture.
- Click one to edit it; your marks on the current picture are saved first.
- **Search** box: finds words inside your captures, file names and dates.
- **Drag** thumbnails out into email, chat or Explorer as files.
- **Ctrl/Shift-click** to pick several, then drag, delete, copy, or **Combine** them into one
  picture (side by side or one under another).
- **Star** captures to keep them at the top.
- **Delete** while pointing at a thumbnail, with **Undo** for a few seconds afterwards.
- Hover for a bigger preview. **Alt+↑ / Alt+↓** steps to the newer or older capture.
  **F9** hides or shows the strip.

### Editor
- **Stamps** (P): tick, cross, warning, star, question, info and NEW stickers.
- **Effects** menu: border, drop shadow, rounded corners, torn bottom edge, and a smaller size
  when saving or copying (at most 1600 / 1200 / 800 px wide, or half size).
- **Blur private details** (Ctrl+Shift+B): blurs dates, phone numbers, emails and ID numbers.
  Always check names and addresses yourself.
- **View zoom**: − / % / + / Fit in the bottom bar, + and − keys, Ctrl+1 for 100%, and
  Ctrl+mouse wheel zooms toward the pointer.
- **Move around** a zoomed picture by holding Space and dragging, or dragging with the middle
  mouse button.
- **F1** shows every keyboard shortcut. **More → Show tool names** puts short names under the icons.
- The magnifier tool has its own icon and goes back to Select after you place one, and
  **Esc** steps back one thing at a time before it closes the window.

### Capturing
- **R** on the capture screen (or **Capture the last area again** in the tray menu) takes the
  same area as last time.
- A small "snap" flash when the editor is turned off and a capture is just saved and copied.

### Removed
- **Ask AI** (Gemini / Claude) is gone. Pixquill no longer sends anything off your PC.

### Fixes
- The editor no longer jumps back to the top-left corner of a zoomed picture when you click into it.

## 0.7 – 4 December 2026 (private test build, was "1.0")

First version: area, window, full-screen and scrolling captures; markup tools; copy text;
pins; the Library with word search.
