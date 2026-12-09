# Pixquill privacy notice

Pixquill runs entirely on your own PC. It has no account, no analytics, no ads and
no update checks, and it never sends your pictures or anything else over the internet.

## What Pixquill keeps on your PC

| What | Where | Why |
|---|---|---|
| Your captures | The folder you chose in Settings (default: `Pictures\Pixquill`) | So you can find them again |
| The words found in each capture | `%LOCALAPPDATA%\Pixquill\text-index.tsv` | So the Library and Recent search can find them |
| Settings | `%LOCALAPPDATA%\Pixquill\settings.json` | Remembering your choices (including the last area you captured) |
| Starred captures | `%LOCALAPPDATA%\Pixquill\starred.txt` | Keeping them at the top of the Recent strip |
| Just-deleted captures | `%LOCALAPPDATA%\Pixquill\deleted\` | Held for a few seconds so Undo works, then sent to the Recycle Bin |
| Recording in progress (GIF only) | `%LOCALAPPDATA%\Pixquill\rec-temp.mp4` | The GIF is made from it, then it is deleted |
| Error log | `pixquill.log` next to `Pixquill.exe` | Fixing problems |

Text is read from pictures with the text recognition built into Windows, on your PC.
Screen recordings are saved in the same captures folder. The microphone is only used while you
record, and only if you picked one on the record bar.
None of these files are encrypted. Anyone who can sign in to your Windows account can
open them. Delete them whenever you like.

## Private information

**Blur private details** (Ctrl+Shift+B in the editor) looks for dates, phone numbers,
emails and ID numbers and blurs them. It can miss things, such as names and addresses,
so always check a picture before you share it. Ask your employer before using Pixquill
on work screens, especially anything with patient information.