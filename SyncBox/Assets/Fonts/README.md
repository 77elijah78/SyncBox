# Persian font — drop it here once

Put a font file that contains Persian letters (`.ttf` or `.otf`) in this folder, for example
`Vazirmatn-Regular.ttf`, `IRANSans.otf` or `Sahel.ttf`, then rebuild SyncBox.

`SyncBox.csproj` copies every font in this folder to a `Fonts` folder next to `SyncBox.exe`
(`Link="Fonts\%(Filename)%(Extension)"`), and `UserFonts.TryApply()` picks the first file there
that has Persian glyphs and makes it the interface font for the whole window. Nothing is
installed on the machine and there is no setting to change — build once, and every copy of the
app you ship has the same font.

Notes:

- The font must carry Persian letters; a Latin-only file is skipped and the next one is tried.
- Delete the file and rebuild to fall back to the theme's `Segoe UI, Tahoma` list.
- `%LOCALAPPDATA%\SyncBox\Fonts` is still read as a fallback, for trying a font without a
  rebuild. The folder next to the exe wins when both contain a font.
