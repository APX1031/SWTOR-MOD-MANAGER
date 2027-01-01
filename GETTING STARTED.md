# SWTOR Mod Manager: Getting Started

SWTOR Mod Manager installs your Star Wars: The Old Republic mods, lets you switch each one on or off with a click,
and applies them when the launcher is ready to play.

> Modding game files isn't supported by the game's publisher. Use mods at your own risk, and stick to cosmetic
> changes that only you can see.

---

## 1. Install

**You need:** Windows 10 or 11 (64-bit), SWTOR, and the **.NET 9 Desktop Runtime (x64)** from Microsoft.

1. Unzip the download into its own folder, **on the same drive as SWTOR** (this makes starts much faster).
2. Run **SWTORModManager.exe** and click **Yes** when Windows asks for administrator permission.
   It needs this to work with the SWTOR launcher.
3. On the **Patch deck** tab, click **Game folder not set** and pick your SWTOR folder, the one with `launcher.exe` in it.

**The window has three tabs:**
- **Mod library**: your mods. Install them, switch them on or off and sort them.
- **Environment**: time of day and weather, if you have the mod for it (section 9).
- **Patch deck**: everything for playing, like **Open launcher**, **Apply mods**, **Options** and **Tools ▾**, and the
  console, which shows what the manager is doing.

**Split view**, next to the tabs, shows two of them side by side. Click the third tab to open it in the half you aren't
using, and drag the line between the halves to change their widths. Click **Split view** again to go back to one tab.

**Optional:** in **Options** (on the **Patch deck** tab), the **Login** tab saves your account so **Open launcher** can sign you in. Passwords
are encrypted and stay on your PC. The **Appearance** tab switches between dark, light and gold themes.

---

## 2. Play with mods

1. Open **SWTOR Mod Manager first**, and keep it open while you play.
2. On the **Patch deck** tab, leave **Auto-patch on PLAY ready** on. Turn on **Auto-click PLAY** if you want the game to start by itself.
3. Click **Open launcher** and log in.
4. When the PLAY button turns ready, your mods are applied automatically. Then click PLAY.

When you close the game, the manager puts the original game files back. It does the same if you close the launcher
without playing (on Steam only once Fast swap has its cache).

> Don't run the old SWTOR File Changer at the same time. Patching twice in one session breaks the game files.

---

## 3. Install a mod

1. **Drag the mod's .zip or folder onto the manager window.**
2. Check the **Import** window. Choose a category, check the title, and make sure the lines say **OK**.
3. Click **Import**.

The mod appears in your library and is applied the next time you play.

---

## 4. Make your own mod

A mod replaces something in the game with something else. You need to know **what to replace**:
- a **file path**, such as `/resources/art/dynamic/chest/texture_d.dds`, for textures, models and effects;
- a **node name**, such as `itm.gen.social_shared.command.inquisitor.tier5_chest`, for items.

You find these with the free **Jedipedia File Reader**.

### Step 1: Find what to change in the Jedipedia File Reader

1. Open **https://swtor.jedipedia.net/reader** in your browser (on a PC).
2. Drag your SWTOR folder onto the left side of the page, or click **Add .tor files** and pick the files in
   `Star Wars - The Old Republic\Assets`. The reader only reads your game files and never changes them.
3. Look around using the menu on the left:
   - **Files** (F2): textures, models, effects and sounds, with their full paths (`/resources/...`).
   - **Nodes** (F3): game objects. Items start with `itm.`, for example `itm.gen.social_shared...`.
   - **Ctrl+E** opens a file by name, or a node by its name.
4. When you've found it, **copy the full path or node name**. You'll paste it into the manager.

### Step 2a: Make one item look like another

You need two node names: the item **you're wearing**, and the item you **want it to look like**.

1. On the manager's **Patch deck** tab, choose **Tools ▾ → Extract a node**. Paste the node name of the item you **want it to look like**.
   The `.node` file is saved and its folder opens.
2. **Drag that `.node` file onto the manager window.**
3. In **Game path / node**, paste the node name of the item **you're wearing**.
4. Give it a title and click **Import**.

Repeat for each armor piece (head, chest, hands, and so on).

### Step 2b: Change a texture, model or sound

1. On the manager's **Patch deck** tab, choose **Tools ▾ → Extract a file**. Paste the file path. The original file is saved and its folder
   opens.
2. Edit it and save it **in the same format**. For textures, use an image editor that can open and save `.dds`
   files. Give your file a **new, unique name** (for example `myname_red_saber_d.dds`), so it can't clash with
   anyone else's mod.
3. **Drag your file onto the manager window.** In **Game path / node**, paste the same file path, and click
   **Import**.

For sounds, drop a `.wem` file and enter the sound's WEM id number.

### Step 3: Test it

Play as usual (section 2) and check your change in game. To change it again, edit your file in the manager's
`files` folder. The next time you play, the manager picks up the new version.

---

## 5. Share your mod

### The easy way: Export as zip

1. **Right-click the mod** in your mod list and choose **Export as zip (to share)**.
2. Pick where to save it (the Desktop is fine) and click **Save**.
3. A window opens with the zip selected. **Send that zip.** That's it.

The zip holds the mod's lines and every file they use, already in the right folders. The other person just
drags it onto their mod manager and clicks **Import**. It also includes a short **HOW TO INSTALL.txt** for
anyone who isn't sure what to do with it.

If some of the mod's files are missing from your `files` folder, the manager lists them and asks before leaving
those lines out.

### Making the zip by hand

A shared mod is a **.zip file** with your modded files and a **settings.txt** inside, all on the top level of the
zip, with no folders:

```
My Red Saber.zip
├── settings.txt
├── myname_red_saber_d.dds
└── myname_red_saber_glow_d.dds
```

**settings.txt** is a plain text file (make it in Notepad) with one **replace line** per file:

```
#-----MY MODS-----
#My Red Saber : turns the default saber blade red
replace /resources/art/fx/textures/saber_blade_d.dds myname_red_saber_d.dds
replace /resources/art/fx/textures/saber_glow_d.dds myname_red_saber_glow_d.dds
```

| Line | What it does |
|---|---|
| `#-----MY MODS-----` | The category the mod goes in (optional) |
| `#My Red Saber : ...` | The mod's name, with an optional note after ` : ` |
| `replace <game path> <your file>` | Replaces the game file with your file |

For item swaps, use `replacenode <item you're wearing> <your .node file>`:

```
replacenode itm.mtx.armor.season5.amended_mystic.chest itm.gen.social_shared.command.inquisitor.tier5_chest.node
```

**Easiest way to get the lines right:** your mod's lines are already in your own mod list. Click **Open
settings.txt** (bottom of the window), copy your mod's lines into the new settings.txt, and copy the files they
name from the manager's `files` folder.

**Make the zip:** put settings.txt and your files in an empty folder. Open the folder, **select all the files**
(not the folder itself), right-click, and choose **Send to → Compressed (zipped) folder**.

### Using a folder inside the zip

It's simplest to have no folders. If you do put files in a folder, the replace line must include that folder:

```
My Red Saber.zip
├── settings.txt
└── RedSaber
    └── myname_red_saber_d.dds
```

```
replace /resources/art/fx/textures/saber_blade_d.dds RedSaber/myname_red_saber_d.dds
```

When someone installs it, the manager creates the same `RedSaber` folder inside their `files` folder.

**Before you share,** drag your own zip onto the manager. If every line in the Import window says **OK**, it will
work for everyone else too.

---

## 6. Manage your mods

- **On or off:** click the box next to a mod, or next to a category to switch all of its mods.
- **Rename, add a note, or export to share:** right-click a mod.
- **Lock a mod so it's always on:** right-click it and choose **Lock**, click **Lock** under the mod's details,
  or press **Ctrl+L**. A padlock appears next to it. A locked mod can't be switched off or removed until you
  unlock it, and **Disable all** on its category leaves it on.
- **Reorder or move:** press and hold a mod or category, then drag it.
- **Undo:** Ctrl+Z.
- **Refresh:** click **Refresh** (bottom of the mod list) or press F5 to re-read your settings.txt and files.
  If you replace settings.txt with a new copy, the manager picks it up by itself.
- **Two mods change the same thing?** The higher one in the list wins. Drag the one you want above the other.
- **Keep a category at the end:** for mods that should only fill in where you have no other mod, such as a big pack of
  upscaled textures. Click **Open settings.txt** and put the line `## MOD MANAGER: STAYS LAST` right under the category's
  header. Every other category then stays above it, new ones too.

Your changes save automatically.

---

## 7. Fast starts (Fast swap)

**Fast swap** is on by default. The first time you play, and after you change mods, patching takes a little longer.
After that, mods load in under a second and the launcher doesn't need to repair anything.

It only works if you **open the manager before the launcher and keep it open until the game closes**. It also
needs enough free space on the game's drive: **Open launcher** warns you if there isn't, and says how much is missing.
If something isn't right, the manager patches the normal way.

**First time?** Follow **FAST SWAP FIRST TIME.md** step by step.

---

## 8. The same mods on two PCs (Sync)

**Sync** keeps your mod list and your mod files the same on all of your PCs. They meet in a folder that every PC can
reach: in Google Drive, on your home network, or on a USB disk. Other cloud drives should work too, but only Google
Drive has been tested.

**Set it up:**

1. On the PC with the mods you want to keep, click **Sync ▾ → Sync now** (bottom of the mod list) and choose the folder.
   All the files your mods use are sent there, so the first time can take a while.
2. If it's a cloud drive, wait until it has uploaded everything.
3. On your other PC, click **Sync ▾ → Sync now** and choose the same folder. If the two mod lists are different, it asks
   which one both PCs should have.
4. Your mods get into the game as always, the next time you play.

After that it runs by itself while the mod manager is open and the launcher and the game are closed. If it needs an
answer from you, the button says **Sync !**.

- **Space:** the folder needs a bit more than half the size of your mods. With Google Drive that counts toward your
  storage.
- **Changed the same mod on both PCs?** It asks which version to use. Everything else from both PCs is kept.
- **Changed the same file on both?** The newer one is used. The other one is in **Sync ▾ → Open replaced files**.
- **Not synced:** your options, logins and passwords, and the game folder.
- Don't change anything inside the `SWTOR MOD SYNC` folder yourself, and don't share it with people you don't trust:
  whoever can change it can change your mods.

---

## 9. Time of day and weather (Environment)

The **Environment** tab gives the planets a time of day and weather. It only works with the **Day/Night & Weather** mod.
That's a separate mod in beta, and it doesn't come with the mod manager.

**If you have the mod:**

1. Close the manager and run the mod's own installer. It asks for your File Changer folder: choose this manager's folder,
   the one with `SWTORModManager.exe` in it. If it suggests another folder first, click **No**. The mod also needs Python 3,
   and its installer tells you if that's missing.
2. Open the manager, go to **Environment** and click **Start**. It asks because the mod's scripts run with administrator
   rights. Only start them if you got the mod from its developer. It asks again if the scripts change.
3. Click **RNG** to roll new skies for all planets. Or choose a time of day and a weather in the list, then click
   **Generate**.
4. Your new skies go into the game like your other mods: the next time you play, or when you click **Apply mods**.

- **Lock** keeps a planet as it is when you roll. **On** switches the mod off for a planet, so it looks like the normal game.
- **Odds** sets how often each kind of weather comes up.
- While skies are being made, patching and Sync wait, so don't click PLAY yet. **Stop** ends it after the current planet.
- Skies can't change while you play, only when the game starts.
- The mod's own panel still works. Only one of the two can make skies at a time.

---

## 10. If something goes wrong

| Problem | Fix |
|---|---|
| Mods don't show in game | Wait for the manager to say patching is done before clicking PLAY. Check that the mod is on. Did the launcher stay open since your last game? Then click **Apply mods** before you click PLAY again. |
| A line says **File missing** | Import the mod again. |
| The game won't start (e.g. a C5 error) | Close the game and the launcher. Choose **Tools ▾ → Check game archives**, then **Tools ▾ → Fast swap: clear cache**, and open the launcher so it repairs your game files. On Steam, let Steam verify the game files instead. Or click **Restore backup**. |
| "Already patched – are you sure?" | Click **No**. Patching twice breaks the game files. |
| Auto-patch doesn't react | Make sure you clicked **Yes** to the administrator prompt, and keep the launcher window visible. |
| "Close the launcher, then open it again" | Some game files still have mods in them, and the launcher has to repair them first. Close it, click **Open launcher** and let it finish. If the manager asks what to do with them, choose **Set aside**. On Steam the launcher doesn't repair them, so let Steam verify the game files instead. |
| "not cached - see console" | Your mods are in, but some game files still had older mods in them, so Fast swap couldn't save clean copies. If you removed a mod, it may still show, and the game folder can grow each time you play. On Steam, right-click the game in your library and choose **Properties → Installed Files → Verify integrity of game files**. Without Steam, click **Open launcher** and choose **Set aside**. Then apply your mods again. |
| "Waiting for a game file" | Another program is using a game file. Don't click PLAY yet. The manager keeps trying, and the message goes away once it's done. |
| The console says **mod file(s) left out** | Another program was using those files. Close it, and they're added the next time you play. |
| The button says **Sync !** | It's waiting for you. Click **Sync ▾** to see why, then **Sync now**. |
| **Environment** says Python or a package is missing | Install Python 3 from python.org with **Add python.exe to PATH** ticked. Then open a terminal, run `python -m pip install numpy pillow`, and click **Try again**. |
| Can't log in | **Tools ▾ → Login troubleshooter**. |

If you need help, include your latest log file (**Logs**, bottom of the window).

---

## 11. Uninstall

Close the game while the manager is still open, so the original game files go back. Then close the manager and
delete its folder.
