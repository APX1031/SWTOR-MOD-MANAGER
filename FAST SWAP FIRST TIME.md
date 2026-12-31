# Fast Swap: First-Time Setup

Fast swap makes your mods load in **under a second** and stops the launcher re-checking your game files every
time. It takes **two play sessions** to set up. Follow every step, in order.

---

## The 3 golden rules

1. **Open SWTOR Mod Manager BEFORE the launcher.** Every time.
2. **Keep the manager open until the game has fully closed.** Don't close it while you play.
3. **Never close the manager or the launcher while patching.** Wait until the console says it's done.

Breaking a rule won't damage anything. Fast swap just has to start over, and that session is slower.

---

## Before you start: check these once

- [ ] The mod manager's folder is on the **same drive** as SWTOR (both on `C:`, or both on `D:`, and so on).
- [ ] That drive has **plenty of free space**: up to about **100 GB** if you use lots of mods, less for a few.
      With less than 110 GB free, setting up takes one more session. See **If it didn't work** below.
- [ ] **Fast swap** is switched **on** (on the **Patch deck** tab). It's on by default.
- [ ] **Auto-patch on PLAY ready** is switched **on**.
- [ ] Your mods are installed and switched on in the library.
- [ ] The game and the launcher are both **closed**.

---

## Session 1: build the cache (slow, only once)

1. **Open SWTOR Mod Manager.**
2. **Click Open launcher** and log in.
3. **Wait.** The launcher may check and repair your game files first. That's normal this time, so let it finish.
4. When the **PLAY** button turns ready, the manager starts patching by itself. The console shows:

   > FAST SWAP: full rebuild this time (no cached modded set yet) - the result is cached for next time.

5. **Don't touch anything for a few minutes.** This first run copies a lot of data, so it's much slower than
   normal. Wait until you see:

   > FAST SWAP: cache built - … archive(s). From the next session PLAY swaps them in instead of patching.

6. **Click PLAY** (or let **Auto-click PLAY** do it). Check your mods in game.
7. **Quit the game normally**, with the manager still open. The console shows:

   > FAST SWAP: clean archives back in the game folder (…) - the launcher will find nothing to repair.

✅ Session 1 done. You can close the manager now.

---

## Session 2: check it works (fast from now on)

1. **Open SWTOR Mod Manager first.** The console should say:

   > FAST SWAP: on  //  cache ready  //  … archives, built …

2. **Click Open launcher** and log in. There should be **no long file check** this time.
3. When **PLAY** turns ready, the console shows something like:

   > FAST SWAP: 57 modded archives swapped in in 0.06s.

4. **Click PLAY** and play.
5. **Quit the game** with the manager open. The clean files go back, ready for next time.

🎉 **That's it.** Every session from now on works like session 2.

---

## After you change your mods

That's fine. The next PLAY takes a bit longer, because only the changed parts are rebuilt. The console says:

> FAST SWAP: mods changed (… line(s) changed) - rebuilding only … archive(s), reusing … from the cache.

The same happens after a game update. Then it's back to under a second.

---

## If it didn't work

| The console says... | What happened | What to do |
|---|---|---|
| `not caching this run - the cache folder is on a different drive than the game` | The manager isn't on the game's drive | Move the whole mod manager folder to the game's drive. Start again from session 1. |
| `not caching this run - not enough free space` | The first time, the manager wants 110 GB free because it doesn't know yet how much your mods need | Play this session as usual, then do session 1 once more. By then it knows how much they need. If it says this again, free up as much space as it asks for. With less than 10 GB free it can't find out, so make at least that much room first. |
| `this install has no launcher file lists (normal for Steam)` | Not a problem: Steam installs work this way | Nothing to do. Fast swap still works. |
| `not caching this run - … is not the clean version` | The game files were still modded (often left by another mod tool) | Close everything. Open the launcher and let it repair the files. Next session, follow session 1 again. |
| `the launcher is already open with the modded archives in place` | The launcher was opened before the manager | Close the launcher. Next time, **open the manager first**. |
| `full rebuild this time` every session | The cache keeps getting thrown away | Make sure you quit the game **with the manager open**, and don't clear the cache. |
| `not caching this run - … is still the modded copy from the last session` | The last session ran without the cache, and the original game files haven't come back since | On Steam, let Steam verify the game files once. Without Steam, click **Open launcher** and choose **Set aside**. Then turn on **Create a backup before patching** in **Options** and do session 1 again. |
| `… archive(s) were changed while the patch was still running` | Another launcher was opened during patching, and it repaired some files | Nothing to do. The original files go back, and patching starts again by itself once PLAY is ready. |
| Nothing about FAST SWAP at all | Fast swap is off | Switch **Fast swap** on (on the **Patch deck** tab). |

**Still stuck?** Choose **Tools ▾ → Fast swap: clear cache** and do session 1 again. If you ask for help,
include your log file (**Logs**, bottom of the window).

---

## Good to know

- The cache lives in the `swapcache` folder inside the mod manager folder. It's big. **Don't delete it while
  the game is running.**
- To free the space, use **Tools ▾ → Fast swap: clear cache**. It rebuilds the next time you play.
- **Uninstalling?** Quit the game with the manager open first, so your original game files are back in place.
