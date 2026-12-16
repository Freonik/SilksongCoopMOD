# Changelog

[Español](CHANGELOG.es.md)

## 0.70.0 (Unreleased: not published yet)

- **Fixed: reviving got stuck.** If a player died for real while the host still saw someone standing, the host kept them
  as "down" forever. After that, "X is reviving you" started and stopped over and over and never finished.
- **Fixed: floating in the air after coming back from the menu while down.** Hornet could come back without gravity and
  fly around the room. Now her normal physics come back if anything left her that way.
- **Fixed: a new character started with the host's mask shards and spools already taken.** They could never get them.
  Now a new character starts with nothing picked up.
- **Fixed: a bind that revives nobody no longer uses up silk.** If your partner got up before your bind finished, or the
  host said no, you get the silk back.
- **Fixed: a parry ending (the Phantom) no longer waits for players who are down or paused**, and Hornet always gets
  control back if the parry fails. The boss no longer changes hands in the middle of it, and the ending no longer gets
  lost if it starts while your partner is still loading the room.
- **Fixed: capturing an enemy as the host** now raises the room for everyone, as it does for guests.
- **Fixed: grass and platforms after reconnecting.** They could stop reacting to your partner after leaving and joining
  again.
- **Fixed: quests.** When two players finished different parts of the same quest, the last one to save overwrote the
  other. Now both count. A recovered character no longer gets a quest reward twice, and after reconnecting a quest the
  group finishes again (like a delivery) gives its reward again.
- **Fixed: key doors.** Two players opening the same door at once used up two keys. Now each one pays a single key.
- **Fixed: spike pendulums swinging the opposite way** on your partner's screen, about half of the time.
- **Fixed: "Go to them" from the sea could leave the screen loading forever** when the fishing ended. From the sea you
  now go back on the boat, as the game does.
- **Fixed: the pause menu could not be closed** if something kept running behind it, like the boat bringing you back
  from fishing.
- **Being kicked shows "The host kicked you from the game"** again. A message about your character hid it.
- **Fixed: rosary gifts** could create rosaries if you spent them while the gift was on its way.
- **Fixed: saving.** The world is no longer saved while it is still loading, and the guest's character is only confirmed
  once it is really on disk. Changing hosts saves in order.
- **Fixed: the fishing contest at sea** now shows the live fish to whoever arrives late. If the player who started it
  leaves, the round ends for the others and the next one works again (before, no more fish came out).
- **Fixed: sounds and spawns of some boss rooms** could play twice on your partner's screen.
- **Fixed: hitting a breakable object or a loot pile sometimes did nothing.**
- **Fixed: the first bind scene was marked as seen for everyone** when a guest saw it.
- **Fixed: a 60 ms hitch** when a partner's stand-in (like at the dice game or in the Phantom ending) appeared.
- **Updater and installers:**
  - **The in-game updater no longer replaces BepInEx** if our installer did not put it there.
  - **macOS and Linux: updating no longer breaks `run_bepinex.sh`.** The game could stop starting from the script.
  - **If the mod is off because the game version is not checked yet, it still tells you about a new mod version.**
  - Versions with a suffix (like `v0.70.0-hotfix`) are recognized.
  - **Installing removes the mod files the new version no longer ships**, and the leftovers from the updater.
  - **macOS and Linux: uninstalling keeps your settings and skins**, and only removes BepInEx if our installer put it
    there.
- **Connection:**
  - **A wrong or late message during the handshake no longer drops the connection** with "wrong code".
  - **A late hello no longer closes a connection that was already working.**
  - Large unreliable messages no longer leak memory.
  - Leaving a game sends the goodbye in a few short bursts instead of all at once.
- **Menus:**
  - **Creating a world twice with a double click** no longer happens, and errors when creating or deleting are shown.
    "Yes, delete" is no longer selected by default.
  - **Controller:** the menu no longer loses its selection when the selected button hides. Reaching a text field no
    longer starts typing (press A), and B stops typing without leaving the menu. Before, a controller could not get out
    of a text field.
  - **Kick asks again if the player list changes**, so it never kicks someone else.
  - **Skins that never arrived are asked for again.**
- **Stability:**
  - A failed start-up no longer leaves half of the mod running, and the game can always be closed.
  - **The log no longer fills up with the same error:** it keeps the first copies and then a summary, up to 10 MB.
  - If the main save file is missing, the newest complete copy is used.
  - Less work every frame on pendulums, the mines lift, the rail rings and the flea scoreboard.
- Network protocol 39: everyone needs 0.70.0.
- **macOS and Linux:** if you installed with an older `install.sh`, the in-game updater no longer updates BepInEx. Run
  the new `install.sh` once to fix that.

## 0.69.0 (2026-12-15)

- **Fourth Chorus (the lava boss), the same on both screens:**
  - **The head no longer shows up away from the body.** The body moves smoothly and turns around together with the head
    on every screen. That was also what looked like the boss lagging.
  - **The hand flash, the punch and the updrafts** show up in the same place for everyone.
  - **The phase no longer goes back** when another PC starts moving the boss. Before, it kept attacking as in an earlier
    phase and the floor broke differently for each player.
  - **The entrance:** the lava bursts and the boss rises out of it at the same time on every screen. Before, your partner
    saw it pop in, already roaring.
  - **The death:** it no longer dies twice on your partner's screen. The rocks that blow up at the end took its health
    again and the death started over.
  - **The pieces of the rocks** that blow up land in the same place for everyone.
  - **The arms and hands move with the body.** Before, on your partner's screen, the hands shot across the room ahead of
    the swipe.
- **Enemies and bosses no longer jerk on your partner's screen.** Before, they jumped ahead and came back when a hit
  froze the game for a moment, when they stopped short, when they started moving after standing still and when another
  PC started moving them.
- Fixed an error while checking a room's objects.
- Network protocol 38: everyone needs 0.69.0.

## 0.68.0 (2026-12-14)

- **Fixed: calling the Bell Beast.** When someone called it at a station, it only arrived on their screen: their
  partner kept seeing "Call" with an empty station. Now it arrives for everyone in the room, and anyone can use it to
  travel.

## 0.67.0 (2026-12-14)

- **No more drops on network hiccups of up to a minute:** the connection waits 60 s without data before dropping (was 30).
- **Ant colony arena:** the enemy that leaves its camp when the fight starts no longer stays lying on the partner's
  screen, and the arena ends the same for everyone.
- **Enemies nobody could kill:** if you left a room while your partner was down in it and came back, each PC thought the
  other one moved the enemies: they stood still and didn't die. Now whoever stays in the room takes them even while down,
  and hands them back when you return.
- **Mossberries for both:** the one dropped by the flying bug that carries it (when it dies or hears the needle) and the
  one that falls from a vine when you hit it also show up on your partner's screen, even when the other player does it.
  Each player picks up their own.
- **Bell Beast stations:** if a partner opens (pays for) one, "Inspect" no longer stays over the pole on your screen: you
  get "Travel" and the beast arrives just like on theirs.
- **Ability shrines:** when a partner enters the room, the silk cloud that looks like a boss scream no longer appears
  around the shrine (at the silk spear one it covered half the screen). The room's particles are only restarted if they
  were already running.
- **Boss fights that never started:** inside the arena (between its gates) you count as present even if you're not in
  the middle. Before, if one player walked to the far end of the Bell Beast arena and the other came in later, each one
  waited for the other and the fight never started.
- **Opening a world while the PC stalls:** a long PC freeze while loading no longer makes the world "fail to load" and
  send you back to the title screen.
- **Free revive:** "Silk to revive" has a new choice, "Free".
- Fixed an error with the broken lamps in the ant colony when a partner hit them.

## 0.66.0 (not released on its own, included in 0.67.0)

- **Works with Silksong's December 14 patch (1.1.33404).** The mod still works with 1.1.33339 too; everyone in the game
  needs the same game version. The patch doesn't change anything in the save: your saves stay the same.
- **Rings that rise when you hang on them:** what the patch hooks to their start and stop (the room's sounds and
  effects) also shows and plays when a partner moves the ring.
- **Enemies another PC moves:** if on that PC a part of the enemy deals no damage because it's switched off (the patch
  adds a way to switch it off and on with a delay), it doesn't hurt you on your screen either.
- **Fewer files in each release:** the **Update** button uses four files for the three systems instead of fifteen, and
  still downloads only what changed. It now also updates from the game on 1.1.33339 (before, it asked for the installer
  if your game wasn't the latest version). Coming from 0.61.0, install this one with the installer, once.
- **The new-version notice no longer covers "Back":** on the title screen and in the mod's menus, the notices at the
  bottom right move to the right of the buttons, and the new-version one goes away when you open **Multiplayer**.
- Network protocol 36: everyone needs 0.66.0.

## 0.65.0 (not released on its own, included in 0.67.0)

- **No more stutters from the mod while you play.** No frame of the mod should take more than about 5 ms while you play.
  What used to eat a whole frame is now split over several frames, runs on another thread or happens while the screen
  is black, where you can't notice it.
  - **Room index.** The room's objects are walked once, in 1.5 ms slices per frame, and every part of the mod reads
    that index. Before, each part searched all loaded objects on its own, at 7-10 ms per search.
  - **Enemies when you enter a room.** Registration, arenas, FSMs, followers and directors now go in steps, over
    several frames. Before, they took 21-34 ms at once.
  - **Shared scenes, the boss bar and ambient particles.** These are also split over several frames. Particles
    restart with the same seed and the same fixed steps on every PC.
    The boss name is looked up without waking FSMs that haven't started yet (before, ~20 ms when the bar appeared).
  - **Lifts and crank platforms.** When a partner changes rooms, they wait for the index instead of searching on their
    own (before, ~13 ms in that frame).
  - **When the session starts.**
    - The mod's code is compiled ahead of time on another thread.
    - To know what Hornet spawns, the game's code is checked on another thread. Big patches go in while the screen is
      black. Before, this took about 80 frames of 5-46 ms. Small ones go in while playing, only on a quiet frame for the
      mod. Whatever gets attached to Hornet is checked while the screen is black on each room change (before, ~2–3 ms on
      the first frame of every room).
    - That check starts in the main menu, with the game's Hornet and with whatever each tool throws, so the big
      patches go in during the first load. Before, more than 100 had to wait for the next room (or 5 minutes), and
      until then your partner could not see some of your tools (Pimpilo's bomb, the pins, the harpoon).
    - The boss bar and the partner HUD are prepared during loading. The name letters, while the game builds the main
      menu (before, ~70 ms on the first frame when hosting or joining).
  - **Partners in view.**
    - Their sounds and enemy sounds no longer hitch looking up a missing clip: loaded clips are walked in slices from
      the moment the room loads, and the sound waits its turn without being lost (before, ~6 ms at once). A sound that
      waited for that search gets more leeway before it counts as late, and the log says every 30 s how many of your
      partner's sounds did not play and why (late, no clip, queue full).
    - When a partner enters your room, the pieces of their Hornet are prepared over several frames (before, 5–7 ms at
      once). Each piece is trimmed once per session, prepared ahead of time (in slices or while the screen is black) even
      with nobody in view, and later rooms copy the trimmed one (before, it was redone in every room, with pieces of up
      to ~7 ms and up to ~13 ms on the partner's first frame).
    - What your partner draws is looked up among the game's loaded assets only while the screen is black, on every room
      load. Before, the first time you saw them run or hit something, that lookup cost 11–19 ms at once (the game call
      alone takes 5–7 ms and can't be split). While you play, everything comes from what was prepared during the load.
    - What the game creates on the fly inside another piece, like the impact of silk shots, now also shows on your
      partner's screen.
    - The templates of what each tool throws (bullets, bombs, saws) are prepared in the main menu, so the first time one
      shows up on your screen it no longer costs ~8 ms at once.
    - The darkness with a light hole per player costs half as much per frame (from ~1 to ~0.5 ms) and reads a reduced
      copy of the texture (from 11 MB to 0.7 MB of memory).
  - **When someone joins.** The host no longer hitches: the new character is prepared once, during loading. Before, it
    cost the host 14 ms every time someone joined. Whoever joins reads the received world on another thread (before,
    ~70 ms at once in the menu). The first character the host receives is no longer read back from disk to compare it
    (from 7.5 to ~3 ms). Sending the world to whoever joins, or saving their character, no longer happens in the same
    frame as saving the world (before, 8–12 ms together). Sending them the world is split over two frames: their
    character is read in one and the world is built in the next (before, 5–7 ms in one). The autosave waits a few
    seconds at most for a frame in which the mod isn't doing anything else.
  - **Shared world.** Game data with its own structure (quests, currencies…) is compared one item per frame (before, all
    twelve every second in the same frame: ~2.3 ms, with 6 ms peaks).
  - **Mod settings.** They're written to disk in the background, and anything pending is finished when the game closes.
    Before, adding the game to "Recent" when joining cost 16 ms at once, and so did each option change.
  - **Guest saves.** Reading your character every 30 s is faster for the simple fields. The first time, it's compared
    with the usual reading (while the screen is black) and, if anything differs, the usual one keeps being used. The
    autosave is split over two frames (before, ~5 ms in one); bench and quit saves stay whole.
  - **The host saving guests.** Every 30 s per guest, from 5-6 to ~3 ms: the previous character is no longer read from
    disk to compare it (only if the new one arrives with less progress, for the rescue backup).
  - **Saving.** Save text is written to disk in the background, and guest copies that are no longer needed are deleted
    there too (before, ~60 ms when a partner came back).
- **The wheeled lamps in the Factory move the same for everyone.** Before, when a player hit one, it only rolled on
  their screen and stayed still for everyone else. Now it rolls on every screen from the same spot and at the same speed,
  stops at the same point (if one PC's physics leaves it slightly further, it slides smoothly there) and, if it falls
  off an edge, it breaks for everyone. It works the same whoever hits it.
- **Your saves don't change.** The save format is the same. A world saved with 0.61.0 opens the same way with 0.65.0:
  checked field by field, with the players in the same spot.
- Network protocol 35, like 0.64.0: everyone needs the same version.

## 0.64.0 (not released on its own, included in 0.67.0)

- **Skins of any size.** There's no 512 MB cap anymore: everyone receives the whole skin and keeps it on disk. To be
  drawn, its images have to be on the graphics card (compressed to BC7, like the game's), so each PC shows what fits in
  its own, body first (whatever doesn't fit looks like the normal Hornet there, and the log says so once).
- **Skins live on disk, not in memory.** Whoever wears a skin sends it straight from its files, and the host passes on
  each part from its cache: only the two parts on their way are in memory, never the whole skin. Joining again or
  putting a skin back on loads it from disk without sending it again.
- **No more memory-cleanup freezes from skins.** Parts and decoded images reuse the same buffers, so receiving or
  loading a skin (800 MB in the tests) no longer makes the game freeze to clean up memory.
- **No small hitch per image.** Each new skin image cost a 15-30 ms frame: most of it was searching the game's own sheet
  among all loaded sprite collections. Now that's taken when the sprite is drawn, and each image is created in one frame
  and filled in pieces over the next ones, without clearing it first: 3 ms at most.
- **No hitch when putting on your own skin.** Reading the skins folder, finding the HUD and preparing the sprites cost
  10-14 ms frames each; now the folder is read in the background, the HUD is looked up only under its camera, and the
  rest is spread over several frames (under 5 ms each).
- Network protocol 35: everyone needs 0.64.0.

## 0.63.0 (not released on its own, included in 0.67.0)

- **The whole skin reaches the others.** A skin up to 512 MB is now sent complete, in parts: `Knight` (most of Hornet)
  arrives first and is seen right away, and the rest is added as it comes. Each part is kept on every PC, so changing
  skins or joining again doesn't send it twice. Mods over 120 MB are no longer cut for the others.
- **The network goes as fast as your connection allows.** Big sends (skins, the world when joining, a burst when
  entering a room) used to go at a fixed 2 MB/s; now each connection measures its own delay and speeds up or slows down
  on its own, in both directions: up to about 7 MB/s on a good connection, and slower as soon as the delay starts to
  grow, so the game never lags because of a send. A 270 MB skin takes about 40 s on a local network (before, 80 MB took
  42 s). The game's messages always go first.
- **Faster acknowledgements.** The receiver confirms during big sends without waiting for its next frame, and a packet
  that arrives out of order is no longer discarded at high speed: fewer resends and fewer 200 ms waits.
- **No hitch when sending a skin.** The skin is sent without copying it on the main thread (each 64 MB copy was a 16 ms
  frame).
- **The host forgot its old skin.** When changing skins, the host kept the previous one in memory.
- **No hitches while receiving a skin.** Each 64 MB part caused two 100-150 ms freezes (the game's memory cleanup) on
  whoever received it: reading the images left about 600 MB of garbage per part. Now they are read without copies or
  temporary buffers, and a 270 MB skin arrives with one freeze at most. Images are also encoded faster.
- **Three or more players.** The host passes each part on to the others as soon as it arrives, body first; if someone
  joins later, it sends the parts from its cache in order, body first too.
- **The partners' panel no longer loses its masks** when you take off a skin with HUD sheets (or change it).
- **A cap per player.** No one can send more than a real skin (512 MB): what goes beyond is ignored and the host doesn't
  pass it on.
- Network protocol 34: everyone needs 0.63.0.

## 0.62.0 (not released on its own, included in 0.67.0)

- **Big skins.** A skin over 120 MB no longer fails to load: you see all of it (up to 384 MB) and your partners get
  what fits, `Knight` (most of Hornet) first. If a skin can't be read, the *Skin* button says so and the reason is in
  `SilksongCoop.log`.
- **The HUD gets the skin too.** The pack's `HUD Cln` sheets change your masks and silk. Only you see it: it isn't sent
  to the others.
- **Packs copied with their folders.** A skin with its sheets inside `plugins\Patchwork\Spritesheets` (or the pack's
  folder) now shows up in the list.

## 0.61.0 (2026-12-12)

- **The Citadel melodies, together.** In the Architect's cylinder puzzle, whoever steps on the plate no longer starts
  the choir alone: it waits for everyone and starts on every screen at once, and each player plays their own Needolin
  and learns the melody. The same when opening the lift with the three melodies: the statues sing for everyone in the
  room and the lift opens on every screen, without having to re-enter. The Conductor's and the Librarian's melodies (the
  cylinder belongs to each character) reach everyone as soon as someone learns them.
- **Updating from the game.** With a new version, *Multiplayer › Update* installs it without leaving the game: it
  fetches from GitHub only the files that changed, BepInEx's too if the new version ships a different one, checks the
  signature and every file before changing anything, and *Close the game* closes it so the new one opens right away. If
  it is cut off halfway, the game puts back what was there when it starts. If the new version is for a different
  Silksong version, it asks for the installer. The main menu tells you, in large text, when a new version is out and
  when the mod was just updated (with what's new). Whatever BepInEx files the update adds, "Uninstall" removes too.
- **"Unstuck" also closes conversations.** If a conversation, a yes/no question or a character's name stays on screen,
  or Hornet is left without control, "Unstuck" closes it all as the game does (the question, as a "No") and gives
  control back without moving her; if nothing was left open, it takes her to the last safe ground as before. A stuck
  conversation keeps the game from pausing: holding pause for 3 seconds does the same.
- **A yes/no question can no longer charge you on its own.** When a partner opens the same lock or pays for the same
  thing while you have the question open, it closes as a "No"; the game used to take your last answer and, if you had
  said "Yes" to something earlier, could charge you.
- **Falling in the water.** Whoever went down while swimming was stuck on the water's surface, with the game pulling
  them back again and again; now they lie on safe ground, as in salt, and swim normally again once revived.
- **Fewer hitches when entering a room.** Half a second after a room loaded, several coop features searched it at once
  (enemies, conversations, locks, scenes, grass, platforms, scenery), and with a partner in the room that was a 35-70 ms
  hitch. Now they take turns, one per frame, and the worst frame stays under 20 ms. The boss bar no longer searches the
  room when there's no boss (40 ms in every room).
- **The end of a revive is heard with the volume raised.** With "Revive volume" above 100 %, the sound of finishing a
  revive was cut off at once and only the game's own played.
- **A partner's death no longer darkens your screen.** With "Revive fallen players" off, when a partner died you also
  saw their death's fade to black, and "You need silk" showed over their body as if you could revive them. Now you see
  their body fall and keep playing, and they come back next to you. The partners' panel no longer says "down" for
  them either.

## 0.60.0 (not released on its own, included in 0.61.0)

- **The boatbug's fishing game is a competition.** Whoever accepts the game at the bay's dock invites the partners in
  the room (pause → Partners → "Travel too"). Everyone fishes in the same sea, with the same fish on every screen, and
  the same weather (rain, wind or calm), and each fish counts for whoever kills it. Everyone's points show at the top,
  and back at the dock, who won. The game waits for
  the invited players on their way; if someone is still at the dock without accepting, it waits 20 seconds and starts
  without them (they can still join halfway, with the time left). You can also play alone, as always. The reward and
  journal entries belong to each character, with their own points.
- **Your partner's name no longer disappears** while they use tools such as the Linecaster: the pose, lure and line
  already showed, but the name was hidden.
- **Fewer hitches in big rooms.** Three coop features scanned the whole room every 2 seconds, on the same frame; at the
  bay's dock that caused a small hitch every 2 seconds. Now they scan on entering and then rarely, each on a different
  frame.

## 0.59.0 (not released on its own, included in 0.61.0)

- **Sea of Sorrow.** The mod is now for the game's new version, 1.1.33339; with 1.0.30000 it turns itself off (update
  the game on Steam). The update changed how Hornet dies (it added death by salt), and without this fix nobody could go
  down or be revived.
- **Salt.** Whoever goes down from salt (salt water and salt waterfalls) lies on safe ground, out of the salt, so their
  partner can revive them without going in.
- **Travel together by submarine.** When a partner takes the submarine from the room you're in, you get the invitation
  to go too, as with the bell beast and the tube.
- The new seafarer crest, the Linecaster and its lures, the bay shop purchases, the island maps' markers and the tavern
  dice are each player's own, like the rest of their gear. The rest of the bay's progress is shared.
- On the separate island maps, partners' markers from the main map no longer show up in the wrong place, and inside the
  submarine your partner shows up where the game puts the submarine on the map.
- **Travel together on the boatman's boat.** When a partner pays for a boat trip from the room you're in (or accepts the
  ride back to the bay), you get the invitation to go too, for free and arriving by boat the same way.
- **The room's particles show up in the same place on every screen:** ambient bubbles, dust, spores and drips, and also
  the one-shot effects of the room and its enemies. Before, each PC made its own (the big bubbles in the bay's caves
  were in different places).
- **Kelp (Bay_Cave_11):** its salt blast now also shows on the PC that does not run it, in the same place and at the
  same time. The same goes for any boss that sets off a separate effect a moment later.
- **Blue Angel (Bay_Cave_10):** its lens chases, on every screen, the player the boss is targeting. Before, on each PC
  it went after that PC's own Hornet and grabbed everyone at once, even far apart.
- The tavern dice tell the rest of the room about each round, like the pilgrim's dice.
- A lever a partner pulls stays turned toward the side they hit it from (the update saves that side).
- **Giant gull:** its roar when it calls the small gulls now also shows on the PC that does not run it.
- Something falling into the tavern's water no longer splashes again on the other PC (that splash failed there with an
  error): each PC splashes with whatever falls into its own water.
- **Pirate assault on Bay_01:** the cannonballs that keep landing in the water around the dock now land in the same
  place and at the same moment on every screen (each PC picked its own at random).
- **Pirate captain:** walking up to him mid-fight no longer passes him to your PC as if you wanted to talk to him (his
  end-of-fight conversations are inside him, switched off), which cut his attack short.
- **End of the pirate assault:** when one player talks to the defeated captain, he also gets up and leaps away on the other
  screens, and the battle ends. Before, he stayed kneeling forever there and the room stayed in battle.
- **Final fight against the pirate captain:** his opening conversation waits for everyone, like other boss fights.
  Before, it started with a player still down at the submarine, and the sea that rises with the fight left them
  underwater with a dark screen. The conversation shows on the screen of whoever walked up, even if the other PC was
  running the captain, and the attack turn no longer takes him away mid-conversation (it used to show twice).
- **Everyone gets their own upgraded Seafarer crest.** Binding it after the final fight only counted for one player: the
  quest was marked done for everyone and the other player could no longer get it. Now it belongs to each character.
- **The captain's island is the same for both players.** Its state depends on the character: sunk for whoever already
  has the crest, stormy for whoever doesn't. Before, each player saw a different island in the same room: one fell into
  the sea where the other had ground, and after both went down each respawned somewhere else. While you are together,
  the island stays stormy until everyone has the crest.
- **Final fight against the captain:** it starts even when the captain is run by the PC that didn't have him when the
  room loaded, and the intro wall is removed on every screen (before, one player couldn't go right). The intro no longer
  starts a second time on the PC that isn't running the captain.
- An enemy that the PC running it doesn't have in its room (another room state) moves to a player who does; before, it
  was hidden on every screen.
- No more "Waiting for … for the scene" caused by Hornet's own animations.
- The panel no longer shows "resting at a bench" for a partner who is talking to someone or swimming: it now only shows
  when they are really sitting on a bench. A partner swimming near a bench is no longer held in place in the water.
- **Start of Sea of Sorrow:** binding at the chapel shrine waits until everyone is next to it, and the harpoons take
  everyone to the pirates at once. Before, only whoever bound went, and their partner stayed behind in the chapel.
- **Airships move the same on every screen** (Bay_Armada and the others): they follow the session clock. A partner
  standing on a deck stays on it instead of hopping around. Before, each PC moved its own ships, which stopped while off
  screen, so they drifted apart.
- **The rising sea on the captain's island is the same for everyone.** It starts once everyone has reached the strip
  where it begins (it used to start with a partner still in the submarine, who drowned). It rises at the same height on
  every screen, only speeds up when everyone is high up on the left, and if anyone drowns it goes back down for
  everyone, as in single player. If it reached the top before the fight while someone was still below, it goes back
  down so they can climb.

## 0.58.0 (not released on its own, included in 0.61.0)

- **Reviving from the water.** Swimming, the game does not let Hornet bind, so a downed partner who sank in a pond
  could only get up at a bench. Holding bind while swimming next to them now revives them, with the same time and silk
  as the bind.
- No more hitches when a partner appears: the first time, drawing their name took between 70 and 400 ms. The letters
  are now prepared while the room loads.
- Fewer hitches in fights with waves: what the enemies of another PC create is looked up in the game's pools, and a few
  lookups that took 20 to 100 ms the first time in a room are now immediate.
- On screens wider than 16:9 (21:9, 32:9), the partners' health, notices and the rest of the mod's HUD stay inside the
  same 16:9 area as the game's HUD, instead of at the far edges. Also checked at 4:3, 16:10, 720p and 1080p.
- Tested with three players: revive, travel invitations, guest characters saved apart, and a boss fight with the
  enemies passing between the three PCs.
- **macOS and Linux packages.** `SilksongCoop-<version>-macOS.zip` and `-Linux.zip` carry the official BepInEx release
  for each system and an installer (`Install SilksongCoop.command` on macOS, `install.sh` on Linux and Steam Deck) that
  finds the game, checks the package, installs the mod next to the game and tells you the Steam launch option
  (`./run_bepinex.sh %command%`); `--uninstall` removes it. On macOS and Linux the mod turns on when the game says it
  is version 1.0.30000, because their game files are not the Windows ones. Nobody has tried them on a real Mac or
  Linux PC yet. With Proton, the Windows package and the launch option `WINEDLLOVERRIDES="winhttp=n,b" %command%`.
- The log also removes the home folder from macOS and Linux paths.

- **Coming back into a fight shows the boss's real health.** When you entered a room with a fight already going on, the
  enemies' health and the state of multi-part bosses arrived before the game had finished loading the room and were
  lost: up to 10 s with a "healed" boss and a full bar. They are now sent again once loading is done.
- Bosses that repeat the same move twice in a row now repeat it on everyone's screen too.
- What a boss creates (bells, threads…) keeps being moved by the PC that created it until it ends, even when the boss
  changes turns or the player moving it leaves: no more bells rising forever or bells only one player can see.
- When you enter a room with someone already in it, enemies wait to know who moves them before starting (2 s at most):
  they no longer move on their own for a moment, and what you kill there is no longer lost. If the answer arrives
  later, the enemies are handed to whoever moves them then.
- The backup made when a friend arrives with less progress no longer freezes the host: it runs in the background.
- If the session drops before you receive a group quest reward, it is no longer lost: the host gives it to you when you
  come back.
- If two players bind on the same downed player at once, the second one also gets back the silk spent. And bind no
  longer targets a downed player someone else is already reviving.
- Subtitles of two partners talking at the same time no longer erase each other.
- **The flea caravan leaves on every screen.** When it was sent off, it only disappeared on the PC of whoever talked to
  its leader; everyone else kept seeing it, bench included. It now leaves for everyone in the room too, with the same
  fade, and if whoever talked travelled with it, the others can go too from the pause menu ("Travel too").
- **Duels with Pinstress and Garmond work on every PC.** After a cancelled fight, whoever walked up to Pinstress could
  not talk to her if another PC was running her, and trying got them stuck on the offer. Now whoever stands next to her
  can always talk to her. When she lost, she disappeared on the other PCs; now everyone sees her beaten and sitting, and
  each player talks to her to collect their own reward. While a partner collects theirs, she stays in the room for the
  others, and if a partner talks to her she wakes up on your screen too.
- **Joining right during a save.** Whoever joined the world at the same moment as the autosave could get stuck on the
  title screen, neither joining nor leaving, and the world file could be saved damaged. That no longer happens, and if
  the world arrives damaged you get a message instead of waiting forever.
- **Clashing your needle with the attack of an enemy run by another PC** now triggers the same clash reactions there as
  in the game, not just the parry.
- **Joining while the host is in a memory.** Whoever joined saw "The game is under way: joining..." with no idea why
  nothing happened. Now they see they are waiting for the host's world and that it will arrive when the host leaves the
  memory, and the host gets a notice saying who is waiting (right away and every minute). "I'm ready", which did
  nothing there, is no longer offered.
- In the other languages, the texts for reviving a downed player use the game's own name for bind ("Enlazar",
  "Binden", "Tisser"…).
- Another player breaking scenery, chests or rosary deposits no longer makes your controller vibrate.
- More anti-cheat checks: the host rejects reviving someone from far away, breaking cocoons from another room, opening
  locks from another room or that are already open, and rewards for quests that are not finished.
- Internal fixes: partners' sounds are cleaned up when leaving the session, the copies that draw a partner are no
  longer mistaken for the real Hornet, and looking up what enemies create no longer stutters mid-fight.

## 0.56.0 (not released on its own, included in 0.61.0)

- **No more stutter every 2 seconds.** Four co-op features looked for objects across the whole room at the same moment
  every 2 s (20–30 ms in a single frame, a dropped frame at 60 fps). The game itself now tells the mod when those
  objects appear, so nothing is searched.
- The host no longer freezes for 60–90 ms each time someone joins: the world for the newcomer is prepared in the
  background, like the game's own saves. If that fails, it's prepared the old way so the newcomer still gets in.
- Memory orbs collected in Clover_18 and Clover_19 are now shared: before, what a guest collected there never reached
  the world and was lost on rejoining. If two players collect different orbs at once, both count. (Protocol 30: everyone
  needs this version.)
- The weavers' song gates no longer open and close over and over on the screen of whoever is far away while a partner
  plays the Needolin next to them: they stay open while anyone is still near and close once everyone has left.
- The log no longer says a player "died" when they just sat on a bench (resting also brings back what returns on death,
  as in the game).
- The log's once-a-minute network line also says how many packets were lost on the way in and how many messages had to
  be resent, so a report of lag shows whether the connection was dropping packets.

## 0.55.0 (not released on its own, included in 0.61.0)

- Cancelling the reconnection with the controller's or keyboard's "back" no longer also opens "Quit Game?", and the
  title screen has a selected button again so the controller keeps working.
- Fixed-width buttons really shrink long text now: in German, the label of a world saved with a newer mod version ran
  over "Backups".
- Partner subtitles sit lower and no longer cover the Hornets.
- The "mod turned off" notice uses the game's body font.
- In German, the second line of the Discord button no longer runs over the logo.
- The guest's Steam presence no longer shows "0/4" before entering the world.
- The log says "del host" instead of "de el host", and the startup patch check is up to date.

## 0.54.0 (not released on its own, included in 0.61.0)

- **The first time you pause in a co-op game, a notice says the game doesn't stop**: your Hornet stays in the world. The
  guest's Multiplayer panel also says it at the bottom. If the host turned on "Pause stops the game", neither appears.
- **If the mod turned itself off** because the game version isn't checked yet, the title screen now says so.
- **Repeated names get a number:** if two players are called "Hornet", the one who joins later is "Hornet 2".
- The mod's notices and subtitles stay inside the game image in windows that aren't 16:9, and the informative ones wait
  while the map, the inventory or a cutscene hides the HUD. A notice and a partner's subtitle no longer overlap.
- The session summary always shows when you leave, after the disconnection notice, even with notices turned off.
- The waiting room says the game started only once the world has really loaded.
- Fixed-width buttons shrink their text instead of spilling out (German, Russian, French).
- Steam's rich presence shows the game's real player limit.
- Names in Chinese, Japanese or Korean close to the maximum length no longer break joining.
- The installer no longer says to open the game from Steam, and warns if another co-op mod (SSMP, SilklessCoop) is
  installed. The README and the installer guides no longer suggest forwarding ports: over the internet, use Steam or a
  virtual LAN program. The README explains the update check and how to turn it off, adds "lag" and "other co-op mods" to
  the troubleshooting table, and writes the DLC date unambiguously. The issue template asks for the clean log copy.

## 0.53.0 (not released on its own, included in 0.61.0)

- **Automatic reconnection:** if a guest loses the connection to the host because of a network cut, the game goes back
  to the title and tries to join again on its own, up to 12 times, with a notice ("Reconnecting to the host (attempt N
  of 12)... Esc to cancel"). You come back with your character, in the host's world. Esc, or opening the Multiplayer
  menu, cancels it. It never retries when the game was closed on purpose, after a kick or with a wrong code or version.
- When someone comes back before their old connection timed out, the host lets go of the old one right away: they're no
  longer seen twice for half a minute.
- Through Steam, a guest who joined from the host's lobby can also reconnect even if they aren't friends with the host.
- Network protocol 29 (everyone needs the same version).

## 0.52.0 (not released on its own, included in 0.61.0)

- **The Steam friends list no longer gives away anything about the game code:** players in the same game are grouped
  with a random id the host makes up, unrelated to the code.
- **Kicking someone now holds even if they change their name:** the host also remembers where they connected from,
  for that session.
- **Safer large transfers** (worlds, characters, skins): each kind has its own size limit, repeated pieces are ignored
  and a transfer only finishes when every piece has arrived.
- **Skins from other players** only go through the mod's own image reader, which checks everything; there's a memory
  limit for all the skins in a game, and a broken package can't make your PC reserve a lot of memory. If one of your
  skin's images is in a format your friends can't see (16 bits, interlaced or grayscale), the log says so: save it as an
  8-bit PNG.
- A partner position that arrives broken is ignored instead of sending their Hornet out of the room.
- The host saves a guest's character at most every 3 seconds; one that arrives sooner is saved right after, never lost.
- Room changes from each player are checked and limited, and empty rooms no longer pile up on the host.
- Errors in a message the host sends to itself no longer break the game method that sent it.
- The log now shows the network protocol in its header, notes unknown messages once, hides the game code also when it's
  written without a dash, and no longer hides BepInEx's and HarmonyX's versions as if they were IP addresses.
- Network protocol 29 (everyone needs the same version).

## 0.51.0 (not released on its own, included in 0.61.0)

- **"Undo the last restore"** in a world's backups: puts the world back as it was right before the last restore.
- **"Characters"** in a world's backups, for when someone reinstalled the game and got a new character:
  - **"It's mine"**: the host takes that character, and the one they had goes to the list;
  - **"For the next one who joins without a character"**: the next friend who joins without a character of their own
    (or with an almost new one) gets it.
- **Safer restores:**
  - if the "before restoring" backup can't be made, nothing is restored and the menu says so;
  - the backup being restored is never deleted to make room;
  - if a restore fails halfway, the world goes back to how it was.
- **Your progress as a guest is no longer lost when the host's game closes:** if your character can't reach the host,
  it's kept on your PC and goes to them the next time you join their world.
- **A notice when the host's PC can't save the world to disk** (full disk, no permissions), instead of only a line in
  the log.
- **Closing the game in the middle of a fight, a fade or a memory** keeps the last good save instead of saving the
  world halfway. Closing twice in a row saves only once.
- Worlds and characters now carry a format version: a world saved by a newer version of the mod is shown as such and
  isn't opened, instead of being read wrong.
- Long lines in the "Host a game" menu no longer get cut off.
- All texts translated into the game's languages.
- Network protocol 28 (everyone needs the same version).

## 0.50.0 (not released on its own, included in 0.61.0)

- **Fixed: hits that did nothing** when an enemy passed from one player to the other right as someone struck it. The
  hit now counts.
- **"Go to them" takes you next to your partner**, where they're standing, not to the last safe spot of the room. It
  says no if your partner is down or changing rooms, and you can't ask again while waiting for the answer.
- **Fixed: a double rosary gift** when pressing "Give rosaries" twice quickly. You now wait for the first one to
  arrive.
- **Fixed: joining a boss fight that had already started** (like the Widow's bells): the attacks that the room runs
  now match from the moment you come in.
- **Rings that rise along a rail, with two players hanging:** the ring no longer drops when one lets go while the
  other is still hanging, and it does drop if someone leaves the room hanging from it.
- **Lifts:**
  - if two players call the same lift to different floors at once, it goes where the first player in the room sent
    it, on both screens;
  - when you come into a room, the lift is where the first player in the room has it;
  - riding a lift, it no longer jumps when your partner's position for it arrives.
- **Mine lifts** (the platforms of the lava docks and the like): a partner who is down or has left no longer keeps
  the lift from coming to you.
- **Your partner stops where they stop:** their character no longer slides a little past the spot where they halted.

## 0.49.0 (not released on its own, included in 0.61.0)

- **Fixed: spine floaters showed different spines on each screen** when entering a room (for example six on one and
  four on the other) until their first volley. Now both screens show the same ones from the start.
- **Fixed: extra spines on a spine floater** when whoever was moving it left the room in the middle of a volley. The
  volley now goes on as it would have, and the floater restocks the usual number.
- **Fixed: hidden enemies that didn't come out when your partner walked by.** Those that wait buried or asleep for you
  to come close (like the pilgrim that jumps out of the ground near the spine floaters) only came out for whoever was
  controlling them; if the other player walked by, they stayed hidden. Now they come out for either of you.

## 0.48.0 (not released on its own, included in 0.61.0)

- **Rewards for quests handed in without you.** If the group finishes a quest while you're offline, you get its reward
  when you rejoin.
- **Fixed: the locked Bellhart lift** (the one opened by the pressure plate) stayed locked on your partner's screen. It
  now opens for everyone, including whoever comes in later.
- **Backups you can restore from the menu.** In "Host a game" every world has "Backups": the list shows the date, the
  play time and who was there, and each backup shows how every character was doing (masks, silk, needle, abilities,
  tools, rosaries). You can roll back the whole world or just one character to that backup; what was there before is
  kept in another backup, in case you change your mind. The last ones of each session and one per day are kept.
- **Rescue backup:** if a character reaches the host with less progress than the one it had saved (fewer masks,
  abilities, tools…), the old one is kept aside, a notice shows up and you can get it back from "Backups".
- **Quitting the game as host saves the world** also when you play alone.
- **Less stutter:**
  - when a friend joins, the host no longer freezes for almost a second while preparing their world;
  - loading the world no longer stalls for more than 1 s;
  - dark rooms with a partner no longer freeze for up to 3 s the first time;
  - the mod no longer keeps searching for things that aren't in the room;
  - the shared lava moves smoothly.
- **Fixed:** if a world value with many entries (like quests) ended up different on a guest, it no longer stayed that
  way until rejoining: the host sends the whole value.
- **Fixed:** in the "Host a game" world list, a long world name overlapped the "Backups" button.
- The log says how much of each hitch comes from the mod and which part of the mod is slow, to find lag on each PC.
- Network protocol 27 (everyone needs the same version).

## 0.47.0 (not released on its own, included in 0.61.0)

- **The Seamstress quest (the cape) is now per player.** Before, if a partner handed it in, it showed as completed for
  you, the Seamstress no longer asked for it and you never got the cape. Now each player accepts it, gathers their own
  cores and hands it in to get their cape. If someone already handed it in on your save and you don't have the cape, it
  shows as accepted again: bring the cores to the Seamstress. Every other quest is still shared by the group.
- **Fixed: rewards only the player who handed in the quest got.** Some rewards come from the character you hand the
  quest to, not from the quest itself: the Pinsmith's first needle upgrade, the Druid's tool, the Song Knight's tool,
  Sherma's spool piece and the Bellhart house key. Everyone gets them now. If a partner trades the Druid's tool for the
  upgraded one, you get it too.
- **Fixed: quests changed by the host didn't reach the guest until they rejoined.** The same happened with other world
  data of that kind (rumours, delivered mementos). They now arrive right away.
- Network protocol 26 (everyone needs the same version).

## 0.46.0 (not released on its own, included in 0.61.0)

- **Fixed: some hits did no damage, and enemies didn't hurt a partner when walked through.** When an enemy hides,
  evades or comes out of the ground, the game moves it to another physics layer; on a partner's screen it stayed on the
  old one, so attacks and contact went through it (Lace, skull bugs). Each enemy's layer now travels with it.
- **Fixed: spine floaters only fired for the player they were chasing.** On the other screens their spines didn't
  appear or didn't shoot. They now appear, fire and stick in the same place on every screen, and a spine broken by one
  player also breaks for the others (only the one who broke it gets the quest piece).
- **Fixed: Bellway station bell.** When a partner paid for the station, it stayed silent on your screen: now the map
  rises, the floor opens and the Bell Beast can be called there too.
- **Fixed: the platform lifts of the lava docks** (and the other lifts of the same kind) moved on their own toward each
  player. A ride now happens on every screen, and the lift no longer runs off to fetch one player while the other is
  on it or waiting next to it on its floor.
- **Fixed: stutters when entering a room with breakable scenery.** Finding the room's scenery took up to 90 ms in a
  single frame; it is now spread over several frames.
- Network protocol 25 (everyone needs the same version).

## 0.45.0 (not released on its own, included in 0.61.0)

- **Enemies switch to the nearest player sooner.** An enemy now changes target after 1.5 s with someone clearly
  closer (it was 5 s), and for enemies that walk on the ground, height counts double: a player up on a platform no
  longer keeps their attention while their partner is next to them. Bosses keep their own turns.

## 0.44.1 (not released on its own, included in 0.61.0)

- **Fixed: the host stuttered every 30 seconds.** Turning the whole world into text for saving took 50-70 ms on the
  game thread (more on a slow PC) each time a guest's character arrived. It is now done in the background, as the game
  does with its own saves: measured: 4-11 ms in the game and no stutters over 40 ms in a whole minute.
- The log says whether each stutter came with a memory cleanup or a save.
- Same network protocol as 0.44.0 (24): 0.44.0 and 0.44.1 can play together.

## 0.44.0 (not released on its own, included in 0.61.0)

- **Fixed: enemies that hide did no damage to a partner.** Skull bugs (and any enemy whose damage turns off while it
  hides or burrows and back on when it comes out) only hurt the player whose PC moves them: on the other screens they
  kept their "hidden" damage of 0. Each enemy's damage now travels with it.
- **Fixed: thrown projectiles without gravity on the other screens.** The moss spitter pilgrim's grass ball (and other
  shots that get their gravity in the same moment they are thrown) flew straight up on a partner's screen and never hit
  them.
- **Fixed: stutters every 30 seconds.** Saving the world and each guest's character (every 30 s) wrote to disk on the
  game thread, a stutter of up to a tenth of a second or more on a slow disk. Disk writes now happen in the background
  (the game still waits for them when closing).
- **Fixed: flood of messages when someone is down.** While a player was down, a room zone that turns an enemy around
  (the spikes in Bone Bottom) counted as a scene and was sent to the room 50 times a second.
- The log marks each stutter of more than 40 ms with its time, and each save says how long it took.
- Network protocol 24 (everyone needs the same version).

## 0.43.0 (not released on its own, included in 0.61.0)

- **New: waiting room.** From the title menu the host opens a game: choosing a world no longer loads it right away, it
  opens a room where the host sees the code, changes the game options (the same groups as in the pause menu, saved in
  that world) and sees who has joined, who is ready and each player's ping. Friends join with the code (or through Steam) and press *I'm
  ready*. When the host presses *Start* (if someone isn't ready, it warns once and starts on the second press),
  everyone loads the game and appears beside the host. *Back* closes the room for the host and takes a guest out of it.
- **New: join later.** With the game under way you can keep joining with the same code, and the room shows that it has
  started: whoever arrives late, whoever dropped or whoever closed the game gets in and the mod takes them to the host's
  room and spot as soon as they can play (after the prologue, if their character is new). The host's *Go to a partner*
  setting doesn't affect this arrival. Nobody has to stop or go back to the title.
- Network protocol 23 (everyone needs the same version): messages 127 and 128 for the room.

## 0.42.0 (not released on its own, included in 0.61.0)

- **Fixed: after talking to Shakra, your partner couldn't move.** Her encounter no longer repeats on the other PC, since
  only whoever talks to her gets the conversation. Also, if a scene another player started ends on your PC without
  giving you control back, you get it back after a few seconds.
- **Fixed: after the prologue scene where Hornet walks weakened, your partner couldn't hit or be hit** and had the
  camera stuck very low. That scene no longer repeats on the other PC: it belongs only to whoever is playing the
  prologue. The same goes for every area where Hornet keeps fainting: they no longer wait for your partner or pull them
  there.
- **Fixed: when you were down in a dark area you couldn't see your partner** until they reached a lit part. While you
  watch them, the darkness is the one of the area they are in. The light around each partner also shows up in dark
  areas of a lit room, not only in dark rooms.
- **Fixed: after handing your world to a friend so they could host it, the previous host started from scratch** with
  the opening cinematic, and the friend played with their character. Each world remembers who hosts it: if someone else
  opens it, everyone keeps their own character. In a world where this already happened, the previous host gets their
  character back when joining.
- **Fixed: if you were knocked down while getting up, you stayed standing and couldn't move.** Also, the invulnerability
  after getting up lasts at least as long as the animation.
- **Scenes where you earn an ability are individual**: the Weaver shrines (such as the Silkspear one), the crest shrines
  and the Cradle spell no longer pull your partner to the shrine or take away their control.
- **Fixed: the bells the Bell Beast launches showed up halfway through their path** on the PC that isn't running
  the boss. What bosses throw (bells, rocks, spears…) is visible along the whole way.
- **Fixed: if you broke the host's cocoon more than once, they didn't get it back** and it stayed there to be broken
  again. It only worked the first time each session.
- **Fixed: the dust warning of the Bell Beast's falling bells showed up where they didn't fall** on the PC that isn't
  running the boss.
- **Fixed: with the pause menu open, Hornet kept sliding** if she was running (in coop, pausing doesn't stop the game).
  Now she stops in place.
- **Fixed: traps, falling or crumbling platforms and breaking bridges only moved on the PC of whoever triggered
  them.** Now they animate on every PC at the same time.
- **Fixed: after breaking the threads of a bell shrine, they were still there on the other PC.**
- **Fixed: benches you pay for each time you sit only flipped over on the PC of whoever paid**, and on the other one
  their partner sat in mid-air. Now they flip on every PC, you see your partner sitting, and they turn back into a toll
  machine at the same time. While one is open, another player can sit on it too. Bell benches you buy once already
  opened for everyone.
- **Fixed: after paying for a travel tube, it stayed closed on your partner's PC** and they could pay for it again. Now
  it opens with its animation on every PC.
- **Fixed: if two players had the "pay?" prompt of a bench or tube, or the "use key?" prompt of a lock, open at the same
  time, the second one paid again for something already open.** Now, when one pays, the other's prompt closes without
  charging them, they get control back and see it open.
- **With a shop open, you can no longer pay for a world item a partner just bought** (like Bellhart furniture): you get
  the notice "A partner already bought it".
- **Fixed: a bridge your partner broke vanished at once on your PC** instead of collapsing.
- **Fixed: when your partner broke the silk vines covering the Bell Beast, they were still there on your PC** even
  though the fight started. Now they break on both and the fight starts with its title on both.
- **Fixed: trap wires (the ones that set off a trap when touched or cut) only went off on the PC of whoever touched
  them.** Now they go off on every PC in the room.
- **Levers your partner hits also move on your screen**, and the door, gate or shortcut they open opens with its
  animation instead of appearing already open. If they hit it while you are not in the room, you find it open when you
  get there.
- **Less waiting for your partner**: boss fights, story scenes and memories are still shared, but wake-ups of single
  enemies or characters (fleas, scholars, lanterns…), mask shards, crest upgrades, conversations with a character and
  the Sprintmaster race are individual: they no longer pull your partner there or take away their control.
- **Your controller only vibrates with your own hits**, not your partner's.
- **Your partner's conversation subtitles don't show while you are talking to someone**, including between two
  back-to-back conversations with the same NPC.
- **The log writes down the ping, fps and hitches over 100 ms every minute**, with the room they happen in, so the
  source of lag can be found if it shows up again. It also notes the longest wait for data from a partner, and every
  connection notice shown on screen (high ping, unstable connection, no connection) with how long it lasted. Room loads
  no longer count as hitches.
- The log no longer reports freezes that never happened: frame times are now measured with a real clock, because the
  game's own clock can stand still for a few seconds while the PC is busy (for example, while a skin is being prepared)
  and then catch up all at once.
- "Boss health" now goes up to **4×**.
- "Silk to revive" defaults to **6** (it was 9).

## 0.41.0 (not released on its own, included in 0.61.0)

- **Installer: leftovers of an old BepInEx** (`winhttp.dll`, `doorstop_config.ini` and `.doorstop_version` without the
  `BepInEx` folder) no longer stop the install: the installer replaces them with its own BepInEx. Before, it said there
  was "another mod loader" and you had to delete them by hand.
- When the installer finds another mod loader, it now says what it found: MelonLoader, BepInEx 6 or the exact files.

## 0.40.0 (not released on its own, included in 0.61.0)

- **Fixed: rings that open a gate when you hang from them** now slide down on every screen. Before, on your partner's
  screen the ring just appeared at the bottom with the gate already open; now it slides down at the same time, the
  camera shakes and the gate opens with its animation.
- **Fixed: the elevator ring** now rises and lowers on every screen when someone hangs from it. Before, on your
  partner's screen the ring stayed down while Hornet rose on her own.
- **Fixed: rings that ride up a rail** when you hang from them now rise and lower on every screen.
- **Fixed: waterwheels with rings** (and other moving parts that spin or slide back and forth and that you can touch)
  are now at the same point on every screen. Before, each one turned at its own pace and your partner hung from a ring
  that was somewhere else on your screen.

## 0.39.0 (not released on its own, included in 0.61.0)

- **Windows installer** (`SilksongCoop Setup.exe`): finds the game folder, adds BepInEx if it's missing, installs or
  updates the mod and uninstalls it leaving the game as it was. The package includes the official, unmodified BepInEx,
  its licenses and the SHA-256 of every file.
- New README in both languages: installing, how to play, game settings, common problems and testing status.

## 0.38.0 (not released on its own, included in 0.61.0)

- **Fixed: the machine of a lock opened by a partner** (the District lift with its key) stayed raised and lit on your
  screen. It now sinks with its animation, as on the opener's screen.
- **Fixed: the pause menu didn't change language** when changed mid-game. It now rebuilds in the new one.
- **Fixed: calling an NPC from the scenery** (hitting Shakra's pole) didn't work if another player moved her. It now
  reaches whoever moves her.
- **Fixed: a guest couldn't talk to an NPC that offers a fight** (Shakra) if another player moved her, nor accept her
  duel. Whoever walks up to her now takes her and can talk, and the attack turn doesn't take her away mid-conversation.
- **Fixed: Shakra kept coming and going** when a partner stood next to her, and could hit them before offering the duel.
  She now arrives and waits.
- **Bosses that punish healing** (the Coral warrior, the Trapper) also react when a partner heals, not only your Hornet.
- The boss bar of an NPC that offers a fight (Shakra, Garmond) appears when the fight starts, not as soon as she arrives,
  and with her journal name.

## 0.37.0 (not released on its own, included in 0.61.0)

- **Fixed: a downed player could fall forever through the floor** if something moved them while lying down (a boss's
  roar). They now stay where they fell.
- **Fixed: the relic dealer stayed hidden** on your screen while a partner talked to him. He now stands up.
- **Fixed: grass cut by a partner sounded twice** on your screen. It now sounds once, like your own.
- **Fixed: a bell bench opened by a partner** stayed lowered on your screen (though usable). It now rises with its
  animation for everyone.
- **Rosaries from a cache emptied in one blow** (an explosion) land in the same places on every screen.
- **The mod speaks every language the game does**: besides Spanish and English, French, German, Italian, Brazilian
  Portuguese, Russian, Japanese, Korean and Chinese (Simplified and Traditional). It follows the game's language.

## 0.36.0 (not released on its own, included in 0.61.0)

- **Silk stealing only hits whoever is being drained.** If a Song Handmaiden switches to another player halfway through,
  the first one's spool stops draining (before, it stayed in "draining" mode) and the new one's starts.
- **The rising lava in the Abyss is the same for everyone**, at the same height, and waits at each wall until the whole
  group is past it.
- **Hunter traps work for everyone**: stepping on a plate fires the sickle or drops the cage on every screen, and the cage
  breaks for everyone when your partner frees you. Fixed: the cage stayed frozen "waiting for your partner".
- **Mask shards and spool fragments are personal**: each player picks up their own, and it is remembered for that
  character.
- Silk plants and other things that come back when you die now come back for the whole group.
- **Quest rewards for everyone**: when one player turns in a quest, each player gets the reward.
- **What dies far away is collected on arrival**: if a partner kills an enemy in a room you're not in, its loot waits for
  you there and drops where it died when you walk in. It's saved with the world, even if the game is closed.
- **A heavy hit on a rosary rock** breaks it for everyone, with the rosaries in the same places (before, nothing happened
  on the partner's screen). What other breakables drop also lands the same on every screen.
- **Crank platforms** (the spiked ones in the Cradle and in the memories) rise and fall the same on every screen when
  someone hits the crank.
- **Fights offered by an NPC** (Pinstress, Shakra, Garmond) are for the whole group: whoever falls in the fight
  respawns next to it without losing rosaries or leaving a cocoon, like whoever accepted it (before, the others went back to their bench).
- **Spike pendulums and steam vents move in step** on every screen, even if you arrive later.
- Boss darkness, Lace's corpse and the Grey Warrior's sword, and room machines (like the silk ration machine) now look the
  same on every screen.
- **Fixed: enemies already killed came back to life**, standing still, for a player who entered the room later.
- **Fixed: some world data could differ for a guest** from the moment they joined. The host now corrects it on its own.

## 0.35.0 (not released on its own, included in 0.61.0)

- **Harpoon rings on chains swing on every screen** when someone hangs from them.
- **Vine and twig walls are cut on every screen**, hit by hit, with their animation and particles (before, they just
  vanished on your partner's screen). The same for rosary rocks and thick silk walls.
- **Fixed: an enemy that switched to chasing another player** could fly off with no gravity until it was lost, or keep
  walking next to them without attacking. It now carries on as before the switch and sees its new target.
- **Fixed: a guest could end up with no masks or silk on screen** after joining an act 3 world and leaving their awakening
  with the group. The HUD now comes back on its own.

## 0.34.0 (not released on its own, included in 0.61.0)

- **Fixed: when a flea minigame round ended**, whoever finished first stayed frozen until the other entered their area.
  Each player now finishes their own round.
- **You see your partner waking up from the ritual** (and in other scenes with their own animation), the same as on
  their screen.
- **The Bell Eater's boss bar** shows its name on both parts of its body.

## 0.33.0 (not released on its own, included in 0.61.0)

- **Fixed: the Clover Dancers** could lose their charges on the PC running the fight.
- **Fixed: the Bell Beast's bells** looked different on each screen.

## 0.32.0 (not released on its own, included in 0.61.0)

- **Conversations say who you are talking to.** The subtitle your partners see only said "Hornet's conversation"; it now
  names the character too, in each player's language: "Widow (with Hornet)" and "Hornet (with Widow)".
- **Fixed: the Widow on your partner's PC.** The bells that throw balls appeared in a different place on each screen and
  the balls bounced differently; they now appear in the same place and move the same on every screen. The floor bells
  didn't come out on the PC that doesn't control the boss; they now come out on every PC, whoever steps on them.
- **Fixed: the Widow's "Speak" prompt stayed up mid-fight** on the PC of whoever didn't talk to her; talking to her again
  opened the conversation while the boss was attacking.
- **Fixed: attacks that came out differently on each screen** for more bosses: the Bell Beast's and the centipede's
  bells, the Skull King's and the Fourth Chorus's rocks, Voltvyrm's lightning, the Conductor's spears and corpses, the
  Trapper's spikes, the Clover Dancers' sickles and charges, and the Foremen's lava. The PC that controls the boss now
  decides them and they look the same on every screen.
- **Fixed: Voltvyrm froze during its introduction** if the players weren't together when it started.
- **Fixed: your partner disappeared in some scenes**, like playing dice with Lumble: you now see them kneeling and
  playing, the same as on their screen.
- The host sees a notice when someone tries to join with a different mod version.

## 0.31.0 (not released on its own, included in 0.61.0)

- **Fixed: "Waiting for X for the fight" at the pin gallery.** The gallery's bug was taken for a boss and her greeting
  waited for everyone. NPCs no longer count as bosses.
- The Grand Forum battle starts at the same time on both, Garmond joins on both and his damage
  counts once; at the pin gallery each player plays their own round at the same time (a competition), without dragging
  the other.
## 0.30.0 (not released on its own, included in 0.61.0)

- **The bone carriage (manual lift) is shared:** when someone moves it, it moves the same way on everyone's screen and
  carries whoever rides it; whoever enters the room finds it where it is.
- **The Understore lift, together:** it waits until everyone is inside, and hits on its lever count for everyone.
  Before, whoever entered first went down alone and the partner was left above.
- **The repair automatons' alert (Cog_07) is the same for everyone:** if one player alerts them, the repair fails for
  everyone, like in single player.
## 0.29.0 (not released on its own, included in 0.61.0)

- **Steam (optional):** if you play with Steam, the host opens a lobby and your friends see it in Multiplayer › Join ›
  **Steam friends** (or join from Steam); in the pause menu, **Invite via Steam**. On the Host page you choose who can
  join through Steam: friends, invited only or nobody. Without Steam (or on GOG) everything still works by address and
  code.
- **Recent games:** on the Join page, rejoin with one click the last games you joined by address.
- **Match the host's level, sitting at a bench:** in Pause › Multiplayer › Partners, a guest can bring their
  character up to the host's (masks, silk, needle, abilities, crests and tools); a summary is shown first to confirm.
  **Undo** puts it back. The host can disallow it. Replaces the "New character: at the host's level" option on the join
  page: a new character starts from scratch.
- **Hornet tone:** normal, lighter, much lighter, darker or much darker, and the others see it too.
- **Check for updates** on start (can be turned off), **Open worlds folder**, **Paste address and code** (to join with
  what the host sent you) and **Show my IP** for the host.
- **The boss bar shows the name the game uses**, in your language ("Lost Lace").
- **New game settings** (chosen by the host, in six groups):
  - *Health and difficulty:* **Damage taken** (0.5× to 2×) and **More health only with a partner in the room**.
  - *Falling and reviving:* **Silk to revive** (3, 6 or 9) and **Time to revive** (like the bind, 2, 3 or 5 s).
  - *Screen* (new group): names, partner health, arrows to partners, notices, **boss bar** and **enemy bars** (new,
    in the game's style).
  - *Map:* **Shared map** (what one player explores shows on everyone's map, or each keeps their own).
  - *Travel* (new group): go to a partner, **Travel together** (bell and tubes) and respawn with the host.
- **Always on:** stunning enemies like in solo and scenes and bosses waiting for everyone can no longer be turned off.
## 0.28.0 (not released on its own, included in 0.61.0)

- **Fixed: Esc in the pause menu's Multiplayer panel closed everything** and went back to the game. It now goes back
  one page, like "Back", and from the main page returns to the pause menu.
- **Shared lifts:** when someone uses a lift, it moves the same way on the screens of everyone in the room and carries
  whoever is inside. Before, each player saw their own: whoever rode down did so only on their screen and the other
  player saw them floating in the shaft. Whoever enters the room finds it at the stop it is at.
- **The hunter's journal and hunting wishes count for everyone:** an enemy's death counts in the journal of every
  player in the room, whoever lands the blow. Before, it only counted if the last hit was yours and your PC controlled
  the enemy.
## 0.27.0 (not released on its own, included in 0.61.0)

- **Joining the Lost Lace fight late:** whoever comes back into the room (after dying, or arriving later) while the
  others are already fighting doesn't see Lace's intro again: they drop in through the door, get their HUD and control
  back and join the fight in progress. Before, one screen showed the intro while the other player was already fighting,
  and that intro took the boss away from whoever was controlling it.
- **Fixed: Lost Lace's bubbles left a player invisible** and unable to move. When the bubble attack caught a player
  whose Lace was controlled by another PC, nothing released them. They now get out of the bubble like in single
  player.
- **Fixed: Lace's hits on one player dragged and hurt the other.** When Lace caught a player with her slashes, on the
  other player's PC she lunged at that player, dragged them and left them without control even though she never
  touched them (sometimes until they went down).
- **Fixed: a boss stood still when whoever controlled it left the room** (by dying or leaving mid-fight). It now keeps
  fighting the players who stay.
- **Fixed: Lace's diagonal whip didn't show on the other player's screen,** and some effects of her attacks (the
  warning, the lights) were missing. Bosses with many pieces now send first the ones their own attack turns on.
- **Bosses attack in turns:** with two or more players nearby, the boss switches target every 12 seconds, at a moment
  when it isn't attacking. Before, if players stayed together it could keep attacking the same one.
- **New character at the host's level:** the join page has a new option, "New character: at the host's level"
  (default) or "from scratch". With the first one, whoever enters a world for the first time starts with the host's
  masks, silk, needle, abilities, crests and tools instead of starting like at the beginning of the game. It only
  applies the first time in that world; your saves are not touched.
- **No saving mid-fight:** guests' autosave waits until the fight with a boss or an arena is over, like the game does.
- **Fixed: "at a bench" in the panel** when that player had already got up and was fighting.

## 0.26.0 (not released on its own, included in 0.61.0)

- **The heart ritual, together:** whoever sits on the shamans' bench waits seated for the others ("Waiting for X for a
  scene"). Once everyone is there the ritual starts on every screen at once, everyone sees the video and they enter the
  Red Memory together. On the way out each one wakes up on the bench with their own scene.
- **The witch's curse belongs to the group:** before, once one player accepted the curse the witch disappeared for
  everyone else and nobody else could get the Witch crest. Now whoever is in the witch's room goes too, each to their
  own curse scene; those in another room see a notice. When the Belltown doctor cures one player, the other cursed
  players are cured too and whoever wasn't cursed gets the Witch crest. Joining a world where the cure already
  happened gives it on load.
- **Damage from rapid repeated hits is the same on every screen:** the game reduces rapid hits on the same enemy (pins
  landing together, bombs, silk storm). When hitting an enemy controlled by another PC that reduction was applied
  twice: the second Tri Pin pin did 5 damage on your screen and 2 for real. It now deals the same as in single player.
- **Fixed: the special type of some hits was lost over the network** (silk storm arrived without its flag).
- **Boss parts that pass their damage to the body** count the full damage when another PC controls the boss, and a hit
  your screen sees as blocked is decided by the PC that controls the enemy, with its full damage.
- Both ways: needle, silk storm, Tri Pin, Tack and poison pouch poison deal the same
  on both screens, once.

## 0.25.0 (not released on its own, included in 0.61.0)

- **Scenes together:** story scenes that start when you walk into an area of the room (wounded Hornet fainting, meeting
  the shamans, the Doctor, the Abyss dive, the Cradle challenge…) no longer start while someone is missing, whether
  the host or a guest sets them off. Being in the room is not enough: everyone has to reach the scene's area. "Waiting
  for X for the scene" shows at the bottom right and the one missing sees "X is waiting for you for a scene"; both stay
  until everyone arrives or the one waiting walks away from the area. Once everyone is there, the scene starts on every
  screen at the same time. The host can turn it off in Settings › Game ("Scenes and bosses: wait for everyone").
- **Bosses and arenas wait for everyone too:** the fight doesn't start (the boss doesn't wake up and the gates don't
  close) until everyone is inside the arena, not just in the room. The notices say "for the fight". This covers bosses
  that wake up when you come close, with the Needolin or when the gates close, and arenas with waves.
- **Arriving at a fight that already started:** whoever arrives mid-fight sees the gates open and the camera follows
  them until they're in; once they cross, the gates close behind them, the camera switches to the arena's and they join
  the fight. They can come in to help, but once inside they can't leave, like everyone else.
- **Fixed: a partner's courier package broke by itself.** Whoever hadn't picked up the package of a shared delivery
  carried an "empty" one: the first hit they took broke it and cancelled the delivery for everyone (and the one really
  carrying it saw it go as delivered). Now only whoever picked up the package carries one.
- **Partners' conversations as subtitles:** when a partner talks to a character, everyone else in the room reads the
  same lines at the bottom of the screen, in their own language, while still playing (like in the Hollow Knight co-op).
  Nobody misses the story for not being the one talking.
- **The prologue for whoever joins, too:** joining a world for the first time plays the game's opening (skippable as
  usual) and then you appear where the host is.
- **The act 3 wake-up for everyone:** joining while the host is in the act 3 wake-up lets you in to see it too, instead
  of waiting for it to end. And whoever reaches act 3 without having lived it (they joined later) gets their own
  wake-up when they enter the world.
- **Memories together:** touching a silk heart or opening a thread memory with the Needolin also waits for everyone to
  be close, and then everyone enters the same memory at once. The orb that closes it waits too: whoever touches it
  first waits on the platform below, and when the others arrive everyone collects it together and returns at once.
- **No boss starts on the PC of someone who hasn't arrived:** while one player waited for the others before a fight,
  the fight's signal was still sent and started it on the other PCs even if they were far away (it happened with the
  Flower Queen in the Shellwood memory). And if the arriving player started it on their PC, the one waiting was left
  out: now it starts on both.
- **One player picks up a heart and everyone has it:** the Flower, Coral, Hunter and Clover hearts (and the other
  unique world items) belonged to each character: the one the host already had was still on the guest's floor. Now
  they belong to the world: if it was already collected nobody sees it, and when one player picks it up it disappears
  from the others' floor and everyone has it, so anyone can do the ritual. Players in the same room also get the heart
  screen; players elsewhere get the item-obtained notice. Whoever joins later receives the hearts the world already has
  (as long as the ritual hasn't been done).

## 0.24.0 (not released on its own, included in 0.61.0)

- **Back to the original cloak color:** in Pause › Multiplayer › Your Hornet, a button puts the cloak back to its usual
  red without cycling through every color. Red is now called "Original (red)".
- **Duel banner higher up:** it now sits near the top edge of the screen so it does not cover the middle of the fight.

## 0.23.0 (not released on its own, included in 0.61.0)

- **More scenery that matches on every screen:** electric grass also crackles when a partner's Hornet walks through it,
  lily pads and loose rubble move out of a partner's way, and dusty platforms shed their dust when a partner jumps into
  them. The size of the electric grass, the spin of the rubble, how hard it gets knocked away and whether rocks fall
  from the dust now come out the same on every PC instead of being rolled on each one.
- **Duel banner:** during a friendly duel, a banner at the top center shows who you are dueling and how to end it, until
  it ends (like in the Hollow Knight co-op). Also while a challenge is waiting for an answer, with the seconds left.

## 0.22.0 (not released on its own, included in 0.61.0)

- **Same scenery for everyone (contact):** what a player sets off just by touching it now happens on every screen too:
  bone platforms that crumble when stepped on, moss and lava platforms that sink, floors that collapse, falling rocks and
  stalactites, and branch walls that explode. Also pressure plates (the ones that rise again, the ones that stay down and
  open doors, and trap plates with blades), trapdoors and hatches, trap bridges (the flipping ones turn to the same
  side), hanging platforms that fall when landed on, coral platforms that break after several hits, and spots that
  set something off when touched (like the lava bursts in the Abyss).
- **Moss and platforms under partners:** the moss on the floor sinks under a partner's Hornet too, not only under
  yours, and the platforms that tilt or dip when stood on do the same under a partner (same angle on every screen).

## 0.21.0 (not released on its own, included in 0.61.0)

- **Skins without stutters and with less memory:** a skin's images are prepared in the background without slowing the
  game: loading each sheet goes from about 80 ms (up to 200, one stutter per sheet) to about 2 ms. They are stored
  compressed like the game's own: a full skin takes about 100 MB of video memory instead of 400, and no longer leaves a
  second copy in RAM.

## 0.20.0 (not released on its own, included in 0.61.0)

- **Full skins:** a skin with all its sheets (Hornet's body and the crest weapons, like MaidHornet, about 60 MB) is no
  longer rejected as too big: the limit goes from 60 to 120 MB per skin. With the full skin, every crest's slash wears
  the skin too.
- **Less disk space:** at most the last two skins of each partner are kept. Switching back to one of them doesn't send
  it again; picking a third deletes the oldest.
- Protocol 17: everyone needs 0.20.0.

## 0.19.0 (not released on its own, included in 0.61.0)

- **Centered pause Multiplayer menu:** titles, the code and button rows are centered, and lists (players, partners, Your
  Hornet, game setting groups and settings, the "Report a problem" steps) sit in a centered column with their items
  aligned left. The code has its own line with its buttons below.
- **Skins no longer flicker:** when changing rooms or doing an action (like a slash), Hornet and partners no longer show
  the normal look for an instant: whatever appears at that moment wears the skin from the first frame. Note: what the
  skin doesn't include (for example, a crest's weapon) still looks normal.

## 0.18.0 (not released on its own, included in 0.61.0)

- **The scenery breaks the same on every screen:** what a partner cuts, breaks or hits in your room you see happen in
  yours, with the same effect: grass, poles, hanging chains and rags, silk plants, vines and hanging platforms, signs
  and lamps that swing, breakables that take several hits, floating sacks and crystals, the cracks in walls and
  floors before they break, and the hanging shrine bells (every hit and the falling bell count for everyone). The silk
  from a plant or a bell only goes to whoever hits it.
- **World tremors at the same time:** when the ground shakes (in act 3 and in some rooms), it shakes at the same time
  on every screen in the room, with the same sound and the same length. Before, each player shook out of step.
- Protocol 16: everyone needs 0.18.0.

## 0.17.0 (not released on its own, included in 0.61.0)

- **Stunning with partners:** with more players hitting it, an enemy or boss no longer gets stunned much sooner than in
  single player. New host setting, "Stunning enemies", under "Health and difficulty": "Like solo" (default: it holds
  out as much as its extra health), "Per player" (the more players, the more hits it takes) or "As in the game".
- **Revive a downed partner with any crest:** next to a downed partner, bind is always the normal one and revives them,
  like focus in Hollow Knight. The crest attack no longer comes out (the Witch's whip, the Warrior's rage, the Reaper's
  mode…). With the Cursed crest that bind costs what fits in your spool.
- Protocol 15: everyone needs 0.17.0.

## 0.16.0 (not released on its own, included in 0.61.0)

- **Loot drops the same for everyone:** what enemies and bosses, pots and other breakables, rosary rocks, rosary strings
  and chests drop lands in the same place and in the same amount on every screen. Each player picks up their own: what
  you pick up doesn't take it from anyone else.
- **What a partner breaks shows up right away:** if they break something, hit a rosary rock or string, or open a chest
  in your room, you see it happen on your screen, with its loot.
- **Tidier "Multiplayer" menu:** everything is aligned to the left, with more room between rows and the same font size
  for buttons and headings. Game settings are grouped, with health and difficulty first.
- **Downed and changing rooms:** a downed player who changes rooms no longer gets stuck on the way in; they arrive lying
  down and keep waiting to be lifted up.
- Protocol 14: everyone needs 0.16.0.

## 0.15.0 (not released on its own, included in 0.61.0)

- **Hornet skins that everyone sees**, in Patchwork's spritesheet format: a folder in
  `BepInEx/plugins/SilksongCoop/Skins/<name>` with the sheets of each collection (`Knight/atlas0.png`…), or an installed
  Patchwork. The others get it from the mod once and keep it in their cache; "Others' skins: No" hides them only
  for you. The cloak color also tints the skin. Guide in the README.
- **"Your Hornet" page** in "Multiplayer": cloak color, skin, other players' skins, open the skins folder, revive volume
  and quick messages, each on its own row. "Partners" now only has partner actions, with more room between buttons and
  the help actions (unstuck, reload room) apart.
- **Revive volume:** reviving sounds with the game's bind; from 100 % to 400 % that sound is boosted for the reviver and
  for the downed player.
- Protocol 13: everyone needs 0.15.0.

## 0.14.0 (not released on its own, included in 0.61.0)

- **Session summary:** when you return to the menu it shows how long you played, the bosses beaten, the rosaries
  earned and how many times you went down or died. It also goes to the log.
- **Text chat:** Enter opens a field at the bottom left; Enter sends and Esc cancels. Messages show the name in each
  player's color and fade after a while; with the field open the latest ones are shown. While you type, Hornet doesn't
  move and the pause menu doesn't open. If Enter is bound to a game action, Enter keeps doing that action.
- **Shared map markers:** the markers each player places on their map also show on everyone else's, in the quick map
  and the inventory map. They're only for looking: they don't use up your markers and aren't saved in your game. The
  host can turn this off in the settings ("Show partners' map markers").
- **Friendly duel:** challenge a partner in your room from Pause › Multiplayer › Partners; if they accept, your hits
  and theirs hurt like an enemy's, one mask each. Nobody goes down or dies from the duel: whoever would drop to zero
  loses, and when it ends each player gets back the health the duel took. It also ends if you split up, if someone
  leaves or if either player ends it from the same button.
- **Escorting deliveries:** when a partner carries a courier's fragile package, how much it can still take shows
  above them ("Package 3/5", red on the last hit) and everyone gets a notice when they pick it up, if it breaks and when
  they deliver it. The package still belongs to whoever carries it: only their hits break it.
- Protocol 12: everyone needs 0.14.0.

## 0.13.0 (not released on its own, included in 0.61.0)

- **One lava in the lava challenge:** the rising lava is the same for everyone and chases the lowest player still
  standing. If anyone falls in, the lava stops and drops like in single player, for everyone. Before, each player had
  their own lava that only chased them. If someone is downed, their body moves up next to the lowest partner still
  standing before the lava covers it, so they can be revived.
- **Races against the runner are seen in the room:** when someone races the runner, the others in the cave see him run
  next to their partner. Before, he stood still while the other Hornet ran alone.
- **Flea games as a competition:** if several players play the same flea game at once, each plays their own round and
  everyone's points show live at the top of the screen. When the last round ends, it shows who won. Records and prizes
  are still each player's own.
- **Beaten challenges, seen by everyone:** when a partner beats the weavers' sprint, the lava challenge, a race against
  the runner or the pin gallery's final challenge, the others get a notice.
- **The same maze for everyone:** the doors of the maze lead to the same place on every PC, so whoever goes
  through a door together arrives together in the same room. Before, each player got their own maze and they split up at
  the first door. Someone who leaves the group follows their own path.
- **Needolin duet:** enemies, characters and mechanisms in the room also react to the Needolin of a partner playing
  near them, not just yours: an enemy starts singing even if someone else plays, and you hear what it thinks.
- **Dice and flea games for each player:** every player has their own bank against the dice pilgrim (and can beat him
  even if someone else already did) and their own flea game records, which decide their prize. Before, the bank was
  shared and the guest's record wasn't saved. Whoever is in the room sees each round a partner wins or loses, and when
  they break the pilgrim's bank.

- Protocol 11: everyone needs 0.13.0.

## 0.12.0 (not released on its own, included in 0.61.0)

- **The world is shared live:** whatever anyone does changes everyone's world right away, even alone in another room:
  characters talked to, bosses beaten, quests and rumours, rooms visited and drawn on the map, and each room's objects
  (levers, walls, doors, rocks). Before, what a guest did away from the host wasn't kept in the saved world. An object
  that's already open never closes again because someone had the room loaded from before.
- **Your room sees it right away:** if a partner changes something in the world (a character leaving, something
  appearing, a quest accepted), it also changes in the room you're in, without re-entering. If you're talking or in a
  scene, it waits until it ends. A character your partner talks to in front of you doesn't vanish halfway.
- **Locked doors for everyone:** when someone opens a lock, whoever is in that room sees it open. The key is used up
  for everyone: if you don't have one, the next one you get will already be used. A room's levers, walls and doors reach
  the others right away, not when leaving it.
- **Talking to the same character at once:** if two players talk to them at the same time, both get the same
  conversation and their friendship or quest moves one step, not two.
- **Travel together:** when someone travels by bell or by tube, whoever is in their room gets a notice and, in the
  pause menu (Partners), "Travel too" for a minute and a half: pressing it takes them to the same destination. Nobody
  travels without accepting. Those in another room only see where they went.
- **World counters add up everyone's part:** berries sold, drinks bought, a character's friendship or what was bought
  from the courier count what each player did, even at the same time.
- **Endings are watched together:** when someone reaches an ending, those in their room watch it at the same time;
  those in another room get a notice and can go watch it from the pause menu (Partners → "Watch the ending"). Skipping
  the ending, the credits or the results is by vote: it skips when everyone watching presses it. If it's the host's
  ending, the game closes once the others finish theirs, with every character saved. Endings seen add up: the world
  remembers everyone's.
- **Fixed:** if the host closed the game right as a guest was quitting to the menu, the guest's character could be saved
  empty (like a new game).
- **Act 3 in co-op:** the host starts it when loading the world. Anyone joining while they wake up waits until it ends
  and enters with the world already in act 3, without playing the scene on their own. If the world moves to act 3
  mid-game (another player reached that ending), everyone gets a notice: it starts when the host loads the world again.
- Protocol 10: everyone needs 0.12.0.

## 0.11.0 (not released on its own, included in 0.61.0)

- **Partners on the map:** with the map open (the quick map or the inventory map, zoomed into the area), each partner
  shows up as a compass in their color with their name below, in the room and spot where they are, and in red when they
  are down. Like your own compass, it has to be equipped: whoever wears it shows up on the others' maps and sees the
  ones who wear it too. Only in rooms you have already mapped. The host can drop the compass requirement ("Partners on the
  map without a compass") or turn it off ("Show partners on the map").
- **Safer changes of who moves an enemy:** each change carries a number, so a late message from an earlier change can no
  longer leave the enemy in an old state when it changes hands several times in a row.
- **Desync detector:** every few seconds, the host compares with each guest in their room what has to be the same for
  everyone (which enemies are still alive and who moves each one). If something differs twice in a row, the log says
  exactly what. Diagnostics only: it changes nothing in the game, but it helps a lot when fixing a reported bug.
- **The log tells you if a hook into the game is missing:** at startup it counts the game methods the mod uses and
  names any that are missing (for example, after a game update).
- **Quick messages:** with keys 1 to 4, or on a controller by clicking a stick (L3 or R3) and tilting the right one, you
  can alert your partners: "Over here!" marks your spot, "Get it!" marks the nearest enemy (the mark follows it), and
  "Help!" and "Wait!" are just the alert. Everyone sees the alert with your name, and those in your room see the mark in
  your color for a few seconds. A key or button you bound to a game action sends nothing. Turn them off in Multiplayer →
  Partners → "Quick messages".
- **Cloak color:** in Multiplayer › Partners, everyone picks the color of their Hornet's cloak (red, orange, yellow,
  green, teal, blue, purple or pink) and the others see it that way, including anyone who joins later. It helps tell
  everyone apart. Only the cloak changes: the mask and body stay the same.
- Protocol 9: everyone needs 0.11.0.

## 0.10.0 (not released on its own, included in 0.61.0)

- **Joining a boss fight or an arena late now catches you up:** when you enter the room, the fight's controller moves
  to where it is for everyone else (camera lock, gates and the boss's ending included) and the boss music plays; an
  arena that already started starts for you too and moves on by itself to the wave everyone else is on, without the
  enemies that already died, and a finished one stays open. Before, a late player saw the room as if the fight hadn't
  started, and their arena never ended.
- **Enemies summoned by another enemy can be seen and hit on every PC:** before, they only existed on the PC that moved
  their summoner. Now they're created on every PC, that PC moves them, and their hits and death are shared like any
  other enemy's.
- **Extra health with partners** (host settings in the pause "Multiplayer" panel): "Boss health" (1.5× by default)
  and "Enemy health" (1× by default) are the health with one partner; each extra partner adds the same again. Their
  health doesn't go up (boss phases depend on it): the damage they take is divided on the PC that moves them, carrying
  the rounding over to the next hit so the total is exactly the chosen one. "Same extra health for the whole party" (on
  by default) counts everyone in the game, wherever they are; turned off, only the partners in the room count.
- **Enemies that hide "dead" and come back** (the Gloom Beast's flies, the Maestro's flies) now look and take hits the
  same on every PC: their hitbox and whether the game counts them as dead come from the PC that moves them. Before,
  partners couldn't hit the Maestro's flies. The enemies that another one recycles always go with the PC that moves
  that one, and an enemy that comes back to life after really dying comes back on every PC.
- **Black thread (act 3) is the same on every PC:** each PC rolled on its own whether an enemy had black thread, so
  the same enemy could be black, with double health and thread attacks on one PC and normal on another. Now the PC that
  moves it decides, and the others turn it with the same fade when it turns there.
- Enemies keep the **color and depth** their actions give them on every PC: the Maestro's flies come back black from
  the background and fade into their color while they come down. Before, partners saw them black.
- Enemies that show up later in the room (the automaton wave in Cog_05) no longer look black, as if black-threaded, on
  the PC that doesn't move them.
- **Enemies that a room piece places and wakes** (the automaton trapdoors in Cog_05) come out the same even when a
  partner who doesn't move them sets it off: the PC that moves them does the same with its own piece, in the same spot,
  and doesn't repeat it when that player arrives. Before, on that PC they spawned out of view and fell back asleep.
- **Enemies a room turns on based on the character's abilities** (the pilgrims in Bone_04 with dash, the automatons
  in Under_18 with the harpoon) look the same to whoever has fewer abilities: the PC that moves them decides, turning
  them on or hiding them for everyone else. Before, the guest couldn't see or hit them while the host fought them, or
  the host saw them standing still.
- **What a room picks at random among groups of enemies** (the automaton wave in Cog_05 after its arena) is the same
  on every PC: the room owner's pick wins. Before, each PC turned on a different wave and the partner saw idle enemies
  while the ones that moved were invisible. Also when it picks several in a row and how many: the acolytes that show
  up when you return to the library (Library_01) are the same for everyone and move the same. And when the group is
  turned on by a room component on load: the Conch Drillers in Coral_38 show up in the same spot for everyone.
- **Bosses, co-op pass:**
  - Bosses that start when someone walks into an area (Tormented Trobbio) now start even if a partner walks in while
    another PC moves the boss. Before, the fight could never start.
  - A boss puppet can no longer keep running its own AI on a PC that doesn't move it (different states and extra
    attacks): if something turns it on, the mod turns it off again.
  - Accepting the challenge or waking a boss that another PC moves (the Hunter Queen, the Coral King) starts the fight
    for everyone. Before, if the player who accepted wasn't the one moving it, the fight never started.
  - Bosses that die through their own sequence (the Coral King's heart) play it on every PC, with their last words and
    the exit from the memory. Before, the partner was left on a white screen.
  - The boss title also shows for partners when the name depends on the save.
  - Scenery changes in a boss's phases (Lost Lace's background and waves) show on every PC.
  - Damage taken by your Hornet no longer triggers the damage effects (muffled sound, health) on partners.
  - Bosses the game loads apart from their room (the Bell Beast, the Fourth Chorus, the Greymoor Gnat) are synced like
    the rest. Before, each PC fought its own copy in a different spot.
  - Enemy particles (dust, sparks, smoke) start and stop the same on every PC. Before, the Last Judge's dust never
    stopped for partners.
  - The Fourth Chorus fights and dies the same on every PC: its body, hands and slams follow the PC that moves it.
    Before, on the partner's screen the body attacked on its own and stayed standing after dying.
  - Voltvyrm shows on every PC: before, on the partner's screen its core stayed invisible for the whole fight and its
    tendrils did not move.
  - The Phantom's ending (the needle clash) is seen and played by everyone: each player parries with their own Hornet
    and the finishing blow comes once everyone has parried. Whoever already parried waits for the others even after
    their own window runs out, with a notice saying who they are waiting for; the others are told it's their turn. If
    someone misses it, it fails for everyone and the boss keeps fighting on every PC. Before, only the PC moving the
    boss got the ending, and on the others it kept fighting.
  - The Phantom's needle flies, sticks and comes back the same on every PC (loose objects a boss throws follow the PC
    that moves it). Before, on the partner's screen it stayed stuck wherever it was, and a second one sometimes flashed.
  - The "Parry" prompt only shows on each player's own screen, no longer repeated from the PC moving the boss.
  - Cogwork Dancers: the dance director (which randomly picks patterns, positions and hazards) runs only on the PC that
    moves the dancers, and the others follow its steps, with the same hazard picked. Before, each PC danced its own
    pattern. Their aiming lines point where they will charge on every PC (before, they pointed elsewhere).
  - Self-running effects a boss creates (the Dancers' extra roar wave) end on every PC when they end on the one that
    created them. Before, they kept going forever on the partner's screen.
  - Hits landed from the PC that moves an enemy (or by a room hazard) show their effects (cogs, blood, flash, sound)
    on the other PCs too. Before, only hits on the puppet showed them.
  - If a partner kills an enemy that is holding your Hornet (Groal with her in its mouth) and the enemy never lets go,
    she is released after a few seconds. Before, she stayed invisible and without control.
  - With many enemies at once (the Broodmother's flies), the PC moving them stopped sending their positions to the
    others because of a size error, and they froze on the partners' screens. They are now split across several
    messages by size.
  - **First Sinner:** when someone interacts with her shrine, the scene plays for everyone in the room: each player
    sees the dialogue and the binding vision at their own pace (whoever is behind is not cut off), the room turns into
    the memory on every PC and the PC that woke her moves her. Afterwards each player talks to her spirit and does
    their own memory for the ability. Before, if another PC moved her, the binding Hornet stayed kneeling forever; the
    partner did not see the dialogue, their room kept the statue and then their shrine started another fight on its own.
  - **First Sinner, during the fight:** her daggers show on every screen, in the same place, and the needles stay
    stuck where they land on every PC (before, they did not show for partners and the needles never moved). The
    phase-two explosions and their circles appear in the same place for everyone (before, each PC put them somewhere
    else). Her claw charge grabs and slashes any Hornet in front of her, not only the one on the PC moving her: before,
    it went straight through the others.
  - **Widow:** when she is defeated, everyone in the room binds her with their own Hornet, gets the Needolin and
    enters her memory. Before, only the player on the PC moving her could: for the others she vanished with no ending.
  - **Trobbio:** his final fall and his body end up in the same place on every screen. Before, each PC moved him its
    own way and he ended up somewhere else. The same goes for the defeated Widow and the other bosses that finish on
    their own.
  - What a boss marks in the story from its own fight (like the defeated Moss Mother) is marked for everyone in the
    room. Before, only for the player on the PC moving it.
  - Fight events with long names (over 32 letters) reached partners cut short and did nothing there. Now they arrive
    whole.
  - Inside a memory you can no longer "Go to a partner" or "Reload the room" ("Unstuck" still works): leaving that way
    skipped the memory and left its blur on in every room until the game was restarted.
  - When joining while the host is in a memory, the join screen says the world arrives when they leave it. Before, it
    stayed on "Receiving the host's world..." and looked like it was not connecting.
  - Large enemies with many pieces switch every piece that matters (hitboxes, damage, visuals) on and off on the
    partners' screens. Before, on a boss with more than 64 pieces, the last ones never turned on.
  - **The Unravelled (the Conductor):** the husks that fall when killed and come back out stay on every PC. Before, on
    the partner's PC they died for good and vanished, so their corpses stayed on the floor and they never came back. And a partner without that fight's key entered the room with no boss: the key now belongs
    to the whole coop world, like doors.
  - **Slab flies' goop:** when a mid fly's goop catches your Hornet, your partners see her covered in goop and shaking
    (before, she vanished), and if the goop ends without catching anyone on the PC that moves the fly, yours no longer
    switches off with your Hornet inside (she stayed invisible and without control forever).
  - **Father of the Flame:** one PC runs the boss and its four arms and everyone else goes through the same states,
    with the same random values; anyone's hits on the arms and the core count. Its flames appear on every PC in the
    same place, with the same shape and the same explosion, and they burn each player's Hornet. Before, each PC ran its
    own fight: the flames chased each player's own Hornet, partners' hits broke nothing and the opening roar could
    leave a partner without control forever.
- **Slab gear:** when a captured player gets their gear back in the Slab, everyone else still without a cloak gets
  theirs back too (crest, tools and stored rosaries), with a notice. Anyone still cloakless once the cloak fight is
  done in the world gets it back on their own. Before, a partner who arrived after someone else finished that fight
  was left without their gear.
- **Cleaned-up log:** tidier and easier to share in a report.
- **The mod's notices show at the bottom right**, clear of the game's HUD and the partner's.

## 0.9.0 (not released on its own, included in 0.61.0)

- **Bug reports go to the Discord server** ([discord.gg/xAa9xr9P8h](https://discord.gg/xAa9xr9P8h), in English):
  "Report a problem" now explains the steps and has a Discord banner, "Report on Discord", that opens the server and the
  folder with a clean copy of `SilksongCoop.log`, ready to attach to the form in `#bug-reports`; "Open log folder" opens
  that folder again. The mod no longer opens GitHub issues or copies the log to the clipboard.
- **"Join the Discord"** banner, with the Discord logo, on the "Multiplayer" screen of the title menu. Both banners can be
  picked with a controller like any other button.
- The mod sends nothing to Discord on its own: it only opens the link and the folder.
- The connection status on the "Multiplayer" screen ("No game", "Connecting to the host...", why the game ended) now
  follows the game's language; before, it was always in Spanish.

## 0.8.0 (not released on its own, included in 0.61.0)

- **Boss fights for everyone:** when a player walks into a boss arena, the fight starts on the screens of everyone in
  the room, and everyone sees the boss title, hears its music and feels its roar. When the boss dies, the fight ends
  for everyone: each player sees its corpse and the room opens the same way on every screen.
- A boss only switches to another player while it's calm (idle or choosing its next attack), never in the middle of
  an attack, and it takes a little longer to switch than a regular enemy.
- The network protocol changes (version 7): 0.8.0 doesn't connect with earlier versions.

## 0.7.0 (not released on its own, included in 0.61.0)

- **Group capture** (new host setting, on by default): when the Slab Fly catches a player, everyone in the same room is
  taken to the Slab too, each into their own cage and with what the game does to whoever is caught (rosaries stored
  away, the cloakless crest and no tools). Partners who are down in that room get up first with full health so they
  go with the group, and anyone at a bench or in a cutscene goes as soon as they're free. Partners in another room
  aren't moved: everyone is told "X was taken to the Slab".
- Group capture follows the same rules as the fly: it doesn't take anyone who doesn't have the wall jump yet (there's
  no way out of the Slab without it), nor anyone wearing the cursed crest. In act 3 the fly no longer appears.
- An enemy that is holding a partner's Hornet (a grab, or the Slab Fly with her in its cage) stays with that partner's
  game until it lets go, so it can't end up carrying out the capture on someone else. If the partner leaves the room
  while caught, the enemy goes back to how it was when you entered.
- "Go to a partner" explains that it can't be done while you're trapped in a cage.
- The network protocol changes (version 6): 0.7.0 doesn't connect to earlier versions.

## 0.6.0 (not released on its own, included in 0.61.0)

- **Shared enemies**: each enemy is moved by one player's game, the closest one, and everyone else sees it in the same
  place doing the same thing. Before, every player had their own copy of each enemy, which went its own way as soon as
  the fight started (measured: 11.5 units apart on average; now 0.05).
- Your hits on an enemy moved by a partner count: its health goes down for everyone, and you still get your silk and
  the hit effects right away. Enemy health is the same for everyone (before, the same enemy could have different health
  on each screen).
- When an enemy dies, it dies on every screen and **each player gets their own loot**. An enemy that died before you
  entered the room stays dead for you.
- If a partner gets closer to an enemy, or hits it, it switches to their game without jumping: it carries on from what
  it was doing.
- An enemy's sounds (steps, cries, attacks) sound the same on every screen, even when a partner is moving it.
- What enemies throw (bombs, projectiles, shockwaves) appears on every screen at once, and explodes at the same moment
  and place for everyone. The flashes and effects of their attacks look the same too.
- Poison, shocks and damaging clouds you put on an enemy moved by a partner count too: each tick takes health away for
  everyone.
- When your needle clashes with the attack of an enemy moved by a partner, the enemy reacts to the parry just as if
  their own Hornet had done it. An enemy that guards blocks your hits on your screen too.
- **Shared arenas**: when an arena starts for one player, it starts for everyone in the room, and the waves move on
  together with anyone's kills.
- Bosses with a special (phased) death really die on every screen.
- The network protocol changes (version 5): 0.6.0 doesn't connect to earlier versions.

## 0.5.0 (not released on its own, included in 0.61.0)

- **Shared cocoons**: you see your partners' cocoons, with their look (plain, with rosaries or cursed), and they see
  yours. If you break a partner's cocoon, they get their rosaries and silk back even if they're in another room, and
  they're told who did it. Whoever breaks it keeps nothing. When someone gets their cocoon back, it breaks on the other
  screens too. The cocoon of someone who isn't connected isn't shown.
- **Respawn with the host** (new host setting, on by default): if everyone falls, guests go back to the host's bench
  instead of each to their own, and that bench becomes theirs. That way the group isn't scattered across the map.
- **Grass moves as your partners walk through it**, just like with your own Hornet.
- **In dark rooms each partner carries their own circle of light**: before, away from your Hornet, they were lost in
  the dark.
- **Connection warning** at the top center: high ping, unstable connection, "no connection: waiting" with the seconds,
  and "connection restored" when it comes back. So you know why your partner stopped moving.
- Only players with the same mod version **and game version** can play together; otherwise you're told the host uses
  another one.
- The host stops handling a player who sends an amount of messages that's impossible in normal play, without ending the
  game.
- Every line of the log (`SilksongCoop.log`) carries the game's shared time (`s=`), the same on every PC, so the logs of
  a bug can be compared.
- The network protocol changes (version 4): 0.5.0 doesn't connect to earlier versions.

## 0.4.0 (not released on its own, included in 0.61.0)

- **Your partners on the HUD**, top right and with the game's own sprites: their name, masks, silk and whether they
  are down, paused, at a bench or in another area. When their health changes, their masks briefly show above their
  head, and an arrow at the screen edge points to partners in the room who are off-screen.
- **The name above each partner** uses the game's title font.
- **Falling and reviving**: if you run out of health while a partner is still standing, you don't die: you lie down
  and they get you up by binding next to you. Their bind doesn't heal them; it revives you with the health the host
  chose, invulnerable for a few seconds. While waiting, enemies don't see or hit them. Everyone is told who fell, the body shows what to do, and the fallen player
  sees who is reviving them. After a few seconds, the fallen player's camera follows a standing partner in the room,
  with the light around them, and goes back to the body if they leave. If everyone falls, everyone dies for real as usual (cocoon included). Resting at a bench
  revives the fallen in that room with full health. If the game is closed while you're down, you get up with 1 mask.
- **New host settings**: revive the fallen, health after getting up (1, 2, 3 or all), invulnerability seconds, and
  whether a bench revives the fallen.
- The network protocol changes (version 3): 0.4.0 doesn't connect to earlier versions.

## 0.3.0 (not released on its own, included in 0.61.0)

- **You see everything your partner's Hornet does, exactly as on their screen**: every slash, dash, jump and landing,
  needle effect, light, particle and flash, including what she leaves in the world (dust, sparks on walls, projectiles
  and tool effects) and the effects of crests or tools you don't have yourself. Instead of rebuilding each animation one
  by one, the mod copies whatever is being drawn, so nothing is left out, and the copies are purely visual: they can't
  hit, collide or trigger anything.
- **Tints and flashes too**: the partner's colour changes (poison on tools, flashes, any effect that recolours Hornet
  or what she creates) look the same on your screen.
- **What the world does because of your partner**: splashes and trails when they swim, dust from what they step on and
  any other effect the world creates when their Hornet touches it are seen on your screen too.
- **Every crest's own animations**: the partner's Hornet uses the exact sprites of their crest (and of wind or any other
  set the game uses), even if you don't have that crest.
- **Right from the first time**: the copies of all of Hornet's parts are prepared, a few per frame, when your partner
  enters the room, and those of what they throw are reused; so even the first slash, tool or skill of the session is
  seen complete, without stutters.
- **You hear your partner**: their slashes, jumps, dashes, landings, footsteps, voice, binds, skills, tools and taunts
  play on your PC with the same sound, volume and pitch, at the same moment you see them. Further away they sound
  quieter, and past a long half-screen you no longer hear them.
- **"Multiplayer" in the pause menu**, between Options and Quit to Menu, styled like the game:
  - **The game:** the world, the room code (hidden until you ask, and copyable) and who is connected, with their ping.
  - **Partners:** each partner's health, silk, rosaries and area, and whether they are paused, at a bench or dead.
  - **Give rosaries** to a partner (10, 50, 100, 200, 500 or all). The host checks that you have them and that they
    fit in your partner's purse, so none are ever lost.
  - **Go to them:** you appear next to your partner, in their room or yours, without landing on top of them or on
    spikes. If it can't be done right now (you're at a bench, or either of you is in a cutscene or a memory), you're told
    why.
  - **Unstuck** (back to the last safe ground) and **Reload room**.
  - **Kick** (host only, press twice) and **Close game**: guests are disconnected and their character is saved in your
    world, and you keep playing. From the same panel you can **open it again** without going back to the title.
  - **Leave game** (guest): your character is saved in the host's world and you go back to the title.
  - **Game settings**, chosen by the host and shown to everyone: whether pausing stops the game, whether rosaries can
    be given and whether players can go to a partner.
- **Pausing doesn't stop the game in co-op** (like any multiplayer game): your Hornet stays still, but the world and
  your partners keep going. The host can change this in the settings.
- **If the game drops** (the host closes it, kicks you or the connection is lost), the guest sees the reason at the top
  of the screen and goes back to the title on their own, instead of staying in a world they can't save.
- **Joining while the host is paused:** a joining player gets the world even if the host has the pause menu open (for
  example, while copying the code).
- **Report a problem**, from the title and from the pause menu: it opens a GitHub issue and leaves a copy of the log,
  without personal data, ready to attach.
- Notices at the top of the screen (rosaries received, kicks, game closed), area names as the game shows them, larger
  menu text and partners' names hidden while paused.
- **Lighter network use:** the copy of your partner's Hornet only sends what appears, changes or disappears (with the
  full list a few times a second, in case something is lost), repeats less of what doesn't change, and empty packets are
  no longer sent. A fighting player goes from about 13 to under 10 KB/s, and an idle one from about 5 to 2-4 KB/s.
- The log records the network usage every minute, so stutters or drops can be diagnosed from the file alone.
- The network protocol changes (version 2): 0.3.0 doesn't connect to earlier versions.

## 0.2.0 (not released on its own, included in 0.61.0)

- **Separate coop worlds**, like in HKMultiplayer: multiplayer never touches your four normal saves. The host picks or
  creates a world (up to 4): a new one (classic or Steel Soul) or a copy of one of their saves, which stays as it was.
  When you join you get the host's world and enter on your own; your character (health, silk, skills, crests, tools,
  items, purchases, maps) is yours and is saved in the host's world, so you pick up where you left off. The world is
  saved at benches, when leaving and every 2 minutes; each guest's character also every 30 seconds. Every time a world
  is opened a backup is made (the last 5 are kept).
- Shared bench: sitting on the same bench, each player takes their own spot, side by side and in the same order on every
  PC (and never inside the wall). Whoever is already sitting slides over to make room as soon as someone walks up, and
  back to the middle when left alone; nobody jumps around.

## 0.1.0 (not released on its own, included in 0.61.0)

In development, not playable yet.

- BepInEx 5 plugin with its own log (`BepInEx\SilksongCoop.log`) and a game version check: with a version other than
  1.0.30000, the mod turns itself off and the game runs normally.
- Encrypted network core (UDP, room code, X25519 + ChaCha20-Poly1305) with its tests.
- Host a game and join it by IP and room code.
- «Multiplayer» button on the title screen, in the game's own menu style: your name, host (port, with the room code hidden
  until you show it), join (address, port and room code) and leave the game. It remembers your name, port and last
  address in `BepInEx\SilksongCoop.settings.json` (never the room code).
- Partners show up in the same room: position, facing, Hornet's exact sprite at every moment, invulnerability blink and
  their name above them. They disappear when one changes rooms and show up again when they meet.
