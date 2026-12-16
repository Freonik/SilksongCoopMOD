SilksongCoop @VERSION@ - co-op mod for Hollow Knight: Silksong (macOS and Linux)
================================================================================

One player hosts a co-op world and the others join through Steam (with an invite, no ports to open)
or with the host's address and the session code: they share the world, see each other in real time
and fight the same enemies and bosses together. Up to 4 players. It is a BepInEx 5 plugin.
Windows, macOS and Linux players can play together.

You need:
  - Hollow Knight: Silksong 1.1.33339 (Sea of Sorrow, the tested version), the
    native macOS or Linux version. With another game version the mod turns itself off and the
    game runs normally, without errors.
    The mod is built and tested on Windows; nobody has tested it on macOS or Linux yet: if
    something goes wrong, please report it (section 9).
  - Every player must have the SAME version of SilksongCoop installed.
  - If you play on Linux through Proton (Steam Play), this package is not for you: use the Windows
    one (section 2).

The mod uses the game's language (the same 11 languages as the game).

(Instrucciones en español: LEEME.txt)


1. INSTALL ON macOS
-------------------

  1. Close Hollow Knight: Silksong.
  2. Unzip the .zip (double-click it) and open the folder.
  3. Double-click "Install SilksongCoop.command". A Terminal window opens and installs the mod.
  4. When it finishes, the window shows the LAST STEP, done only once: in Steam, right-click
     Hollow Knight: Silksong > Properties > General > Launch options, and type:
         ./run_bepinex.sh %command%
     (the installer already copied it: paste it with Cmd+V).
  5. Start the game from Steam: "Multiplayer" appears in the main menu.

The first time, macOS may refuse to open the installer ("Apple could not verify..."). Press "OK",
open System Settings > Privacy & Security, scroll to the bottom and press "Open Anyway" next to
"Install SilksongCoop.command". The installer is a short script: you can open it with TextEdit to
read what it does.
Or run it from Terminal: type "bash " (with a space), drag "Install SilksongCoop.command" into the
Terminal window and press Return.

If the game is not in the usual Steam folder, the installer asks you to drag the game folder into the
Terminal window (in Steam: right-click Hollow Knight: Silksong > Manage > Browse local files).


2. INSTALL ON LINUX (and Steam Deck)
------------------------------------

  1. Close Hollow Knight: Silksong. On Steam Deck, switch to desktop mode.
  2. Unzip the .zip and open a terminal in the folder it creates (in many file managers:
     right-click > Open in terminal).
  3. Type:
         bash install.sh
     and press Enter.
  4. When it finishes, do the LAST STEP, only once: in Steam, right-click Hollow Knight: Silksong >
     Properties > General > Launch options, and type:
         ./run_bepinex.sh %command%
  5. Start the game from Steam (on Steam Deck, game mode works too): "Multiplayer" appears in the
     main menu.

The installer looks for the game in the Steam folders (the Flatpak one too) and their libraries. If
it does not find it, it asks for the folder: drag it into the terminal or type its path. You can also
give it from the start: bash install.sh "<game folder>".

WITH PROTON (if Properties > Compatibility forces a Steam Play tool): the game that runs is the
Windows one, so use the Windows package (SilksongCoop-@VERSION@.zip): copy the contents of its
"files" folder into the game folder, next to "Hollow Knight Silksong.exe", and set the launch
options to:
    WINEDLLOVERRIDES="winhttp=n,b" %command%
Without that line Proton does not load BepInEx and "Multiplayer" does not appear.


MANUAL INSTALL (macOS and Linux)
--------------------------------

  1. Copy the contents of the package's "files" folder (the BepInEx folder, run_bepinex.sh, the
     libdoorstop library, .doorstop_version and changelog.txt; the ones starting with a dot are
     hidden) into the game folder: on macOS, next to "Hollow Knight Silksong.app"; on Linux, next to
     the executable ending in .x86_64.
  2. Open run_bepinex.sh in a text editor and, on the line executable_name="", put the name of the
     .app (macOS) or of the .x86_64 executable (Linux) between the quotes.
  3. Set the Steam launch options from section 1 or 2.
  4. On macOS, if the game does not start with the mod, remove the download mark from Terminal:
         xattr -dr com.apple.quarantine "<game folder>"


3. HOST A WORLD (the one who invites)
-------------------------------------

  1. Main menu > Multiplayer. Type your name.
  2. "Host a game" > "New world" (or pick one you already have) > "Create".
  3. With Steam, your Steam friends can join right away. To invite someone: Pause > Multiplayer >
     "Invite via Steam".
  4. By IP, give your friends:
       - your address (IP),
       - the port (26960),
       - the session code shown on screen.
     The code and the IP are also in Pause > Multiplayer.

Which address to give:
  - Same home (same network or wifi): the IP shown in Pause > Multiplayer (usually 192.168.x.x).
  - Over the internet: Steam is the easiest. By IP, use a virtual LAN program (section 5) and give
    the IP that program assigns you.

On macOS, the first time you host you may see "Do you want the application to accept incoming
network connections?": press "Allow".


4. JOIN A WORLD (the guest)
---------------------------

Through Steam (no ports to open):
  - Accept the host's invite or press "Join game" in your Steam friends list. Also in Multiplayer >
    "Join a game" > "Steam friends".

By IP:
  - Main menu > Multiplayer > "Join a game": type the host's address, the port and the session
    code. Next time, use "Recent games".

In the same game some players can join through Steam and others by IP.

Your character is saved in the host's world, on their computer. If you join that world again, you
get it back.


5. PLAYING OVER THE INTERNET BY IP (without Steam)
--------------------------------------------------

Through Steam you need nothing: this section is only for players joining by IP.

Do not open ports on your router: it exposes your computer to the internet. Instead, both of you
install the same virtual LAN program, such as ZeroTier or Tailscale (both have Windows, macOS and
Linux versions), and join the same network in it. The guest joins with the IP that the program gives
the host.

On the same network (same home) none of this is needed.


6. WHERE WORLDS AND SETTINGS ARE SAVED
--------------------------------------

Co-op worlds (up to 4) are saved only on the host's computer, apart from your normal saves, in the
SilksongCoop/Worlds folder inside the game's data folder:
  - Linux: in your home folder, .config/unity3d/Team Cherry/Hollow Knight Silksong
  - macOS: in your home folder, Library/Application Support (the Team Cherry game folder)

To back up a world or move it to another computer, copy its folder. Your mod settings are in
<game folder>/BepInEx/SilksongCoop.settings.json.


7. CAPE COLOR AND SKINS
------------------------

In Pause > Multiplayer > "Your Hornet": "Cape color" to pick a color and "Shade" to make it lighter
or darker. Everyone sees it.

Skins: put each skin (a folder with its sheets) in
  <game folder>/BepInEx/plugins/SilksongCoop/Skins
(the "Open the skins folder" button in the same menu opens it) and pick it with "Skin". The others see it
even if they do not have it: they receive it when they join.


8. UNINSTALL
------------

If you have your own skins, save them first: they are inside the mod folder. Then close the game and
run the installer with --uninstall:
  - macOS: in Terminal, type "bash " (with a space), drag "Install SilksongCoop.command", type
    " --uninstall" and press Return.
  - Linux: bash install.sh --uninstall
It removes the mod; BepInEx is removed only if this installer put it there and no other plugins or
patchers are left. Then clear the launch
options in Steam (Properties > General). Your settings, your co-op worlds and your saves are not
deleted.

If something is left broken, Steam fixes it: right-click Hollow Knight: Silksong > Properties >
Installed Files > Verify integrity of game files.


9. IF SOMETHING GOES WRONG
--------------------------

  - "Multiplayer" does not appear in the menu: check the Steam launch options
    (./run_bepinex.sh %command%), that the game is version 1.1.33339, and install again. If
    <game folder>/BepInEx/LogOutput.log exists, BepInEx started; if not, it did not.
  - The guest cannot connect: check the address, the port and the code; that both have the same
    mod version; and, over the internet, that both are in the same virtual network (section 5) or
    use Steam.
  - If Steam updates the game to another version, the mod turns itself off until a mod version for
    the new one comes out (the game keeps working normally).

The mod's log is at:
  <game folder>/BepInEx/SilksongCoop.log
(and the previous one, SilksongCoop.prev.log, in the same folder). It does not contain your user
name, your computer's name, IP addresses or session codes.

To report a problem: in the game, Multiplayer > "Report a problem" (in the main menu or the pause
menu) opens the Discord server and a folder with a clean copy of the log, ready to attach. Nothing is
sent until you post it yourself:
  https://discord.gg/xAa9xr9P8h
Say that you play on macOS or Linux: they are the least tested systems.


10. LICENSE AND WARRANTY
------------------------

SilksongCoop is MIT licensed (LICENSE.txt). It is provided as is, WITHOUT ANY WARRANTY: use it at
your own risk and back up your saves before playing. It is an unofficial fan project, not affiliated
with Team Cherry. The third-party components (BepInEx, HarmonyX, BouncyCastle) and their licenses
are listed in THIRD_PARTY_NOTICES.txt.
