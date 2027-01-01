# SWTOR Mod Manager 1.0.22

> ⚠️ **Read `GETTING STARTED.md` before using the mod manager.** It covers setup, the right order to start
> things in, and how to avoid breaking your game files.

## What's new in 1.0.22

- **New: a category can always stay last.** When two mods change the same thing, the higher one in the list wins. So a
  category that should only fill in where you have no other mod, such as a big pack of upscaled textures, belongs at the
  end. Put this line right under its header in `settings.txt`, and it stays there:

  `## MOD MANAGER: STAYS LAST`

  - Every other category stays above it, new ones too, so their mods win.
  - A mod that you move or import into it goes to its top, so it still wins over what was there. After that you can drag it
    anywhere inside the category.
  - **Sort** leaves the category and its mods alone.
  - If another program or an editor puts something below it, the manager moves that above it and tells you in the console.
- **Lists without this line work as before.**
- The **Import** window no longer warns you that a line in such a category comes first, because there your import wins.

## Also in 1.0.21

- **Fix: the mod list jumped to the top when you switched a mod on or off.** It now stays where it is, also when you lock a
  mod, undo something or click **Refresh**. The list of lines on the right stays put too.
- **Fix: that click could end up on the wrong mod.** After the jump another mod was under your mouse, so that one got
  selected, and a quick second click could switch it. A click on a box now only counts for the mod you clicked.

## Also in 1.0.20

- **New: Split view shows two tabs side by side.** Click **Split view** next to the tabs, for example to have your mod list
  and **Patch deck** open together. Clicking the third tab opens it in the half you aren't using. Drag the line between the
  halves to change their widths, or double-click it to make them equal. Ctrl+4 turns split view on and off, and the manager
  remembers how you left it.
- **The tabs have a new order:** Mod library, Environment, Patch deck. Ctrl+1, 2 and 3 follow it.
- **Fix: Refresh was cut off under a narrow mod list.** Buttons that don't fit now go on a second line.

## Also in 1.0.19

- **New: the window has three tabs, Mod library, Environment and Patch deck.** Each one fills the whole window, so there's
  more room for your mods. Nothing is gone: the buttons, the switches and the console are all on **Patch deck**, and that
  tab comes up by itself when patching starts. You can also switch with Ctrl+1, 2, 3 or Ctrl+Tab.
- **New: Environment sets the time of day and the weather on 37 planets.** Roll new skies for all of them with one click,
  or choose a time and a weather for each planet.
- **Environment needs the Day/Night & Weather mod.** That's a separate mod in beta, and it doesn't come with the mod
  manager. Without it the tab only tells you so, and everything else works as usual.
- **It asks before it runs that mod.** Making skies runs the mod's own scripts with administrator rights, so nothing of it
  starts until you say yes, and it asks again if the scripts change.
- How to use it: section 9 of `GETTING STARTED.md`.

## Also in 1.0.18

This version repairs mods that didn't show up in game, and mods that came back on after you switched them off.

- **Fix: small textures could stay empty.** The game refused to load a modded icon or texture if it was much smaller than
  the game's own one. With a lot of modded icons, the DirectX 12 game could even stop responding at character select.
- **Fix: models that are much smaller than the game's own one didn't show up**, for the same reason. Models that were
  emptied on purpose, to hide something, still stay hidden.
- **Fix: a mod you switched off could come back on.** This happened if some of its lines were in **BROKEN**, for example
  because a file was missing. Those lines now go on and off together with their mod, also with **Enable all** and
  **Disable all**. A line you switch off inside BROKEN yourself stays off.
- **Fix: lines could come back from BROKEN in the wrong place** after you renamed or moved their mod.
- **Were any of your textures or models missing in game?** After you update, choose **Tools ▾ → Fast swap: clear cache**
  once, with the game and the launcher closed. Otherwise the ones that are already in the cache stay as they are. The
  next patch takes longer that one time.

## Also in 1.0.17

- **New: Sync keeps your mods the same on two or more PCs.** Click **Sync ▾** at the bottom of the mod list. It uses a
  folder that all of your PCs can reach, like Google Drive, a shared folder on your home network or a USB disk.
- **What it syncs:** your mod list with its order, notes and what's on or off, and every file your mods use. After the
  first time it only sends what changed.
- **Changed something on both PCs?** Both changes go in. It only asks if you changed the same mod on both. If the same
  file changed on both, the newer one is used, and the other one is kept in `data\sync\replaced`.
- **It doesn't throw anything away.** Your mod list is backed up first, no mod file is deleted, and nothing goes in until
  all of it has arrived and been checked.
- After the first sync it runs by itself while the mod manager is open and the launcher and the game are closed. You can
  switch that off with **Sync by itself**.
- **Not synced:** your options, logins and passwords, and anything in the game folder.
- How to set it up: section 8 of `GETTING STARTED.md`. Every PC needs 1.0.17 or newer.

## Also in 1.0.16

- **New: Open launcher warns you when there isn't enough room for Fast swap.** Without room it can't work: your mods
  still load, but patching takes minutes every time, and so can cleaning up after you play. Until now only the console
  said so. The popup shows how much space is missing on the drive, what happens and how to fix it. Click **Open anyway**
  to start the launcher as usual.
- You won't see it if Fast swap already works for you, if it's switched off, or if no mods are on.

## Also in 1.0.15

This version repairs two faults that could get in the way of a game update. On Steam neither of them happened.

- **Fix: files that the launcher had just updated were taken for modded ones.** This happened if you closed the launcher
  before a game update was done, for example because it was stuck. **Set aside** then moved those files away, and the
  launcher had to redo them. Now the mod manager leaves them to the launcher until the update is done.
- **Fix: Restore backup could put old game files back** if the launcher was closed in the middle of a game update. Now it
  restores nothing until the update is done, and tells you why.
- **Did you click Set aside during an update?** The files are in the folder `_broken_` with the date, inside the game
  folder. Once the game is updated and starts normally, you can delete that folder.

## Also in 1.0.14

This version repairs five faults in **Fast swap**. The first two were new in 1.0.13, so if you have that version,
please update.

- **Fix: an old game file could replace a new one while the launcher was installing a game update.** This could happen
  after **Tools ▾ → Fast swap: full launcher check next time**, or if one of the cache's original files was missing.
  Now the mod manager waits until the launcher is done with the file.
- **Fix: every PLAY could take as long as the first one.** This happened if a mod changes one of the game's
  `swtor_test_` files and your mods had been applied without the cache once. Clearing the cache didn't help. Now
  it's back to under a second. On Steam, let Steam verify the game files once.
- **Fix: Restore backup and Fast swap: clear cache could also put old game files back** while the launcher was
  installing a game update. Restore backup now asks you to close the launcher first. If the cache can't be cleared
  yet, the console says so, and you can clear it again once the launcher is done.
- **Fix: a backup could be made of a `swtor_test_` file that still had mods in it.** You don't have to do anything
  about it: the mod manager never put such a backup back.
- **Fix: the warning about a missing original file came again every 5 seconds** as long as a game file was in use.
  Now the console says it once.
- **Did the game stop working after a game update with 1.0.13?** Close the game and the launcher, then click **Open
  launcher** in the mod manager. If it asks what to do with modded files, choose **Set aside**. The launcher then
  downloads the right ones. If the game still doesn't start, close both again and choose **Tools ▾ → Check game
  archives**. On Steam, let Steam verify the game files instead.

## Also in 1.0.13

This version makes **Fast swap** more reliable. Before, mods could go missing or the wrong game files could stay in
the game folder if something got in the way, like a second launcher, a file in use, a full drive or a crash.

- **Fix: mods could go missing if you opened another launcher while your mods were being applied.** It repaired the
  game files that were already done, and those mods stayed away until you cleared the cache. Now the mod manager
  notices, puts the original game files back and applies your mods again once PLAY is ready.
- **Fix: a mod could go missing if its file was in use.** If another program, like an image editor or an antivirus,
  had a mod's file open while your mods were being applied, that mod stayed away from then on. Now the mod manager
  tells you which files were left out, and adds them the next time you play. This is for models and textures. A
  sound or node file that's in use still stops patching with an error.
- **Fix: closing the launcher without playing left your mods in the game folder.** The next launcher had to repair
  the files, and your mods weren't applied by themselves. Now the original game files go back about ten seconds after
  you close the launcher, and your mods are applied the next time as usual. On Steam this needs Fast swap's cache.
- **Fix: if a game file was in use, you could end up with some files modded and others not.** Now the mod manager
  waits for the file. If it stays in use, all original game files go back, and the console names the program that's
  using it if Windows can tell. Without the cache, the launcher has to repair them, and the mod manager tells you when
  to restart it. On Steam, let Steam verify the game files instead.
- **Fix: a crash or a power cut while the cache was being built could leave a broken game file behind.** The next
  time you started the mod manager, it could put a half-finished copy over a good file.
- **Fix: Fast swap never worked with less than 110 GB of free space,** even if your mods needed far less. Now the mod
  manager finds out how much they need the first time you play. If there's enough space, it builds the cache the next
  time. For that, leave **Create a backup before patching** on, above all on Steam. If it's off now, let Steam verify
  the game files once before you turn it on. Fast swap could also stay off with "not enough free space" after
  something went wrong once. That's fixed too.
- **Fix: if the drive ran full while your mods were being applied, the ones that didn't fit stayed away from then
  on.** Now all original game files go back, and the next time your mods are applied without the cache.
- **Fix: modded files could stay in the game folder after Tools ▾ → Fast swap: full launcher check next time.** The
  launcher doesn't repair all of them, and on Steam it repairs none. Now the mod manager puts those back itself. On
  Steam, use Steam's own check instead: **Properties → Installed Files → Verify integrity of game files**.
- **Fix: modded files could be mistaken for the original ones** after you had played with **Fast swap** and **Create a
  backup before patching** both off. A mod you turned off later could then stay in the game without a word. Now the mod
  manager says **not cached**, and the console tells you how to get the original files back.
- **"Mods older than the game" finds more.** After a game update, some old backups weren't replaced, so the mod
  manager couldn't see that a mod was outdated. That's why it may show you mods now that it didn't mention before.
  This is for the standalone launcher only.
- **BROKEN is smarter.** A line whose file was only in use goes back by itself once the file is free. Lines go back to
  their old place more often. And a line that failed, or whose file was in use, stays in BROKEN as long as it would
  replace another mod you've turned on since.
- **Is a mod still missing after this update?** Choose **Tools ▾ → Fast swap: clear cache** once. The mod manager
  can't tell if an older version left something out.

## Also in 1.0.12

- **Fix: big textures in mods had stripes in DirectX 12** (the arrow next to PLAY in the launcher). A texture file
  holds the same picture in several sizes. If the file is over 12 MB, as many 4096 x 4096 textures are, the game
  skips the largest size. The normal version of the game then shows the texture at half size, and DirectX 12 draws
  stripes. Now the mod manager leaves that size out when it applies your mods, so both versions show the texture
  properly. In the normal version it looks practically the same as before, and your own mod files stay as they are.
- **If your old version was 1.0.11 or older, it can take longer the first time until your mods are in.** If your mods
  have textures that big, Fast swap rebuilds the game files they're in. It does this only once, then it's back to
  under a second. Before you click PLAY, wait until the mod manager says **Files patched** or **Mods swapped in**.
  Otherwise the game may start without your mods.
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
- **If your game already crashes on the first loading screen:** close the game and the launcher. Choose **Tools ▾ →
  Check game archives**, then **Tools ▾ → Fast swap: clear cache**, and open the launcher so it repairs your files. On
  Steam, let Steam verify the game files instead. Then patch again.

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
