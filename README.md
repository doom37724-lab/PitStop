<p align="center"><img src="art/logo/pitstop-logo-flat-1024.png" width="140" alt="PitStop logo"></p>

<h1 align="center">PitStop</h1>
<p align="center"><b>Quick pit stop for your PC.</b> An honest PC optimizer for Windows 10 and 11.<br>
It looks first, changes nothing until you pick it, and every change can be undone, with two exceptions: removed apps and Windows leftovers.</p>

<p align="center"><a href="../../releases/latest"><b>⬇ Download the installer</b></a></p>

![PitStop overview](docs/screenshots/03-with-logo.png)

## Why another optimizer?
Most "PC booster" apps hide what they change, show scary made-up numbers, and can't put things back. PitStop does the opposite:

- **Look first.** Every screen only reads your PC until you tick something and confirm a box that lists exactly what will happen.
- **Undo.** Every change is written to a History list *before* it's made, and one click puts it back. **Two things can't be undone, and PitStop says so before you confirm:** removing an app (you'd have to install it again) and removing Windows leftovers. Cleaned-up files can be put back as long as they're still in the Recycle Bin.
- **Recycle Bin only** for your files: nothing of yours is ever deleted for good. The only permanent removals are Windows' own leftovers, which you tick one by one past a red "can't be undone" warning. (An app's own uninstaller also deletes that app's files for good.)
- **No registry "cleaners", no switching off Windows security or updates, no virus scans, no fake numbers.** If PitStop can't tell something, it says so.
- **Nothing is sent online**, unless you press **Check now** or switch on the new version note in Settings. Then PitStop asks GitHub for the newest version number: once per press, and once a day at most for the note. GitHub sees your internet address, like any website does. Nothing about your PC is sent, and PitStop never downloads or installs anything by itself.
- **Light:** about 3% of one CPU core with the window open, and about 25 MB of memory while it waits by the clock.

## What it does
| | |
|---|---|
| **What's slow** | Live CPU, memory, disk and graphics card gauges, plus the top programs in plain words ("Chrome is using 3.1 GB of memory"). |
| **Checkup** | Seven plain checks: a screen below its best refresh rate, memory below its rated speed, games on a slow hard disk, a nearly full drive, a drive that warns it may fail, power saving left on, and a long time without a restart. Each is Good, Worth a look or Can't tell, with what you can do. It only looks; there's no score and no alarm. |
| **After-game report** | After 10 minutes or more in a full-screen game, a small note by the clock says what probably held it back, like the processor, one busy core, the graphics card or another app, with the numbers behind it. It's a best guess. It never looks inside a game or draws over it. The last 10 reports stay on your PC. You can switch it off in Settings. |
| **New at startup** | When a program adds itself to the apps that start with Windows, a small note by the clock tells you once, and the Startup screen marks it New. PitStop never switches anything off by itself. You can switch the note off in Settings. |
| **New version note** | Off until you switch it on in Settings. Then a small note by the clock tells you once when a newer PitStop is out, and Settings has a button that opens PitStop's releases page on GitHub. Never during a game. It never downloads or installs anything. |
| **Check for updates** | **Check now** in Settings tells you if a newer PitStop is out and opens its releases page on GitHub. It only asks when you press it. |
| **Game mode** | Suggests heavy background apps (browsers, launchers, cloud sync, RGB tools), you tick which to close, it remembers your picks. **Back to normal** reopens them, or PitStop can do that by itself about 2 minutes after your last game closes (off until you switch it on in Settings). |
| **Startup** | Apps that start with Windows, what each one is and whether it's needed, now including scheduled tasks and Store apps that start when you sign in. Switching one off works exactly like Task Manager or Windows Settings, and can be undone. Windows' own tasks are counted, not listed. |
| **Cleanup** | One page that says how much you could free up. **Your files:** old temp files, old downloads, leftover installers, big old files and duplicates on every drive, all to the Recycle Bin. Program, game, mod and code-project folders are always left alone. **Windows leftovers:** an old Windows copy (Windows.old), old update files, crash dumps and more, removed by Windows' own cleaner, clearly marked "can't be undone", and never ticked for you. **Apps:** apps that look installed twice, plus every installed app by size, with one-click **Uninstall**. |
| **Storage** | Like File Explorer, but with folder sizes: every drive, folders biggest first in GB and %, click to go inside. Folders that belong to an installed app get an **Uninstall** button. After you scan a whole drive, **What grew?** shows which folders got bigger since your last scan of it. Only a small list of the biggest folders' sizes is kept on your PC for that, and you can delete it. |
| **One-click uninstall** | One click and one confirm. PitStop removes the app quietly when it can (Windows Installer, Inno Setup, NSIS, Squirrel, or the app's own quiet mode), or opens its own uninstaller when it can't (for example Steam games, where Steam asks). Runtimes other apps need, like Visual C++ and .NET, are never offered. |
| **Leftovers** | After PitStop removes an app, it can look for what the uninstaller left behind: folders, dead shortcuts and dead startup entries. It says why it thinks each one is the app's and marks what may hold game saves. Nothing is ticked for you, and what you pick goes to the Recycle Bin. |
| **Weekly check** | Once a week, when your PC is idle and no game is full-screen, a note tells you if 2 GB or more could be freed. It never removes anything by itself. |
| **History** | Every change, with **Undo** and **Undo everything**. Removed apps and Windows leftovers are listed too, but can't be put back. |
| **By the clock** | Warns you when one app hogs your CPU or memory for a few minutes. |

![Hog warning](docs/screenshots/04-hog-warning.png)

## Installing
1. Download `PitStop-Setup-x.y.z.exe` from [Releases](../../releases/latest). Everything it needs is included.
2. Windows may say **"Windows protected your PC"**. That happens for any app without a paid code-signing certificate: click **More info → Run anyway**.
3. Pick **For everyone on this PC**. Windows asks for admin rights, now and at every update. It's the safer choice: PitStop goes in Program Files, where other programs can't change its files. No admin password? Pick **Just for me**.

**Updating?** Just run the new installer. If PitStop was installed just for you, pick **For everyone on this PC** once: it moves over by itself and keeps your undo history, settings and "start with Windows". Don't uninstall the old version first: version 0.3.1 and older delete your undo history when you uninstall them.

**Uninstalling?** PitStop asks if you want to keep your undo history and settings. Keeping them is the normal choice, so you can still undo things if you install PitStop again.

### Check the download (optional, 1 minute)
This shows that the file arrived complete and undamaged.
1. On the [Releases](../../releases/latest) page, next to the installer, open `PitStop-Setup-x.y.z.exe.sha256.txt`. The long code in it is the checksum.
2. Open the folder with your download, right-click an empty spot and choose **Open in Terminal**. On Windows 10, hold **Shift** while you right-click and choose **Open PowerShell window here**.
3. Type this, with the real version number, and press Enter:
   ```powershell
   Get-FileHash .\PitStop-Setup-x.y.z.exe
   ```
4. Compare the code under **Hash** with the one in the file. Capital or small letters don't matter.

**Different?** Don't open the installer. Delete it and download it again. If it's still different, don't install it, and [tell us](../../issues).

**What this doesn't do:** the checksum is on the same page as the installer. It proves the download isn't damaged, but if someone broke into the GitHub account, they could change both. PitStop has no paid signing certificate that would protect against that.

PitStop uses Microsoft Edge WebView2, which is already part of Windows 11 and almost every Windows 10 PC.

## Building it yourself
Needs the .NET 10 SDK and Inno Setup 6.
```powershell
dotnet test tests\PitStop.Core.Tests
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1   # makes dist\PitStop-Setup-*.exe and its checksum
```
`tools\ui-test.ps1` clicks through every screen in the developer build, using only a dummy app, a made-up startup entry and made-up files.
Installing without questions needs `/ALLUSERS` or `/CURRENTUSER`.
`tests\installer\run.ps1` tests installing, updating and uninstalling with a throwaway copy that never touches the real PitStop.

Made with C# (.NET 10), WinForms + WebView2, and Inno Setup. The logo was modelled with [Sculta](https://www.npmjs.com/package/sculta-3d).

## License and security

PitStop is open source under the [MIT License](LICENSE): use it, change it, share it.
Found a security problem? Please report it privately, see [SECURITY.md](SECURITY.md).
