# Testing PitStop on a friend's PC

Best is one PC with **Windows 10** and one with **Windows 11**. PitStop hasn't been tested on Windows 10 yet, so that one helps most.

**Send them this link:** the newest version on the [Releases page](../../../releases/latest). Send the link, not the file, so they always get the newest version.

## Installing
1. Download `PitStop-Setup-x.y.z.exe`.
2. Optional: check the download. Open `PitStop-Setup-x.y.z.exe.sha256.txt` on the same page. Then open PowerShell in your Downloads folder and type `Get-FileHash .\PitStop-Setup-x.y.z.exe` (with the real version number). The two long codes must be the same. If they aren't, don't open the file: delete it and download it again.
3. **"Windows protected your PC"** (blue box) is normal for an app without a paid certificate. Click **More info → Run anyway**.
4. Pick **For everyone on this PC** and say **Yes** to Windows. No admin password? Pick **Just for me**.
5. **"Start PitStop with Windows"** is **not** ticked. Tick it only if you want the warnings about apps that hog your PC.

## Normal checklist (about 10 minutes)
Everything here can be undone.
- [ ] PitStop opens and the four gauges move.
- [ ] **Overview:** the top memory and CPU programs make sense for this PC.
- [ ] **Graphics card** shows a number, or "Not available". A 0 that never changes, even during a game, is wrong.
- [ ] **Game mode:** save your work, close one harmless app (like Spotify), then **Back to normal** opens it again.
- [ ] **Startup:** switch one "Not needed" app off, then undo it in **History**.
- [ ] **Cleanup:** tick one old installer and move it to the Recycle Bin. Undo it in **History**. The file is back.
- [ ] Click **X**: the PitStop logo stays by the clock (maybe under the **^** arrow). Right-click it and check the menu.
- [ ] Open PitStop from the Start menu: the same window comes back, not a second one.

## Moving to the safer place (only if you had PitStop 0.3.2 or older)
- [ ] Look at **History** and remember the list. Then run the new installer and pick **For everyone on this PC**.
- [ ] **History** still shows the same list, and Windows **Settings → Apps** shows PitStop only once.
- [ ] If PitStop started with Windows before, it still does after a restart.

## The admin prompt (Windows asks "Do you want to allow this app to make changes?")
Only if **Startup** shows an app marked "Everyone on this PC". Pick one marked "Not needed".
- [ ] Switch it off and say **No** to Windows. Nothing changed, and PitStop says so clearly.
- [ ] Switch it off again and say **Yes**. It's off now.
- [ ] Undo it in **History** (say **Yes** again). It's back on.

## Uninstalling PitStop keeps your history
- [ ] Look at **History** and remember the list.
- [ ] Uninstall PitStop in Windows **Settings → Apps**. It asks "Keep your undo history and settings?" Choose **Yes**.
- [ ] PitStop is gone from the Start menu, and from startup too.
- [ ] Install it again. The same list is still in **History**.

## Optional: steps that CAN'T be undone
**Skip these unless you want the result anyway.** They are real, and PitStop can't put anything back.

- [ ] **Windows leftovers** (in **Cleanup**): read the list and tick one you don't need. "Error reports and crash dumps" is a small one.
  - **What you lose:** those files, for good. **Don't tick the previous Windows (Windows.old)** unless you're sure: afterwards you can't go back to your old Windows, and any files still in it are gone.
  - Check: Windows asks for admin rights, PitStop says how it went, and **History** lists it as "can't be undone".
- [ ] **Uninstall an app you no longer want** (in **Cleanup** or **Storage**). Never pick one you still use.
  - **What you lose:** the app, and maybe its settings and saved files. To get it back you have to install it again.
  - Check: the app is gone from Windows **Settings → Apps**, and PitStop doesn't say "removed" when it isn't.

- [ ] **After that uninstall**, click **Look** when PitStop offers to look for leftovers. Only looking changes nothing. If something in the list isn't that app's, don't tick it and tell us. What you do tick goes to the Recycle Bin, and **History** can put it back.

## What to send back
1. In PitStop: **Settings → Copy test report**. Read the text first, then click **Copy** and paste it in a message. PitStop sends nothing by itself.
2. Which steps went wrong, with a screenshot. Screenshots can show your name or file names, so look before you send.
3. Windows 10 or 11.
