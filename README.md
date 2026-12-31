# SWTOR Mod Manager

A simple way to install, organise and apply File Changer–style mods for Star Wars: The Old Republic.

> ⚠️ **Read [GETTING STARTED.md](GETTING%20STARTED.md) before using the mod manager.** It covers setup, the
> right order to start things in, and how to avoid breaking your game files.

## Download

**[SWTOR Mod Manager 1.0.20.zip](download/SWTOR%20Mod%20Manager%201.0.20.zip)**: click it, then click the
download button (↓) at the top right of the page. Unzip it into its own folder on the same drive as SWTOR,
then run `SWTORModManager.exe`.

**Requirements:** Windows 10 or 11 (64-bit) and the
[.NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/9.0). The app runs as administrator.

What's new: see [RELEASE NOTES.md](RELEASE%20NOTES.md).

### Updating from an older version

1. Close the game while the mod manager is still open, so it can put the original game files back. Then close the
   launcher, if it's open, and the mod manager. If you played with DirectX 12, versions before 1.0.11 don't put the
   files back, so the new one does it in step 4.
2. Unzip the new version, for example in your Downloads folder.
3. Copy everything from its `SWTOR Mod Manager` folder into your old mod manager folder, the one with
   `SWTORModManager.exe` in it. When Windows asks, choose **Replace the files in the destination**.
4. Run `SWTORModManager.exe` in your old folder before you open the launcher again. The title bar shows the
   new version number, and your mods are still in the list. If your old version was 1.0.10 or older and you played
   with DirectX 12 on Steam, there may be one more step: see "Also in 1.0.11" in
   [RELEASE NOTES.md](RELEASE%20NOTES.md).
5. Open the launcher as usual. The first time, it can take longer until your mods are in. Wait until the mod manager
   says **Files patched** or **Mods swapped in** before you click PLAY.

Don't delete your old folder. It has your mods and settings in it, and the new files only replace the app and
its guides.

## Features

- **Drag and drop to install.** Drop a mod's .zip or folder onto the window, check it, and click Import.
- **One-click mod library.** Turn mods on or off one at a time or by category. Rename them, add notes, drag
  them into any order, and lock the ones you always want on.
- **Share your mods.** Right-click a mod and choose **Export as zip** to get a zip anyone can drag onto their
  own mod manager.
- **Automatic patching.** Mods are applied as soon as the launcher's PLAY button is ready.
- **Fast swap.** After the first run, mods load in under a second. See
  [FAST SWAP FIRST TIME.md](FAST%20SWAP%20FIRST%20TIME.md).
- **Same mods on every PC.** Sync keeps your mod list and mod files the same on two or more PCs, through Google
  Drive, your home network or a USB disk.
- **Split view.** See two tabs side by side, for example your mod list and the patching controls.
- **Time of day and weather.** The Environment tab controls the skies of 37 planets. It needs the Day/Night & Weather mod,
  a separate mod in beta that isn't part of this download.
- **Safer game updates.** Clean game files are put back before the launcher can see modded ones.

Tested on the SWTOR standalone launcher. Steam installs are supported, but have had less testing.

## "Virus detected" warnings

Some antivirus programs, including Windows Defender, may flag the download. This is a false positive. The
app isn't signed with a paid certificate, it's new, it runs as administrator, and it does things antivirus
programs are cautious about: clicking PLAY in the launcher for you, saving your login (encrypted with
Windows' own data protection), and editing the game's `.tor` files. The full source code is in this repo,
so you can see exactly what it does, or build it yourself.

If Defender removes the download, open **Windows Security → Virus & threat protection → Protection history**,
select the entry, and choose **Actions → Allow on device**.

To check that you have the genuine 1.0.20 zip, run this in PowerShell (change the path if the zip isn't in
your Downloads folder):

```powershell
Get-FileHash "$HOME\Downloads\SWTOR Mod Manager 1.0.20.zip"
```

It should print `73338BDD24266D71478781BF00E77DD61489A85AD8B596C384C480FDA0F1D798`. This one check covers
every file in the zip.

To check that you have the genuine 1.0.20 exe, run this in PowerShell in the app's folder:

```powershell
Get-FileHash SWTORModManager.exe
```

It should print `FF6A600D9B98F875B9B25D35CB5679F46FACCC4A482EDD8CA7C9F8D64F5C84B4`.

## Building from source

Install the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0), then:

```powershell
cd src
dotnet build -c Release
```

The app is written to `bin\Release\net9.0-windows\`.

## Disclaimer

Use at your own risk. Modding game files isn't supported by the game's publisher. This project is not
affiliated with or endorsed by Electronic Arts, BioWare, Broadsword or Lucasfilm. Star Wars: The Old
Republic and related names are trademarks of their respective owners.
