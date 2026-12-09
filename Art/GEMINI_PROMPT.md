# Pixquill Art – Gemini Prompts

Pixquill is a free Windows screenshot tool: capture an area, mark it up (arrows, boxes, callouts, numbered steps, blur, magnifier), copy text out of pictures, pin pictures on top of the screen, and search a library of past captures.

**How to use this Doc:** paste one prompt at a time into Gemini. Attach the reference pictures from this Drive folder where a prompt says so. Save each result into this same folder ("Pixquill Art") with the file name given, and tell Claude when they're there. Claude will cut them to size and wire them into the app.

**Reference pictures in this folder**
- `ref-current-logo.png` – today's logo, drawn by code (blue rounded square, white capture corners, yellow dot).
- `ref-editor.png` – the editor window (dark theme, toolbar along the top).
- `ref-settings.png` – the Settings window, to show the dark look.

**Look for everything (the house style)**
- Colors: bright blue #0096FF fading to deep blue #0060C8, white, one warm accent of sunny yellow #FFD600. Dark UI background #1E1E1E / #2B2B2B.
- Clean, modern, flat with a soft gradient; rounded corners; no photo-realism, no 3D clay, no text inside icons unless the prompt says so.
- Original artwork only. It must not look like Snagit, Greenshot, ShareX, Lightshot or the Windows Snipping Tool, and must use none of their shapes or colors.
- Transparent background (or plain white if transparency isn't possible), centered, nothing touching the edges.

---

## 1. App logo – `pixquill-logo.png` (1024×1024)

Attach `ref-current-logo.png`.

> Design a modern Windows app icon for "Pixquill", a free screenshot and markup tool. Keep the spirit of the attached icon: a rounded-square tile with a blue gradient from #0096FF (top left) to #0060C8 (bottom right). Inside, four white rounded corner brackets frame a capture area. Replace the yellow dot with a small, elegant writing quill (feather pen) in white with a sunny yellow #FFD600 nib, set diagonally from lower-left to upper-right, its nib touching the center of the frame, as if signing the screenshot. Flat style with a very soft inner glow, crisp edges, no text, no drop shadow outside the tile. It must still read clearly when shrunk to 16×16 pixels, so keep shapes bold and simple. 1024×1024, transparent background around the tile.

Make 3 variations and pick the clearest one at small size.

## 2. Small tray icon – `pixquill-tray.png` (512×512)

Attach the logo you picked from prompt 1.

> Make a simplified version of the attached Pixquill logo meant to be shown at only 16×16 and 24×24 pixels in the Windows taskbar notification area. Drop all fine detail: keep only the blue rounded tile, four thick white corner brackets and a bold, simple yellow quill shape (or a yellow dot if the quill turns to mush). Very thick strokes, high contrast, no gradients thinner than a pixel at 16px. 512×512, transparent background.

## 3. Editor toolbar icons – `pixquill-tools.png` (one sheet)

Attach `ref-editor.png` so Gemini sees the dark toolbar.

> Design a matching set of 24 toolbar icons for a dark-themed screenshot editor, laid out in a grid of 6 columns × 4 rows on a plain dark #2B2B2B background, with generous even spacing so each icon can be cut out. Style: white line icons, 2px rounded strokes at 24×24 size, consistent corner radius, one tiny touch of #FFD600 yellow or #0096FF blue as an accent where it helps. In order, left to right, top to bottom:
> 1 Select (mouse pointer), 2 Arrow (diagonal arrow), 3 Box (rectangle outline), 4 Oval (ellipse outline), 5 Star (five-point star outline), 6 Line (diagonal line),
> 7 Filled shapes (solid square), 8 Callout (speech bubble with a tail), 9 Text (capital T), 10 Numbered steps (circle with the number 1), 11 Highlighter (marker pen with a yellow stroke), 12 Magnifier (magnifying glass with a small plus),
> 13 Spotlight (circle of light in a dim square), 14 Blur (pixelated checker square), 15 Blur text (lines of text that turn into pixels), 16 Crop (crop corners), 17 Undo (curved arrow left), 18 Redo (curved arrow right),
> 19 Ask AI (small sparkle star next to a speech bubble), 20 Copy text (page with lines and a "T" corner), 21 Copy (two overlapping pages), 22 Pin (push-pin), 23 More (three dots), 24 Done (check mark in blue).
> No labels or text under the icons. Every icon the same visual weight.

## 4. Tray and right-click menu icons – `pixquill-menu.png` (one sheet)

> Same style as the toolbar set (white 2px rounded line icons, tiny yellow/blue accents) but drawn for 16×16 pixel menu items, so even simpler and bolder. Grid of 5 columns × 2 rows on dark #2B2B2B, evenly spaced: 1 Capture (corner brackets with a plus), 2 Capture text (corner brackets around the letter T), 3 Library (stack of photos with a magnifying glass), 4 Settings (gear), 5 Open folder (folder),
> 6 Pin to screen (push-pin over a photo), 7 Save as (down arrow into a tray), 8 Show in folder (folder with an arrow), 9 Recycle (trash can), 10 Quit (power symbol). No text.

## 5. Library empty state – `pixquill-library-empty.png` (800×500)

Attach `ref-settings.png` for the dark look.

> A friendly, minimal illustration for the empty state of a screenshot library window with a dark #1E1E1E background. A small stack of blank picture cards with rounded corners, the top one framed by white capture corner brackets, and a little white-and-yellow writing quill resting beside the stack. Soft blue #0096FF glow behind the stack. Flat vector style, calm and tidy, lots of empty space, no text. 800×500.

## 6. Ask AI "thinking" picture – `pixquill-ask-thinking.png` (600×300)

> A small flat illustration on a dark #1E1E1E background for "the AI is reading your picture": a screenshot card with capture corner brackets and a magnifying glass passing over it, three small yellow #FFD600 sparkles drifting up from it. Blue and white palette, minimal, no text, no robot faces, no brand logos. 600×300.

## 7. Welcome / first-run banner – `pixquill-welcome.png` (1200×400)

Attach the logo from prompt 1.

> A wide welcome banner for the first time someone opens Pixquill. Dark #1E1E1E background with a soft blue #0096FF to #0060C8 glow on the left. On the left third, the attached Pixquill logo, large. On the right, a light, abstract collage that hints at what the app does: a floating screenshot card with a red arrow and a numbered blue circle "1" drawn on it, a yellow highlighter stroke, a speech-bubble callout, and a pinned card with a small push-pin. Clean flat style, no readable words except leave empty space at the bottom right where the app will draw its own text. 1200×400.

## 8. README / GitHub header – `pixquill-readme-banner.png` (1280×640)

Attach the logo from prompt 1 and `ref-editor.png`.

> A header image for the GitHub page of a free, open-source Windows screenshot tool called Pixquill. 1280×640 (it doubles as the social preview image, so keep important parts away from the outer 40 pixels). Left side: the attached logo and the word "Pixquill" in a clean modern sans-serif, white, with the short line "Capture. Mark up. Share." under it in light gray. Right side: a tilted, slightly 3D-perspective mock of the attached editor window with a few annotations on it (arrow, box, numbered steps, callout bubble). Background: deep blue gradient #0060C8 to #00204A with faint grid dots. Do not include any real company logos or other app names. Spell "Pixquill" exactly like that.

## 9. Spare idea – capture flash – `pixquill-flash.png` (400×400)

> A tiny celebratory "snap!" burst used for half a second when a screenshot is taken: four white capture corner brackets snapping inward with short yellow #FFD600 spark lines bursting outward from the center. Flat, bold, transparent background, no text. 400×400.

## 10. More icons – `pixquill-icons2.png` (one sheet)

Attach `pixquill-tools.png` (the toolbar sheet Gemini made) so the new icons match it exactly.

> Design 8 more icons that match the attached icon sheet exactly: white line icons with 2px rounded strokes, the same corner radius and visual weight, one tiny touch of #FFD600 yellow or #0096FF blue where it helps. Lay them out in a grid of 4 columns × 2 rows on a plain dark #2B2B2B background with generous even spacing so each can be cut out. They are shown at only 16–18 pixels, so keep every shape bold and simple. In order, left to right, top to bottom: 1 Scrolling capture (a tall page inside capture corner brackets with a down arrow), 2 Capture in 3 seconds (a stopwatch), 3 Close all pins (a push-pin with a small x beside it), 4 Edit (a pencil), 5 See-through (two overlapping squares, the front one drawn faint and see-through), 6 Actual size (a square with the text 1:1 inside), 7 Spotlight (a bold dashed rounded square with a solid white circle in the middle and a tiny yellow sparkle; it must read clearly at 16 pixels), 8 Recent (a clock face with a curved arrow around it). No labels or other text.
