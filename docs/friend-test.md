# Testing PitStop on a friend's PC

Your PC (Windows 11 Home) has no Windows Sandbox, so the "clean PC" test needs a friend's PC. Ideally use one on **Windows 10** and one on **Windows 11**.

**Send them:** `dist\PitStop-Setup-0.1.0.exe` (36 MB), by Discord, Google Drive or a USB stick.

## What they'll see
1. **"Windows protected your PC"** (blue box). This is normal for any app without a paid signing certificate. Click **More info → Run anyway**.
2. **"Install for me only (recommended)"** needs no admin password. Pick it.
3. Leave **"Start PitStop with Windows"** ticked if they want the hog warnings.

## Checklist (about 10 minutes)
- [ ] PitStop opens, the "Analyzing your PC" ring fills, and the four gauges move.
- [ ] The **Overview** lines make sense for their PC (top memory and CPU users).
- [ ] **Graphics card** shows a number, or "Not available" on old drivers. It must never show a fake 0.
- [ ] **Game mode:** close one harmless app they have open (e.g. Spotify), then **Back to normal** reopens it.
- [ ] **Startup:** switch one "Not needed" app off, then undo it in **History**.
- [ ] **Startup** (if they have an app marked "Everyone on this PC"): switching it shows Windows' admin prompt. Saying **No** must leave it unchanged with a clear message.
- [ ] **Cleanup:** scan, tick one old installer, **Move to Recycle Bin**, then undo it in **History**. The file is back.
- [ ] Click **X**: the PitStop logo stays by the clock (it may be under the **^** arrow). Right-click it and check the menu.
- [ ] Opening PitStop again from the Start menu brings back the same window, not a second copy.
- [ ] **Uninstall** (Settings → Apps → PitStop): it disappears, including from startup.

## What to send back
Screenshots of anything that looks wrong, plus their Windows version (**Settings → System → About**).
