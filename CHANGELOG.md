# Changelog

## 0.1.9 (2026-12-02)

A review of the whole code found about 30 problems; all are fixed, each with a test where the code can be tested. 246 tests (109 before). A second independent review then checked the fixes with about 60,000 random edits and saves: no lost or changed snippet; the four small issues it found are fixed too.

**Saving your files**
- Editing a snippet no longer reorders its variables. Espanso works them out in the listed order, so a PowerShell variable that reads an earlier one now still sees it. The save check now notices a reordering.
- One broken or locked file no longer stops the whole folder from loading; that file opens read-only with the reason.
- HTML snippets keep their own markup when another field is edited, and an edited body keeps the file's `<p>` paragraphs.
- Saves are flushed to disk before files are swapped (safe against a power cut), and a file held by OneDrive or antivirus is retried before giving up.
- Backups: only the app's own backup folders are ever cleaned, the backup just made is never deleted, and backups are kept for at least 7 days plus the oldest copy of each file. Folder names are now in UTC (they end in Z).
- Edits that could never be saved now work: a comment like `# --- old ---` inside a snippet, a new snippet after a `|+` block, literal `{{` in the text. Literal `\{\{` is refused with an explanation, because Espanso cannot type it.
- Untouched lines keep their own line endings in files with mixed endings. `replace: null` opens as empty text instead of the word "null".
- A save never crashes the app: it reports honestly whether nothing or part was written.
- Big folders save fast again (a whole-word change on 10,000 snippets: about 1 s, was 6.7 s).
- snipconv `resave` refuses to write over its input and only writes when its check passes.
- Espanso commands start the real cmd.exe from the Windows folder, so a planted espanso.bat next to the exe cannot run. A hung command is stopped with all its child processes, and output already received is kept.

**Formatted text**
- Bold inside italic, bold next to punctuation or inside a word, and bold or italic ending in a space now save correctly in Jira and HTML snippets (no more stray `**`). Old damaged Jira text heals on the next save.
- HTML: a bold first word like "1. Install" and lines starting with spaces no longer turn into lists; extra spaces and tabs keep their width when pasted.
- Copy, cut and drag keep {{date}} and other chips inside the editor. F2 or the right-click menu changes a chip.
- Switching to HTML shows what HTML will really paste (nested lists flattened, with a note).
- Hand-written HTML that the editor cannot show faithfully now opens read-only instead of being changed.
- Numbered lists renumber after deleting or moving items; making a heading a list removes the heading look.
- New warning: clipboard or PowerShell output in an HTML snippet loses its line breaks.
- Undo right after pasting chips can no longer leave hidden placeholder characters in the saved text.
- Typing stays fast with big snippets and many tabs (checks run 200 to 250 ms after you stop typing). Text typed in the "new trigger" box is kept even if you did not press Enter.

**The window**
- A new snippet made after "Change folder" or a reload goes into the open folder (it could vanish before).
- Windows sign-out, restart or update with unsaved changes asks first.
- The window always fits the screen and reopens at its last size and position.
- Arrow keys in the library only move; click or Enter opens.
- After a partial save (one file held by OneDrive or antivirus), the next Ctrl+S simply saves the rest, without a false "changed on disk" question.
- A file that ends without a line break after a block with `word: true` above it can now get new snippets.
- The window can be closed while a folder is still loading (only a running save makes it wait).
- Load and save run in the background with a busy note; a failed reload keeps the current folder open; Reload Espanso cannot run twice at once; error messages no longer repeat endlessly.
- Screen readers get proper names for the library, buttons and boxes; high contrast mode uses the Windows colours.

**Packages**
- BUILD.bat now makes three packages and a zip of each: small (needs the .NET 10 Desktop Runtime), with-dotnet (small exe plus Microsoft's .NET installer and Start.bat, which installs .NET once if missing), and portable (a folder with `EspansoSimpleEditor-portable.exe`, .NET built in, nothing to install; its DLLs sit next to it so nothing is unpacked into %TEMP%, which some company PCs block).
- The guides offer the portable version for colleagues without admin rights.

## 0.1.8 (2026-10-09)

- **Guides: download link.** Both guides now link to `dist\small\EspansoSimpleEditor.exe` instead of "ask Csaba". Published with confluence-publisher 0.1.1 or later, the exe is attached to the page and colleagues download it from there.
- The guides explain the one-time .NET 10 Desktop Runtime install and the Windows warning for an unsigned exe.
- `.jira.txt` versions made again with md2jira from confluence-publisher 0.1.1 (the download becomes a link to the issue attachment).
- No change to the editor itself. 109 tests.

## 0.1.7 (2026-10-09)

- **Moved: the Confluence publisher and md2jira** now live in their own repo, [confluence-publisher](https://github.com/csabakovacs314/confluence-publisher), so any Markdown can be published, not only these guides. This repo is the editor again.
- The guides in `docs\` and their `.jira.txt` versions stay here. BUILD.bat no longer makes the publisher or the `.jira.txt` files.
- No change to the editor itself. 109 tests.

## 0.1.6 (2026-10-09)

- **New: ConfluencePublisher** (`dist\publisher\ConfluencePublisher.exe`), a separate small app that publishes the guide to a Confluence Cloud page with its pictures attached.
  - You pick the parent page by link, ID or title search; it shows as `Space › … › Parent`.
  - Before writing, a confirmation shows the exact parent path, create or update (version N to N+1), title, site and pictures. Cancel is the default.
  - Only a page directly under the chosen parent with the same title is updated; it is never moved. Same-titled pages elsewhere are listed and left alone.
  - If the page changes or moves after you confirm, nothing is written.
  - Signs in with your Atlassian e-mail and API token. The token is kept only if you tick "Remember", encrypted for your Windows account (DPAPI), and is never written to the log.
- Markdown to Confluence storage format: headings, lists (nested), bold, italic, code, links, tables, code blocks, pictures, "In short" / Tip / Warning boxes and a table of contents.
- **Code review fixes (before release):** the remembered token could have been saved unencrypted next to the encrypted copy; a link right after a quote mark, code fences such as ` ```c# ` or indented ones, and control characters could produce a page Confluence refuses; the "page moved" check now compares the parent page itself; children are read in every batch Confluence sends; a create re-checks that the page has not appeared meanwhile; a link from another Atlassian site is refused; a failed picture upload says the text is saved and to publish again.
- 36 new tests (145 in all). No change to the editor itself.

## 0.1.5 (2026-10-09)

- **New: guides for Jira.** `docs\Espanso-Guide-Short` (for colleagues) and `docs\Espanso-Guide` (full), each as Markdown for Jira Cloud and `.jira.txt` wiki markup for Jira Server, with four mockup screenshots in `docs\images`.
- **New: `tools\md2jira.py`**, JOSIP's Markdown to Jira converter, extended for pictures (`!name.png|width=900!`), an "In short" panel, tip and warning boxes, and a table of contents. BUILD.bat runs it when Python is installed.
- The screenshots are mockups drawn from `docs\mockups\mockup.html` in the app's colours, not captures of the running app.
- No change to the app itself.

## 0.1.4 (2026-10-09)

- **New: formatted snippets.** A format switch on every snippet: Plain text, Jira Cloud (Markdown) or HTML (formatted paste).
  - The editor shows real bold, italic, code, three heading sizes, bullet and numbered lists, with buttons and Ctrl+B / Ctrl+I.
  - Jira Cloud saves Markdown text (`**bold**`, `* ` bullets), the style your `/jira` templates already use; such snippets now open formatted instead of showing the symbols. Only text that reads back exactly is shown this way, so nothing changes until you edit.
  - HTML saves Espanso `html:` and is pasted as rich text. Simple hand-written HTML opens for editing; anything else (links, tables, styles) stays read-only.
  - Switching to Plain text keeps the words and drops the formatting.
- On a copy of your `base.yml`: 6 snippets open as Jira Cloud, 16 as plain text, nothing changes on disk without an edit.
- **Code review fixes (before release):**
  - HTML snippets keep literal `*`, `` ` ``, `#`, `- ` and `1. ` as text instead of turning them into formatting.
  - Bold with a space at its edge, code inside bold, and bold around italic are written so they read back the same.
  - List items keep their own marker and indent (`-` or `*`, repeated `1.`, 4-space nesting) when you edit elsewhere in the snippet.
  - Ordinary text such as `2*3*4`, `*** WARNING ***`, a lone `- John` or `# comment` no longer opens as formatted.
  - Nested lists and line breaks inside list items in HTML stay read-only; nesting and Tab are off in HTML mode; Shift+Enter makes a normal new line.
  - Very long lines no longer slow parsing down; a warning when an HTML snippet uses the cursor position.

## 0.1.3 (2026-10-09)

- **Changed: "only where needed" is the default.** New snippets no longer start as whole word. Instead, when you add a trigger that would block a longer one (or be blocked by a shorter one), whole word is switched on for the short trigger by itself, with a message. The trigger box has three choices: only where needed, always, never.
- **Fixed (code review):**
  - Saving with about 2000 snippets froze the window for about 6 seconds; now under 1 second. The save no longer runs the blocked-trigger check, which never stops a save anyway.
  - `left_word` / `right_word` snippets were reported as blocking longer triggers when they cannot.
  - Missed warnings: a snippet whose own triggers block each other (`:br`, `:brx`), and "follow the case I type" triggers (`:ty` blocks `:Tyx`).
  - Switching whole word off deleted a comment on the `word: true` line. Such a snippet is now rewritten and the comment kept.
  - An unexpected value in settings.json for the whole-word choice is treated as "only where needed".

## 0.1.2 (2026-10-09)

- **New: the trigger box** ("Triggers…" in the toolbar, or "All snippets…" next to "Only as a whole word").
  - New snippets start as whole word. This is the default and can be switched off.
  - "Set all to whole word" and "Set all to none" for every editable snippet. Read-only snippets are counted and left alone.
  - "Whole word only where needed": just the short triggers that block longer ones.
  - Undo for the last change. Nothing is written until Ctrl+S.
- **New: blocked-trigger warnings.** A trigger that is the start of another one (`/jira` and `/jirauao`) fires first, so the longer one can never be typed. Both snippets get a warning in the library and a note that says how to fix it.
- **Changed: smaller saves.** Switching "only as a whole word" adds or removes one `word: true` line and leaves the rest of the snippet as it is. A snippet changed and changed back is not rewritten.
- **Changed: dark theme.** Windows 11 style dark controls, a dark palette for the app's own parts (chips, cards, toasts, status bar) and a dark title bar.

## 0.1.1 (2026-10-09)

- **Fixed:** the status pill said "espanso command not found" while Espanso was running, even though "Reload Espanso" worked.
  - Cause: on Windows, espanso (espansod.exe) is a program without a console window. When another program runs it hidden, the text it prints can get lost, and the app relied only on that text.
  - The app now checks for the running Espanso process first. Then it reads `espanso status` by its exit code: 0 means running, 4 means not running, and 9009 means the command is not on PATH.
- **Fixed:** the same lost text could stop "The folder Espanso uses" from being found on the start screen. Detection now also tries:
  - `espanso path config`
  - `espanso path` with its output sent to a temporary file
  - the portable `.espanso` folder next to a running Espanso
- **New:** every espanso command call is logged to `%LOCALAPPDATA%\EspansoSimpleEditor\espanso-cli.log`, and the status pill's tooltip explains how the status was decided.
- **Changed:** after "Reload Espanso", the status is checked again 2 seconds later, once Espanso has had time to start.

## 0.1.0 (2026-10-09)

- First version: load screen, library tree with groups, one snippet per tab or window, chips, in-place saving with verification, backups and conflict check.
