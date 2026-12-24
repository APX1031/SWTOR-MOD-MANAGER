# SWTOR Mod Manager 1.0.12

> ⚠️ **Read `GETTING STARTED.md` before using the mod manager.** It covers setup, the right order to start
> things in, and how to avoid breaking your game files.

## What's new in 1.0.12

- **Fix: big textures in mods had stripes in DirectX 12** (the arrow next to PLAY in the launcher). A texture file
  holds the same picture in several sizes. If the file is over 12 MB, as many 4096 x 4096 textures are, the game
  skips the largest size. The normal version of the game then shows the texture at half size, and DirectX 12 draws
  stripes. Now the mod manager leaves that size out when it applies your mods, so both versions show the texture
  properly. In the normal version it looks practically the same as before, and your own mod files stay as they are.
- **The first time after this update, it can take longer until your mods are in.** If your mods have textures that
  big, Fast swap rebuilds the game files they're in. It does this only once, then it's back to under a second. Before
  you click PLAY, wait until the mod manager says **Files patched** or **Mods swapped in**. Otherwise the game may
  start without your mods.
- **Fix: two mods with the same name could still mix up which lines were on** if they had lines in common. It took
  a rare order of clicks, for example switching one line back on by hand in a mod that's off, then turning the other
  mod off and on.
- **Fix: the game folder could fill up**, mostly on Steam, if **Create a backup before patching** (in **Options**) was
  off, and **Fast swap** was off too or couldn't build its cache. Some mod files could double every time your mods
  were applied. Now a file gets one more copy each time at most. To get the space back and stop that too, delete the
  `backup` folder in your mod manager folder if there is one, let Steam verify the game files, then turn the backup
  on. If there are `_broken_...` folders in the game folder, you can delete them once the game works.

## Also in 1.0.11

- **Fix: the DirectX 12 version of the game wasn't noticed.** If you started the game with DirectX 12 (the arrow next
  to PLAY in the launcher), the mod manager thought no game was running. It didn't put the original game files back
  when you closed the game, so the launcher could find the modded ones. **Open launcher** wasn't locked while you
  played, and if you left the mod manager open, it didn't offer to apply your mods the next time. Now it notices both
  versions of the game.
- **If your old version was 1.0.10 or older and you played with DirectX 12:** close the launcher and the mod manager,
  put the new version in your old mod manager folder, and start it before you open the launcher again. It then puts
  the original game files back. If the game doesn't start any more, choose **Tools ▾ → Check game archives**.
- **On Steam, if the game's been updated since you played with DirectX 12:** some of the files it puts back are too
  old. After that first start, delete the `backup` folder in your mod manager folder and let Steam verify the game
  files.

The rest is about settings.txt, the file your mod list is saved in. Some of these needed a bit of bad luck: another
program, like a text editor, an antivirus or a sync tool, was using the file right when you clicked.

- **Fix: mods with the same name got mixed up.** If you had some lines of a mod switched off and another mod in the
  same category had the same name, turning the category off and on could switch those lines back on. A lock could
  also work on the wrong mod if two categories had the same name.
- **Fix: a mod could come back with the wrong file.** Some mods have several versions of one file, and you pick which
  one is on. Switching such a mod off and on, pressing Ctrl+Z and switching it on again could pick another version.
- **Fix: a mod forgot which of its lines you'd left off** if you renamed it, moved it or renamed its category while
  the whole mod was off. When you switched the mod back on, those lines came on too.
- **Fix: switching on a very long mod was slow** if you'd left a few of its lines off. With 56,000 lines it took over
  half a minute. Now it takes about a second.
- **Fix: Ctrl+Z could take back too much.** If an undo couldn't be saved, it was lost, and the next one took back two
  changes at once. **Tools ▾ → Undo stale auto fix** could lose its list the same way. Ctrl+Z could also overwrite
  lines that another program had just saved.
- **Fix: Remove and Rename could hit the wrong mod** if settings.txt changed while their window was open.
- **Fix: your mod list could get lost** if settings.txt was missing for a moment or a save stopped halfway. Now the
  list stays as it was, and a message tells you what happened.
- **Fix: lines in BROKEN didn't come back** if settings.txt was in use while the mod manager was starting.
- **Fix: a category you dragged could land at the top** if you had just clicked **Sort A–Z** and answered No.

## Also in 1.0.10

- **Fix: switching mods was slow with a very long settings.txt.** With tens of thousands of lines in it, which
  big texture packs can add, every switch took several seconds because the mod manager looked up every file one
  by one. Now a switch takes about a second.
- **Turning a whole category on or off is faster too.** The mod manager used to read your whole settings.txt
  again for every mod in the category. Now it reads it once.
- **Fix: a change that couldn't be saved could come back.** If another program was blocking settings.txt, the
  mod manager said that nothing was changed, but your next change could save the first one too or switch the wrong
  lines. Now the old lines are put back right away.

## Also in 1.0.9

- **New: AUTO FIX for mods older than the game.** After a game update, the "Mods older than the game" window
  now has an **AUTO FIX** button. It switches off just the flagged lines (they're commented out, not
  deleted), so the game's updated files are used and things like blank NPC names or MISSING GRANNY go away.
  The rest of each mod stays on. Locked mods are left alone.
- **One click to undo it.** **TOOLS > UNDO STALE AUTO FIX** switches those lines back on whenever you like
  (Ctrl+Z works too, right after).
- Flagged nodes now show their settings.txt line number.
- The mod manager now keeps a copy of the clean game files your mods were made against, so future versions
  can merge an update into a mod instead of just switching it off.

## Also in 1.0.8

- **Fix: cleanup after playing could take minutes.** If any of your mods touched a test-server
  (`swtor_test_...`) game file, FAST SWAP thought that file was never clean. It then rebuilt everything
  from scratch on every PLAY, and when that didn't fit on the disk, it patched the slow way, so putting the
  clean files back took several minutes instead of a split second. FAST SWAP now handles those files
  properly, so swapping is instant again.
- **Fix: auto-patch could start twice at once.** With auto-patch on, the mod manager could start a second
  patch while the first one was still getting ready. Two patches on the same files at once can corrupt them
  (the launcher's C5 error). Only one patch can run at a time now.

## Also in 1.0.7

- **Fix: FAST SWAP could leave the game with missing files.** If a clean copy of a game file had gone
  missing from the swap cache, switching mods off moved the modded file out of the game folder with nothing
  to put back in its place. The mod manager now checks first. If any clean copy is missing, it moves
  nothing, puts back anything an earlier interrupted swap had moved, tells you in the log, and leaves the
  launcher to repair the files as usual.

## Also in 1.0.6

- **New: lock a mod so it's always on.** Right-click a mod and choose **Lock**, click **Lock** under its
  details, or press **Ctrl+L**. A padlock appears next to it. A locked mod can't be switched off or removed
  until you unlock it, and **Disable all** leaves it on. If it's ever found switched off, for example after you
  replace settings.txt, it's switched back on by itself.
- **Safer game updates.** The mod manager now remembers which game files it modded. It puts clean copies back
  before the launcher can see the modded ones: when the manager starts, when the game closes, and when you
  click **Open launcher**. This stops a launcher update from landing on modded files and breaking them. If no
  clean copy is available, **Open launcher** asks you what to do.
- **Restore backup** now skips backups from an older game version, and backups are refreshed after a game
  update.

## Also in 1.0.5

- **New: share a mod in two clicks.** Right-click any mod and choose **Export as zip (to share)**. The zip holds
  the mod's settings.txt lines and every file they use, already in the right folders, plus a short
  **HOW TO INSTALL.txt**. Whoever you send it to just drags it onto their mod manager and clicks **Import**.
  When the zip is ready, a window opens with it selected.
- A mod that's switched off is exported switched on. If any of its files are missing, you're told which ones
  before anything is left out.

## Also in 1.0.4

- **Fixed: "Patching failed … being used by another process".** If another program, such as antivirus, Steam or
  a backup tool, briefly has a game file open, patching now waits a few seconds for it instead of failing. If
  the file stays busy, the error names the program using it, and your game files are left unchanged.
- **Fixed: the game crashing on the first loading screen after clicking PLAY during patching.** If the game is
  started while patching is still running, patching now stops safely instead of changing files the game is
  loading. Close the game, patch again, and wait for **FILES PATCHED** before clicking PLAY.
- **If your game already crashes on the first loading screen:** close the game, choose **Tools ▾ → Fast swap: full
  launcher check next time**, and open the launcher so it repairs your files. Then patch again.

SWTOR Mod Manager is a simple way to install, organise and apply File Changer–style mods for Star Wars: The Old
Republic.

**Highlights**
- **Drag and drop to install.** Drop a mod's .zip or folder onto the window, check it, and click Import.
- **One-click mod library.** Turn mods on or off one at a time or by category. You can also rename them, add
  notes, and drag them into any order.
- **Automatic patching.** Mods are applied as soon as the launcher's PLAY button is ready, and the game can
  start by itself.
- **Fast swap.** After the first run, mods load in under a second, and the launcher no longer repairs your game
  files at every start.
- **Make and share your own mods** using the free Jedipedia File Reader. Step-by-step instructions are in
  Getting Started.
- Saved logins, dark, light and gold themes, backups and a restore option.

**Requirements:** Windows 10 or 11 (64-bit) and the .NET 9 Desktop Runtime (x64). The app runs as administrator.

**Compatibility:** tested on the **SWTOR standalone launcher**. Steam installs are supported, including Fast swap,
but have had less testing.

Use at your own risk. Modding game files isn't supported by the game's publisher.
