SilksongCoop @VERSION@ - co-op mod for Hollow Knight: Silksong
==============================================================

One player hosts a coop world and their friends join through Steam (with an invitation, no ports to
open) or with the host's address and the game code: you share the world, see each other in real
time and fight the same enemies and bosses together. Up to 4 players. It is a BepInEx 5 plugin.

You need:
  - Hollow Knight: Silksong 1.1.33339 (Sea of Sorrow) or 1.0.30000 on Windows (the verified
    versions). With any other game version the mod turns itself off and the game runs normally,
    without errors.
    You don't have to launch the game from Steam.
    macOS and Linux have their own packages (the zips ending in -macOS.zip and -Linux.zip). On
    Linux with Proton (Steam Play) use this one, installed by hand (section 2), with the Steam launch
    option WINEDLLOVERRIDES="winhttp=n,b" %command%. Nobody has tested it yet.
  - Every player must have the SAME version of SilksongCoop installed.

The mod uses the game's language (the same 11 languages as the game).

(Instrucciones en español: LEEME.txt)


1. INSTALL (with the installer)
-------------------------------

  1. Close Hollow Knight: Silksong.
  2. Extract the whole .zip into any folder (right-click > Extract All). Don't run it from inside
     the .zip.
  3. Open the folder and double-click "SilksongCoop Setup.exe".
  4. The installer opens. Check that the game folder is the right one (if it isn't found, click
     "Browse…") and click "Install".

The installer:
  - Looks for the game folder (Steam, its libraries and the usual paths). If there are several,
    pick yours from the list. To find it by hand: in Steam, right-click Hollow Knight: Silksong >
    Manage > Browse local files.
  - Checks that the package is complete and unchanged (SHA256SUMS.txt) and, when done, that what
    it copied is identical.
  - Installs BepInEx 5.4.23.6 (the official release, unmodified) if you have no mod loader. If
    you already have BepInEx 5 it leaves it as it is and tells you. If only leftovers of a BepInEx
    whose folder was deleted remain (winhttp.dll, doorstop_config.ini), it replaces them with its
    own. If there is BepInEx 6 or another loader (MelonLoader...), it installs nothing and tells
    you what it found: two loaders are not mixed.
  - Copies the mod to <game folder>\BepInEx\plugins\SilksongCoop.
  - Writes down what it put in the "SilksongCoop-install" folder inside the game folder. Don't
    delete it: uninstalling needs it.
  - It doesn't change any game file.

Then open Hollow Knight: Silksong: "Multiplayer" appears in the main menu.

Windows may warn when you open "SilksongCoop Setup.exe" ("Do you want to run this file?" or
"Windows protected your PC"): that happens with any file downloaded from the internet that isn't
signed. Click "Run" (or "More info" > "Run anyway"). The installer is open source: its code is on
GitHub (tools/installer/launcher). If you'd rather not use it, install by hand (section 2).

If Windows won't let the installer write to the game folder, right-click "SilksongCoop Setup.exe"
and choose "Run as administrator".

To update to a new mod version, open the installer from the new package and click "Update": it
installs over the old one and keeps your skins and settings.

Is there a new version? The installer checks GitHub when it opens and, if there is one, a banner
with a download link appears at the top; "What's new" (bottom right) shows what it brings. Without
internet nothing happens. To play together, everyone needs the same version.


2. INSTALL BY HAND (without the installer)
------------------------------------------

If you'd rather not use the installer, or it doesn't work on your PC:

  1. Close Hollow Knight: Silksong.
  2. Find the game folder: in Steam, right-click Hollow Knight: Silksong > Manage > Browse local
     files. "Hollow Knight Silksong.exe" is inside.
  3. If you do NOT have BepInEx 5: copy the contents of the package's "files" folder
     (winhttp.dll, doorstop_config.ini, .doorstop_version, changelog.txt and the BepInEx folder)
     into the game folder, next to "Hollow Knight Silksong.exe". When Windows asks, choose
     "Replace the files in the destination".
  4. If you ALREADY have BepInEx 5: copy only the package's "files\BepInEx\plugins\SilksongCoop"
     folder to <game folder>\BepInEx\plugins. Don't mix BepInEx 6 with this mod.
  5. Open the game: "Multiplayer" appears in the main menu.

To remove it by hand: delete the <game folder>\BepInEx\plugins\SilksongCoop folder (if it holds a
Skins folder with your own skins, keep them first). If you use no other BepInEx mods, also delete
the BepInEx folder and the winhttp.dll, doorstop_config.ini, .doorstop_version and changelog.txt
files from the game folder.


3. HOST A WORLD (the one who invites)
-------------------------------------

  1. Main menu > Multiplayer. Type your name.
  2. "Host a game" > "New world" (or pick one you already have) > "Create".
  3. With Steam, your Steam friends can already join. To invite someone: Pause > Multiplayer >
     "Invite via Steam".
  4. By IP, give your friends:
       - your address (IP),
       - the port (26960),
       - the game code shown on screen.
     The code and the IP also appear in Pause > Multiplayer.

Which address to give:
  - Same home (same network or wifi): the IP shown in Pause > Multiplayer (usually 192.168.x.x).
  - Over the internet: Steam is the easiest. By IP, use a virtual LAN program (section 5) and give
    the IP that program assigns you.


4. JOIN A WORLD (the guest)
---------------------------

Through Steam (no ports to open):
  - Accept the host's invitation or click "Join game" in your Steam friends list. Also in
    Multiplayer > "Join a game" > "Steam friends".

By IP:
  - Main menu > Multiplayer > "Join a game": type the host's address, the port and the game code.
    Next time, from "Recent games".

In one game, some players can join through Steam and others by IP.

Your character is saved in the host's world, on their PC. If you join that world again, you get it
back.


5. PLAYING OVER THE INTERNET BY IP (without Steam)
--------------------------------------------------

Nothing is needed through Steam: this section is only for those who join by IP.

Don't forward ports on your router: it exposes your PC to the internet. Instead, both install the
same virtual LAN program, such as Radmin VPN, ZeroTier or Tailscale, and join the same network in
it. The guest joins with the IP that program gives the host.

The first time you host, Windows may ask whether the game can use the network: tick
"Private networks" and "Public networks" (virtual LAN programs usually show up as public) and
click "Allow".

On the same network (same home) none of this is needed.


6. WHERE WORLDS AND SETTINGS ARE SAVED
--------------------------------------

Coop worlds (up to 4) are saved only on the host's PC, apart from your normal saves, in the game's
data folder:

  C:\Users\<your user>\AppData\LocalLow\Team Cherry\Hollow Knight Silksong\SilksongCoop\Worlds

To back one up or move a world to another PC, copy its folder. Your mod settings are in
<game folder>\BepInEx\SilksongCoop.settings.json.


7. CAPE COLOR AND SKINS
-----------------------

In Pause > Multiplayer > "Your Hornet": "Cape color" to pick a color and "Shade" to make it
lighter or darker. Everyone sees it.

Skins: put each skin (a folder with its sheets) in
  <game folder>\BepInEx\plugins\SilksongCoop\Skins
(the "Open the skins folder" button in the same menu opens it) and pick it with "Skin". Others see
it even if they don't have it: they receive it automatically when joining the game.


8. UNINSTALL
------------

Close the game, open "SilksongCoop Setup.exe" (from the same package) and click "Uninstall". It
removes the mod and only what the installer put there:
  - BepInEx is removed only if the installer put it there and no other plugins are left. If there
    are, it stays and the installer tells you (once you remove them, "Uninstall" again removes
    BepInEx).
  - If you already had BepInEx before installing, it stays as it was.
  - Your skins, settings, coop worlds and saves are not deleted.

If something is left wrong, Steam fixes it: right-click Hollow Knight: Silksong > Properties >
Installed Files > Verify integrity of game files.


9. IF SOMETHING FAILS
---------------------

  - The installer doesn't open: right-click "SilksongCoop Setup.exe" > "Run as administrator", or
    install by hand (section 2).
  - "Multiplayer" doesn't appear in the menu: check the game is version 1.1.33339 or 1.0.30000 and install
    again. The mod's log says whether it turned itself off because of the game version.
  - The guest can't connect: check the address, port and code; that both have the same mod
    version; and, over the internet, that both are on the same virtual LAN (section 5) or join
    through Steam.
  - If Steam updates the game to another version, the mod turns itself off until a mod version
    for the new one is out (the game keeps running normally).

The mod's log is at:
  <game folder>\BepInEx\SilksongCoop.log
(and the one from the previous run, SilksongCoop.prev.log, in the same folder). It doesn't contain
your user name, the PC name, IP addresses or game codes.

To report a problem: in the game, Multiplayer > "Report a problem" (in the main menu or in the
pause menu) opens the Discord server and a folder with a clean copy of the log, ready to attach.
Nothing is sent until you post it yourself. The server is in English:
  https://discord.gg/xAa9xr9P8h
You can also ask for help there or find people to play with.


10. LICENSE AND WARRANTY
------------------------

SilksongCoop is MIT licensed (LICENSE.txt). It is provided as is, WITHOUT ANY WARRANTY: use it at
your own risk and back up your saves before playing. It is an unofficial fan project, not related
to Team Cherry. The third-party components (BepInEx, HarmonyX, BouncyCastle) and their licenses
are in THIRD_PARTY_NOTICES.txt.
