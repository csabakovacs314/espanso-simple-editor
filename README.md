# Espanso Simple Editor 0.1.9

Edit your Espanso snippets one at a time, as text, in a PhraseExpress-style window with a dark theme. You never see YAML. On save the editor writes valid Espanso YAML back, and Espanso reloads it by itself.

Idea by Csaba Kovacs.

## Run it

There are three packages. Pick one:

- **Small** (`EspansoSimpleEditor-0.1.9-small.zip`, under 1 MB): just `EspansoSimpleEditor.exe`. It needs the Microsoft .NET 10 Desktop Runtime. A .NET 10 SDK includes it.
- **With .NET** (`EspansoSimpleEditor-0.1.9-with-dotnet.zip`, about 57 MB): the same exe plus Microsoft's official .NET 10 Desktop Runtime installer. Run `Start.bat` once: if the runtime is missing, it says so in plain words and runs the installer (Windows asks for permission; answer Yes), then starts the editor. After that, start the exe directly or keep using `Start.bat`.
- **Portable** (`EspansoSimpleEditor-0.1.9-portable.zip`, about 57 MB): unzip the folder anywhere and run `EspansoSimpleEditor-portable.exe`. It runs on any 64-bit Windows with nothing to install and no admin rights. It is larger because .NET is inside it. Keep the few DLL files next to the exe: they are there so nothing has to be unpacked into %TEMP% at start, which some company PCs block.

The exe is not code-signed, so Windows SmartScreen may warn the first time ("Windows protected your PC"). Click "More info", then "Run anyway".

## Build it

Double-click `BUILD.bat`. It needs the .NET 10 SDK (the runtime alone cannot build) and says where to download it if it is missing. It then runs `tools\package.ps1`, which:

1. reads the version from `src\EspansoEditor.App\EspansoEditor.App.csproj`,
2. runs the tests and stops if one fails,
3. stops with a clear message if the editor is still running (close it first),
4. empties `dist\` and makes:
   - `dist\small\EspansoSimpleEditor.exe`
   - `dist\portable\` (`EspansoSimpleEditor-portable.exe`, its DLLs and a `README.txt`)
   - `dist\with-dotnet\` (the small exe, `Start.bat`, `README.txt` and the runtime installer)
   - `dist\snipconv\snipconv.exe` (the checker, see below)
   - the three zips above, in `dist\`, plus `dist\EspansoSimpleEditor-portable.zip` (the portable zip under a name that stays the same between versions; the guides link to it)
5. prints what it made, with sizes.

The runtime installer is downloaded once from `https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe` into `.cache\` and reused. If the download fails, the other packages are still made and the build warns that the with-dotnet package is missing. `tools\package.ps1 -RefreshRuntime` downloads it again.

## Using it

1. **Open:** the app asks Espanso where its folder is (`espanso path`), or you pick the folder yourself. Tick "Open this folder automatically next time" to skip this step later.
2. **Library (left):** every match file is a folder. Comment lines like `# --- Customer Communication ---` show up as groups. `_` files are tagged "not auto-loaded" and installed packages are read-only.
3. **Snippet (right):** click a snippet to open it in a tab. With the keyboard, the arrow keys move through the library without opening anything; Enter opens the selected snippet. "Own window" pops it out into a separate window. Each snippet has:
   - a description, shown in Espanso's search bar
   - where it is saved (file and group)
   - the text
   - triggers, "only as a whole word", "follow the case I type", "end with a line break", and the typing method
   - a note when a trigger blocks a longer one (see below)
4. **Format:** each snippet has a format switch above its text:
   - **Plain text:** typed as it is.
   - **Jira Cloud (Markdown):** you see real bold, italic, code, headings and lists; it is saved as Markdown text (`**bold**`, `* ` bullets, `### ` headings, `` `code` ``), which Jira Cloud turns into formatting. Snippets already written this way open in this format by themselves.
   - **HTML (formatted paste):** the same formatting, saved as Espanso `html:` and pasted as rich text. Good for Outlook, Word and Jira. HTML snippets cannot ask when typing.
   - The B, I, `</>`, H1 to H3, ¶ and list buttons appear for the two formatted options; Ctrl+B and Ctrl+I work there too. Switching to Plain text keeps the words and drops the formatting (bullets become "• ").
5. **Insert:** adds a date, time, clipboard, cursor position, a question Espanso asks first ("ask when typing"), PowerShell output, a random choice or a global variable. They appear as coloured chips. Double-click a chip to change it.
6. **Save:** Ctrl+S. Saving (and loading) runs in the background; the window waits until it is done. Espanso picks the change up by itself. "Reload Espanso" is only needed if `auto_restart` is off.
7. **Triggers… (toolbar):** the trigger box. "All snippets…" next to "Only as a whole word" opens it too.
   - **When to switch whole word on by itself:** "Only where needed" (the default) turns it on automatically when a trigger you add would block a longer one, and tells you. "Always" makes every new snippet whole word; "Never" leaves it off.
   - **Only where needed (button):** whole word just for the short triggers that already block longer ones. This is the recommended fix for an existing file.
   - **All snippets:** "Set all to whole word" or "Set all to none". Usually not what you want: with all on, every trigger waits for a space or Enter, and that character stays after the text, so multi-line templates end with an extra space.
   - **Undo** reverses the last of these. Nothing is written until Ctrl+S.

## Whole word, and triggers that block each other

Espanso expands a trigger the moment you finish typing it. If one trigger is the start of another (`/jira` and `/jirauao`), the short one always fires first, so the long one can never be typed. The library marks both with a warning sign, and the snippet explains it.

"Only as a whole word" (Espanso `word: true`) fixes it: the trigger then fires only after a space, Enter or punctuation, and that character stays after the text. Switching it changes one line per snippet in the file (`word: true` is added or removed), nothing else. If that line has a comment, the snippet is rewritten instead so the comment is kept.

The check also covers `left_word` / `right_word` snippets, a snippet whose own triggers block each other (`:br` and `:brx`), and "follow the case I type" triggers (`:ty` also fires on `:Ty`).

Keys: Ctrl+S save, Ctrl+N new snippet, Ctrl+F search, Ctrl+W close tab, Enter in the library opens a snippet.

Unsaved changes are never dropped without asking: not when you close the window, change folder or reload, and not when Windows signs out, restarts for an update or shuts down. Then the editor holds Windows up where Windows allows it, shows "Espanso Simple Editor: unsaved changes" on the Windows screen, and asks whether to save.

## How it keeps your files safe

- **Only changed snippets are rewritten.** Comments, blank lines, the order of everything and every snippet you did not touch stay byte-for-byte the same. Switching "only as a whole word" changes just that one line, and a snippet you changed and then changed back is not written at all.
- **Every save is checked first.** The new file is read back and compared with what is on screen. If anything would come out differently, or a file you did not touch would change, nothing is saved and you are told why.
- **Changes on disk are caught.** If a file changed on disk since you opened it (another editor, a package install), the app asks before overwriting.
- **A backup comes first.** Each save copies the current files to `%LOCALAPPDATA%\EspansoSimpleEditor\backups\<date-time>\`, outside the Espanso folder so Espanso never loads them. The last 30 saves are kept.
- **Writes are atomic.** New files are written next to the originals and then swapped in, so Espanso never reads a half-written file. If a swap fails partway, press Ctrl+S again and choose to save anyway.
- **Unknown features are left alone.** Snippets that use things the form does not cover open read-only and are kept exactly as they are: images, Espanso `markdown:`, HTML with anything beyond bold, italic, code, headings and lists (links, tables, styles), regex triggers, choice lists in forms, scripts, and date offsets. The same goes for whole files that use YAML anchors, compact `[ ]` lists, or are not valid UTF-8.

## Check before you trust it: snipconv

`snipconv` shows what the editor sees in your files and re-saves every snippet in memory to prove it reads back identically. It never writes to your Espanso folder.

```
dist\snipconv\snipconv.exe check "%APPDATA%\espanso"
dist\snipconv\snipconv.exe resave "%APPDATA%\espanso\match\base.yml" "%TEMP%\base-resaved.yml"
```

## If the Espanso status or folder looks wrong

The status pill's tooltip says how it decided. Every espanso command the app runs is logged in `%LOCALAPPDATA%\EspansoSimpleEditor\espanso-cli.log`.

## Look

The app uses a dark theme: Windows 11 style dark controls and a dark title bar (Windows 10 20H1 or later). Windows' own message boxes and the folder picker follow your Windows setting. With a Windows high contrast theme on, the app uses the high contrast colours instead.

The window opens where you left it, at the same size (or maximized). If that spot is no longer on a screen, for example after unplugging a monitor, it opens in the middle of the main screen, and it is never larger than the screen.

## Not in 0.1 yet

- **Links and tables** in formatted snippets.
- **Drag and drop:** moving snippets between groups. Use "Saved in" instead.
- **Backups:** there is no in-app backup browser. The backup folder is listed above.
- **Profiles:** editing `config\` app-specific profiles.
- **Copy and paste:** copying text pastes it as plain text, so chips are not carried across.

## Guides for colleagues (Jira)

`docs\` holds a short and a full guide to Espanso and this editor, with mockup screenshots in `docs\images\`:

- **Jira Cloud:** paste the `.md` file, then drag the pictures in.
- **Jira Server or Data Center:** attach the pictures, then paste the `.jira.txt` file in the Text (wiki markup) tab.

`docs\README-JIRA.txt` has the steps.

To put a guide on a Confluence Cloud page (pictures attached, parent page confirmed first), or to make the `.jira.txt` files again after editing a guide, use [confluence-publisher](https://github.com/csabakovacs314/confluence-publisher). It has its own repo now.

## Project layout

- `src\EspansoEditor.Core`: reading, writing, checking and saving, plus the main window's state (`Session\`: open snippets, selection, where new snippets go, settings). No UI, fully tested.
- `src\EspansoEditor.App`: the WPF window. Colours live in `App.xaml`.
- `src\snipconv`: the command-line checker.
- `docs\`: guides for Jira, pictures and the mockup they are drawn from.
- `tools\package.ps1` and `packaging\`: the build behind `BUILD.bat`, and `Start.bat` and `README.txt` for the with-dotnet package.
- `tests\EspansoEditor.Tests`: 246 tests, including your file's style (groups, trailing spaces, no final line break).
