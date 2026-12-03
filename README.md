# ![InferShot](assets/infershot-logo.png)

InferShot is a Windows 11 screenshot tool for code review, design feedback,
and bug reports. Press **PrintScreen**, select a region, and mark up what needs
attention before you save or share it.

[Download InferShot 2.1 for Windows 11 x64](https://github.com/inferixon/infertools-infershot/releases/download/v2.1/Infershot-Setup-2.1-x64.exe).
The unsigned installer runs for the current user without administrator rights.
The [installer release page](https://github.com/inferixon/infertools-infershot/releases/tag/v2.1)
includes the SHA-256 checksum and a command to verify the installer provenance.

Right-click the InferShot tray icon and choose **Help** for the in-app guide
to capture, annotation, Screenshot Manager, and Settings. Press **F1** inside
an InferShot window to close the open tools and switch to Help.

![Code review in the InferShot capture frame with the annotation toolbar, an active text box, and its input-language badge](assets/infershot-qa-demo.png)

## Capture and annotate

- Move or resize the selection and mark it up with freehand strokes, lines,
  arrows, double arrows, rectangles, stamps, and multiline text.
- The selection and its toolbar stay on the monitor where the drag starts.
- Choose a color and stroke width. Undo, redo, or clear annotations in the frame.
- Insert color emoji inline with text, including in saved captures.
- Save numbered PNG or JPEG files. Clipboard copying starts enabled.

| Action | Default |
| --- | --- |
| Open region capture | `PrintScreen` |
| Capture the monitor under the pointer | `Ctrl+PrintScreen` |
| Open Screenshot Manager | `Shift+PrintScreen` |
| Save the selection | `Enter` |
| Commit multiline text | `Ctrl+Enter` |
| Cancel the current edit or capture | `Esc` |
| Undo / redo | `Ctrl+Z` / `Ctrl+Shift+Z` |

Start a line with `Ctrl+left-click` and finish with a left click. For an arrow,
use `Ctrl+right-click` to start and a right click to place the tip.

![Design review in InferShot with the double-arrow tool selected, spacing feedback, a missing button, and a positive note](assets/infershot-design-demo.png)

## Screenshot Manager

Browse captures and sheets, select images, and copy a contact sheet or export
a ZIP. Double-click the filename inside a thumbnail to rename it.
**Copy sheet** also saves a numbered
`ScreenSheet-*` file in the screenshot folder using the configured image format.
The main trash button acts on the current selection. Deleted images move to
`%LOCALAPPDATA%\Infershot\Trash` for recovery.

![Screenshot Manager with thumbnail filenames and quick Copy and Delete actions](assets/infershot-manager.png)

## Settings

Open **Settings** from the tray. Set the screenshot folder, format, JPEG quality,
hotkeys, colors, and annotation font. In **Toolbar icons**, reorder or hide
tools and add a custom stamp from a symbol, image, or pasted Unicode emoji.
Removing a stamp from the toolbar keeps its image file available to other configs.
Pasted Unicode 17.0 emoji use the bundled Noto Color Emoji artwork offline.
Export SVG artwork to PNG before importing it as a stamp. WebP requires a
Windows WebP decoder.
Click the stamp dialog's checkmark to add an emoji, then use **Apply** to save
Settings.

In **Capture**, use **Start with Windows** and **Apply** to change autostart
for your Windows account. Setup offers the same option during installation.

Each Windows account has its own config at
`%LOCALAPPDATA%\Infershot\config.json`. Captures go to **Pictures → Screenshots**
by default.

## Build and run

InferShot uses C# and WPF. On Windows 11 x64, install the .NET SDK pinned in
[`global.json`](global.json), then run these commands from the repository root.

```powershell
dotnet publish src/Infershot/Infershot.csproj -c Release -r win-x64 --self-contained true -o out/publish
.\out\publish\Infershot.exe
```

The self-contained build includes the .NET Desktop Runtime. You can also build
a per-user installer with [Inno Setup 6.7.4](https://jrsoftware.org/isdl.php).

```powershell
.\scripts\build-release.ps1 -OutputDirectory .\out\installer -InnoCompiler 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

Release versions use `major.minor` as recorded in [VERSION](VERSION). GitHub tags use `v<major.minor>`. Use a
new output directory. The script builds an unsigned installer and prints its
SHA-256.

### Reinstall and uninstall

Setup installs for the current Windows user without requiring administrator
rights. The default location is `%LOCALAPPDATA%\Programs\InferShot`.
Start menu shortcuts are selected by default. You can also choose a desktop shortcut.

Updates retain your settings and stamps automatically. If you uninstall and
later reinstall, Setup offers to reuse the previous settings and stamps or
start fresh. Starting fresh moves them to an `InferShot-backup-…` folder in
`%LOCALAPPDATA%`. Uninstall keeps settings and stamps unless you choose to
delete them. Screenshots, sheets, and files in recovery remain in place.
Silent setup and uninstall retain your data.

The standalone app checks GitHub for stable releases in the background. When a
newer Windows installer is available, a window can open its release page in
your browser. The check sends no screenshots, settings, or usage data.

See the [changelog](CHANGELOG.md), [license](LICENSE), and
[security policy](SECURITY.md).

### Code signing policy

GitHub installers are currently unsigned.

- Maintainer, reviewer, and signing approver – [inferixon](https://github.com/inferixon).
- Privacy – InferShot processes screenshots and annotations locally. It does not send screenshots, settings, or usage data over the network.
