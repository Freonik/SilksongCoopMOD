<div align="center">

# SilksongCoop

**Co-op mod pro Hollow Knight: Silksong: projdi celý svět s kamarády, po lokální síti nebo přes
internet.**

![Version](https://img.shields.io/badge/version-0.70.0-7fb2ff)
![Status](https://img.shields.io/badge/status-beta-f0c86a)
![Hollow Knight: Silksong](https://img.shields.io/badge/Silksong-1.1.33404-e8ecf3)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-2f5fb3)
![Loader](https://img.shields.io/badge/BepInEx-5.4.23.6-8c8c8c)
![Languages](https://img.shields.io/badge/languages-11-7ddc8f)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-support%20the%20project-ff5e5b?logo=ko-fi&logoColor=white)](https://ko-fi.com/yesidrobayo)
[![Discord](https://img.shields.io/badge/Discord-join%20the%20server-5865F2?logo=discord&logoColor=white)](https://discord.gg/xAa9xr9P8h)

[English](README.md) · [Español](README.es.md) · **Čeština** · [Změny v jednotlivých verzích](CHANGELOG.md) (anglicky)

<sub>Český překlad je komunitní a nemusí vždy odpovídat nejnovější verzi. V případě rozporu platí anglická verze.</sub>

<img src="docs/media/coop-phantom.png" alt="Dva hráči v jedné hře bojují s Phantomem" width="966">

<sub>Dva hráči v jedné hře proti Phantomovi: vlevo obrazovka jednoho hráče, vpravo druhého. Oba vidí stejný
okamžik, každý se svým pláštěm a se jménem spoluhráče nad hlavou. Hollow Knight: Silksong patří studiu
Team Cherry.</sub>

</div>

> [!WARNING]
> **Beta verze.** Každá část byla vyzkoušená přímo ve hře, ze strany hostitele i připojeného hráče, ale zatím se
> nehrálo mezi skutečnými počítači přes internet ani ve čtyřech (viz [Stav testování](#stav-testování)).
> **Může obsahovat chyby.** Před hraním si zálohuj uložené hry, a když se něco pokazí, dej nám vědět na
> [Discord serveru](https://discord.gg/xAa9xr9P8h) (provede tě tím *Multiplayer › Report a problem*).

Jeden hráč **hostuje** co-op svět a spoluhráči se **připojí** přes **Steam** (pozvánkou, bez přesměrování portů)
nebo pomocí adresy hostitele a kódu hry: sdílejí jeden svět, vidí se navzájem v reálném čase a společně bojují se
stejnými nepřáteli a bossy. Až 4 hráči, postaveno na [BepInEx](https://github.com/BepInEx/BepInEx).

## Obsah

- [Funkce](#funkce)
- [Stav testování](#stav-testování)
- [Instalace](#instalace)
- [Jak hrát](#jak-hrát)
- [Barva pláště a skiny](#barva-pláště-a-skiny)
- [Časté problémy](#časté-problémy)
- [Nastavení hry](#nastavení-hry)
- [Vývoj](#vývoj)
- [Poděkování](#poděkování)
- [Komunita](#komunita)
- [Podpoř projekt](#podpoř-projekt)
- [Licence a příspěvky](#licence-a-příspěvky)

---

## Funkce

- **Co-op světy**: až 4 vlastní světy, uložené na počítači hostitele a oddělené od tvých běžných uložených her.
  Můžeš je založit od nuly nebo z některé své uložené hry, a to i v režimu Steel Soul.
- **Připojení**: přes **Steam** (pozveš kamarády, bez přesměrování portů; hostitel volí, jestli se můžou připojit
  všichni přátelé, nebo jen pozvaní) nebo přes **IP** (lokální síť nebo internet) s kódem hry. Všechno je šifrované
  a jde přímo mezi počítači, bez jakýchkoli našich serverů. *Recent games* si pamatuje poslední hry, takže se do nich
  vrátíš jedním kliknutím. Když připojenému hráči spadne spojení, hra se znovu připojí sama.
- **Upozornění na nové verze a aktualizace přímo ze hry**: hlavní menu ti dá vědět, když vyjde nová verze a když se
  mod právě aktualizoval. Pokud je k dispozici nová verze, *Multiplayer › Update* stáhne z GitHub releases jen
  soubory, které se změnily (ty od modu a, pokud nová verze přináší jinou, i BepInEx); než cokoli změní, ověří podpis
  a hash každého souboru, a nová verze se použije při dalším spuštění hry (*Close the game* hru rovnou zavře). Pokud je
  nová verze pro jinou verzi Silksongu (Steam hru aktualizoval), požádá tě místo toho o instalátor. Jde o jediný
  dotaz na veřejný seznam releasů na GitHubu při spuštění hry, bez jakýchkoli údajů o tobě; vypneš ho v
  *Multiplayer › Check for updates: No* nebo nastavením `CheckForUpdates` na `false` v
  `<game folder>\BepInEx\SilksongCoop.settings.json`.
- **Každý má svou vlastní Hornet**: své nástroje, erby (crests), hedvábné schopnosti, rosaries, masky a cívky.
  Spoluhráče vidíš a slyšíš přesně tak jako na jeho obrazovce: každou animaci, efekt i zvuk.
- **Svět hostitele patří všem**: páky, dveře, zkratky, výtahy, lavičky, zámky (každý platí za svůj klíč), Bellhart
  a jeho vybavení, zachráněné blechy, poražení bossové, vzpomínky a přechody mezi akty se stanou jednou, pro všechny.
  Cutscény a bossové počkají, až dorazí celá skupina.
- **Synchronizovaní nepřátelé a bossové**: jejich útoky, projektily, černá nit i loot jsou na všech obrazovkách
  stejné. Bossové střídavě útočí na hráče poblíž a jejich zdraví roste s počtem hráčů (dá se nastavit).
- **Společné úkoly**: přijaté přání (wish) patří všem, započítá se, co uloví kdokoli, a odměnu dostane každý.
  Lovecký deník (Hunter's Journal) se počítá všem.
- **Pád není konec**: padlý hráč zůstane ležet a spoluhráč ho postaví na nohy tím, že vedle něj použije **bind**
  (léčení). Když padnou všichni, oživíte se u lavičky.
- **Minihry a výzvy společně**: kostky, bleší hry s tabulkou skóre, rybářská minihra boatbuga jako soutěž, závody,
  střelnice, bludiště, výzvy a duely, které nabízejí NPC (Garmond, Shakra, Pinstress). Needolin v duetu: co reaguje
  na tvůj Needolin, reaguje i na ten spoluhráčův.
- **Nikoho nikam nepřesuneme bez ptaní**: cestování nebo vstup do cutscény se skupinou je vždycky jen pozvánka.
- **V menu pauzy položka *Multiplayer***: zdraví a oblast každého spoluhráče, darování rosaries, přesun za
  spoluhráčem, přátelský duel, vyproštění, když se zasekneš, dorovnání postupu na úroveň hostitele u lavičky,
  nastavení hry a nahlášení problému.
- **Rychlé zprávy a chat**: klávesy 1 až 4 (na ovladači L3 nebo R3 a pravá páčka) pro „Here!“, „Get it!“, „Help!“
  a „Wait!“, se značkami, které vidí všichni; **Enter** pro psaní.
- **Spoluhráči na mapě** (s nasazeným kompasem, stejně jako ve hře) a jejich značky na mapě.
- **Barvy pláště a skiny**, které ostatní vidí, i když je sami nemají.
- **11 jazyků hry**: mod používá jazyk, který máš nastavený ve hře. (Čeština mezi nimi není, menu modu tedy uvidíš
  v angličtině nebo v jiném jazyce hry.)

## Stav testování

**Ověřeno** (ve hře, s kontrolou obrazovek obou hráčů, ze strany hostitele i připojeného hráče):

- Připojení, co-op světy, postavy připojených hráčů, připojení uprostřed hry a ukládání.
- Nepřátelé ve všech oblastech a předávání nepřátel z jednoho hráče na druhého.
- 37 bossů z celé hry, mimo jiné Moss Mother, Bell Beast, Lace, Phantom, Trobbio a Last Judge.
- Oživování, vzpomínky, probuzení ve 3. aktu, společné cutscény a konce, úkoly, minihry, duely s NPC, výtahy, zámky,
  mapa, skiny, nastavení hostitele a mod ve všech 11 jazycích.
- *Sea of Sorrow*: úvod, noví nepřátelé a bossové, nájezd pirátů a finální souboj s pirátským kapitánem, vzducholodě,
  ponorka, loď, rybářská minihra boatbuga a stoupající moře.
- 3 hráči v jedné hře (HUD, oživování, pozvánka k cestování, boss a nepřátelé, které má jen jeden počítač) a rozlišení
  obrazovky od 4:3 do 21:9.
- Síťové testy bez hry (`tests/NetTests`).

**Zatím neověřeno:**

- Hraní mezi různými počítači přes internet.
- Hraní přes Steam mezi dvěma různými účty.
- Hra ve 4 hráčích.
- Ovládání menu ovladačem.
- Celé dohrání od začátku do konce.
- macOS, nativní Linux, Steam Deck a Linux s Protonem: balíčky jsou připravené, ale zatím je nikdo nevyzkoušel.

**Známá omezení:**

- Boss útočí na hráče, jehož počítač ho řídí. Mezi hráči se střídá, a to vždy jen mezi dvěma útoky.
- Spoluhráč a nepřátelé, které řídí jiný počítač, se vykreslují o pár setin sekundy zpožděně, aby se pohybovali
  plynule.
- Mod je pro Silksong 1.1.33404 (*Sea of Sorrow* s patchem ze 14. prosince) a funguje i s 1.1.33339. Když Steam hru
  aktualizuje, mod se sám vypne a hra běží normálně, dokud nevyjde verze modu pro novou verzi hry.

---

## Instalace

> [!NOTE]
> Potřebuješ **Hollow Knight: Silksong 1.1.33404 nebo 1.1.33339** (Sea of Sorrow; Windows, macOS nebo Linux). S
> jakoukoli jinou verzí hry se mod sám vypne a hra běží normálně. Všichni ve hře musí mít stejnou verzi hry. Každý
> hráč potřebuje **stejnou verzi** SilksongCoop.

**Jaký soubor stáhnout:** na stránce [*Releases*](../../releases) v části *Assets* stáhni **jen jeden zip**:

| Systém | Soubor |
|---|---|
| Windows | `SilksongCoop-<version>.zip` (například `SilksongCoop-0.61.0.zip`) |
| macOS | `SilksongCoop-<version>-macOS.zip` |
| Linux a Steam Deck | `SilksongCoop-<version>-Linux.zip` |

Čtyři soubory `SilksongCoop-update-…` ignoruj: jsou pro tlačítko **Update** ve hře, které si je stáhne samo.

### Windows

1. Stáhni `SilksongCoop-<version>.zip` ze stránky [*Releases*](../../releases).
2. Zavři hru, **rozbal celý zip** a dvakrát klikni na **`SilksongCoop Setup.exe`**.
3. V okně, které se otevře, zkontroluj složku hry a klikni na **Install**.
4. Spusť Hollow Knight: Silksong: v hlavním menu se objeví **Multiplayer**.

Windows tě může při otevírání souboru staženého z internetu varovat: klikni na *Spustit* (nebo *Další informace ›
Přesto spustit*). Instalátor je open source: jeho kód najdeš v [`tools/installer/launcher`](tools/installer/launcher).
Pokud ho nechceš použít, nainstaluj mod ručně (viz níže).

<details>
<summary><b>Co instalátor dělá</b></summary>

- Najde složku hry (Steam, jeho knihovny a obvyklá umístění); pokud ji nenajde, použij *Browse…*.
- Zkontroluje, že je hra zavřená a že je balíček kompletní (`SHA256SUMS.txt`).
- Nainstaluje **BepInEx 5.4.23.6** (oficiální, neupravené vydání), pokud ho nemáš. Pokud už BepInEx 5 máš,
  nechá ho tak, jak je.
- Zkopíruje mod do `BepInEx\plugins\SilksongCoop` a zkontroluje, co zkopíroval. Instalace novější verze přes starou
  funguje jako aktualizace; tvých skinů se nedotkne.
- **Uninstall** odstraní mod, a BepInEx jen tehdy, pokud ho tam dal instalátor a nezůstaly žádné další mody. Tvých
  co-op světů, uložených her ani skinů se nedotkne.

</details>

**Ruční instalace:** zkopíruj obsah složky `files` ze zipu do složky hry (vedle `Hollow Knight Silksong.exe`).
Odinstaluješ ho smazáním `BepInEx\plugins\SilksongCoop`; pokud nepoužíváš jiné BepInEx mody, smaž také `BepInEx`,
`winhttp.dll`, `doorstop_config.ini`, `.doorstop_version` a `changelog.txt`. Soubor `README.txt` v balíčku to
vysvětluje krok za krokem.

### macOS

1. Stáhni `SilksongCoop-<version>-macOS.zip` ze stránky [*Releases*](../../releases).
2. Zavři hru, rozbal zip a dvakrát klikni na **`Install SilksongCoop.command`**. Pokud ho macOS zablokuje:
   *Nastavení systému › Soukromí a zabezpečení › Přesto otevřít*. Okno Terminálu nainstaluje mod vedle `.app`
   souboru hry.
3. Jen jednou, ve Steamu: *Hollow Knight: Silksong › Vlastnosti › Obecné › Spouštěcí parametry*, napiš
   `./run_bepinex.sh %command%` (instalátor ti ho už zkopíroval).
4. Spusť hru ze Steamu: v hlavním menu se objeví **Multiplayer**.

### Linux a Steam Deck

1. Stáhni `SilksongCoop-<version>-Linux.zip` ze stránky [*Releases*](../../releases) (na Steam Decku v desktopovém
   režimu).
2. Zavři hru, rozbal zip, otevři v té složce terminál a spusť `bash install.sh`.
3. Jen jednou, ve Steamu: nastav spouštěcí parametry hry na `./run_bepinex.sh %command%`.
4. Spusť hru ze Steamu (funguje i herní režim Steam Decku).

**S Protonem** (*Vlastnosti › Kompatibilita*) běží windowsová verze hry: zkopíruj obsah složky `files` z
windowsového zipu do složky hry a nastav spouštěcí parametry na `WINEDLLOVERRIDES="winhttp=n,b" %command%`.

Balíčky pro macOS a Linux obsahují oficiální vydání BepInEx pro daný systém. Instalátor je krátký skript, který si
můžeš přečíst ([`tools/installer/unix/install.sh`](tools/installer/unix/install.sh)); `--uninstall` mod odstraní a
`README.txt` v balíčku popisuje ruční instalaci. Na skutečném Macu ani linuxovém počítači je zatím nikdo nevyzkoušel:
pokud se něco pokazí, nahlas to na Discordu i se svým logem.

## Jak hrát

1. **Hostitel**: hlavní menu › *Multiplayer* › *Host a game* › *New world* (nebo vyber existující) › *Create*. Přes
   Steam se tví kamarádi už můžou připojit; když chceš někoho pozvat: *Pause › Multiplayer › Invite via Steam*. Přes
   IP sdílej svou **adresu**, **port** (26960) a **kód**, který se zobrazí na obrazovce (najdeš ho i v
   *Pause › Multiplayer*).
   Výběrem světa se otevře **čekárna**: vidíš kód, upravíš nastavení hry, vidíš, kdo je připravený, a jakmile jsou
   všichni uvnitř, klikneš na *Start*. Všichni se načtou zároveň a objeví se vedle tebe.
2. **Připojení přes Steam**: přijmi pozvánku nebo klikni na *Připojit se ke hře* v seznamu přátel na Steamu. Případně
   přes *Multiplayer › Join a game › Steam friends*.
3. **Připojení přes IP**: hlavní menu › *Multiplayer* › *Join a game*, zadej adresu, port a kód (*Paste address and
   code* je vloží najednou). Příště stačí *Recent games*. Dostaneš se do čekárny: klikni na *I'm ready* a počkej, až
   hostitel hru spustí.
4. **Přes internet pomocí IP**: oba použijete stejný program pro virtuální LAN (Radmin VPN, ZeroTier nebo Tailscale)
   a připojující se hráč zadá IP, kterou tento program přidělí hostiteli. Na routeru nepřesměrovávej žádné porty.
   Přes Steam nebo doma na jedné síti není potřeba nic.

## Barva pláště a skiny

Obojí se vybírá v *Pause › Multiplayer › Your Hornet*. Jde o nastavení tvého počítače a všichni ve hře je uvidí na
tvé Hornet.

**Barva pláště.** Každé stisknutí *Cloak color* přepne na další barvu: červená (původní barva ze hry), oranžová,
žlutá, zelená, tyrkysová, modrá, fialová a růžová. *Tone* ji zesvětlí nebo ztmaví. Když máš nasazený skin, barva
obarví i skin; pokud ho chceš vidět tak, jak byl vytvořen, zvol červenou. *Cloak: back to the original color* tě
okamžitě vrátí k červené.

**Skiny.** Mod používá formát spritesheetů z modu Patchwork, takže balíčky vytvořené pro něj fungují bez úprav:

1. Klikni na *Open the skins folder* (je to `<game folder>\BepInEx\plugins\SilksongCoop\Skins`).
2. Vytvoř v ní složku s názvem skinu, například `Skins\MySkin`.
3. Dovnitř dej kompletní spritesheety, jednu složku na každou kolekci spritů, pojmenované `atlas<N>.png`, kde `<N>`
   je číslo materiálu daného sheetu:

   ```
   Skins\MySkin\Knight\atlas0.png ... atlas5.png
   ```

   Zkopíruj všechny složky, které balíček obsahuje: `Knight` (většina Hornet), zbraně erbů (`Hornet CrestWeapon …`)
   a `HUD Cln` (masky a hedvábí). Funguje bez úprav i balíček se složkou `Spritesheets`
   (`Skins\MySkin\Spritesheets\Knight\atlas0.png`), a to i uvnitř vlastních podsložek
   (`Skins\MySkin\plugins\Patchwork\Spritesheets\…`). Změní se jen sheety, které přidáš; zbytek zůstane jako ve hře.
4. Klikej na *Skin*, dokud se neobjeví ten tvůj.

Pokud už máš nainstalovaný Patchwork (`BepInEx\plugins\Patchwork`), jeho sheety se zobrazí jako další skin s názvem
„Patchwork“.

- **Ostatní tvůj skin mít nemusí.** Mod ho pošle jednou při připojení a každý počítač si ho uloží na příště.
- Pokud chceš všechny vidět jako normální Hornet, nastav *Others' skins* na *No*. Mění to jen to, co vidíš ty.
- **Svůj skinovaný HUD vidíš jen ty**: ostatním se neposílá.
- Velikost: libovolná. Ostatní dostanou celý skin, po částech: nejdřív `Knight` (většina Hornet), pak zbytek. Každý
  počítač si ho uloží na disk a zobrazí, co se vejde do jeho grafické karty, tělo jako první; co se nevejde, vypadá
  tam jako normální Hornet. Kompletní Hornet se zbraněmi má asi 61 MB; velmi velkému skinu chvíli trvá, než se k
  ostatním poprvé dostane (asi 2 minuty pro 800 MB na lokální síti, přes internet déle), a přenáší se tak rychle, jak
  to připojení dovolí, aniž by zpomaloval hru. Každý obrázek může mít až 4096×4096. Pokud tlačítko ukazuje
  *(couldn't be read)*, důvod najdeš v `SilksongCoop.log`.

---

## Časté problémy

| Co se děje | Co dělat |
|---|---|
| V menu se nezobrazuje **Multiplayer** | Zkontroluj, že máš hru ve verzi 1.1.33404 (nebo 1.1.33339), a mod přeinstaluj. Na macOS a Linuxu zkontroluj spouštěcí parametry ve Steamu (`./run_bepinex.sh %command%`). Pokud se pořád nezobrazuje, nahlas to na Discordu i se svým `SilksongCoop.log`. |
| Spoluhráč se nemůže připojit | Oba potřebujete **stejnou verzi** modu. Přes IP: správně zadaná adresa, port a kód a přes internet oba ve stejném programu pro virtuální LAN (nebo Steam, kde není potřeba nic). |
| Padá spojení | VPN a slabá Wi-Fi často vypadávají; zkus kabel nebo Steam. Oba logy uvádějí, kdy spojení přestalo docházet a proč. |
| Něco se mezi počítači liší (nepřítel, dveře, předmět) | Mod každých pár sekund porovnává hry a opravuje je podle hostitele. Pokud se to opakuje, pošli oba logy. |
| Lag nebo sekání | Obvyklou příčinou je Wi-Fi a VPN: zkus kabel nebo Steam. Zavři všechno, co hodně vytěžuje procesor nebo grafickou kartu (jiné hry, nahrávání, prohlížeč s přehrávaným videem). `SilksongCoop.log` zaznamenává ping i sekání („The game was stopped…“, „The mod took … ms“): pokud to přetrvává, pošli ho. |
| Ve stejné složce je jiný co-op mod (SSMP, SilklessCoop) | Může se s tímhle modem tlouct. Odstraň ho z `BepInEx\plugins` (instalátor tě upozorní, pokud nějaký najde), nebo měj nainstalovaný jen jeden co-op mod. |
| Zasekl ses | *Pause › Multiplayer › Unstuck* (nebo *Go to them* pro přesun ke spoluhráči). Nejdřív zavře rozhovor, otázku ano/ne nebo jméno, které zůstalo na obrazovce, a vrátí ti ovládání; pokud nic otevřené nezůstalo, přenese tě na poslední bezpečné místo. Pokud ti rozhovor nedovolí dát pauzu, podrž tlačítko pauzy 3 sekundy. |
| Steam hru aktualizoval | S jinou verzí hry se mod sám vypne a hra běží normálně. Počkej na verzi modu pro novou verzi hry. |
| Antivirus maže instalátor | Jde o falešný poplach: instalátor je open source a ke každému vydání je SHA-256, kterým si zip ověříš. |

Problémy se hlásí na **[Discord serveru](https://discord.gg/xAa9xr9P8h)** v kanálu `#bug-reports`. Nejjednodušší
cesta: **Multiplayer › Report a problem** (v hlavním menu nebo v menu pauzy). Otevře server a složku s očištěnou
kopií tvého logu, bez tvé uživatelské složky, tvého uživatelského jména či jména počítače, IP adres a kódů her,
připravenou k přiložení do formuláře. Nic se neodešle, dokud to sám nezveřejníš. Pokud se hra nespustí, log najdeš v
`<game folder>\BepInEx\SilksongCoop.log` (předchozí je `SilksongCoop.prev.log`).

---

## Nastavení hry

Rozhoduje o nich hostitel v *Pause › Multiplayer › Game settings*; ukládají se zvlášť pro každý svět a připojení
hráči je hned vidí, ale nemůžou je měnit. Názvy jsou uvedené anglicky tak, jak je uvidíš v menu, s českým vysvětlením.

| Nastavení | Hodnoty | Výchozí |
|---|---|---|
| Boss health (zdraví bossů) | 1× · 1.25× · 1.5× · 2× · 2.5× · 3× · 4× | 1.5× |
| Enemy health (zdraví nepřátel) | 1× · 1.25× · 1.5× · 2× | 1× |
| Same extra health for the whole party (stejné extra zdraví pro celou skupinu) | Yes · No | Yes |
| Extra health only with a partner in the room (extra zdraví jen se spoluhráčem v místnosti; pokud je předchozí volba No) | Yes · No | Yes |
| Damage taken (přijaté poškození) | 0.5× · 1× · 1.5× · 2× | 1× |
| Revive fallen players (oživování padlých hráčů) | Yes · No | Yes |
| Time to revive (doba oživení) | Like the bind (jako bind) · 2 s · 3 s · 5 s | Like the bind |
| Silk to revive (hedvábí na oživení) | 3 · 6 · 9 · Free | 6 |
| Health on getting up (zdraví po zvednutí) | 1 · 2 · 3 · All | 1 |
| Invulnerable after getting up (nezranitelnost po zvednutí) | 1 · 2 · 3 · 5 s | 2 s |
| Benches revive fallen players (lavičky oživují padlé hráče) | Yes · No | Yes |
| Respawn with the host (oživení u hostitele, když padnou všichni) | Yes · No | Yes |
| Group capture (skupinové zajetí: když jednoho hráče chytí moucha ve Slab, jdou do cely i ostatní z místnosti) | Yes · No | Yes |
| Names · Partner health · Arrows to partners · Notices · Boss bar (jména · zdraví spoluhráčů · šipky ke spoluhráčům · oznámení · lišta bosse) | Yes · No | Yes |
| Enemy bars (lišty zdraví nepřátel) | Yes · No | No |
| Show partners on the map · Show partners' map markers (spoluhráči na mapě · jejich značky na mapě) | Yes · No | Yes |
| Partners on the map without a compass (spoluhráči na mapě i bez kompasu) | Yes · No | No |
| Shared map (sdílená mapa; s No má každý hráč vlastní mapu) | Yes · No | Yes |
| Travel together (společné cestování) | Yes · No | Yes |
| Rosary gifts · Go to a partner · Match the host's level (darování rosaries · přesun ke spoluhráči · dorovnání postupu na úroveň hostitele) | Yes · No | Yes |
| Pause stops the game (pauza zastaví hru; s No tě otevřené menu pauzy v boji neochrání) | Yes · No | No |

Zdraví bossů a nepřátel udává extra zdraví při jednom spoluhráči: každý další spoluhráč přidá stejný díl znovu.
S *Same extra health for the whole party* (výchozí) se počítá každý hráč, ať je kdekoli; pokud to vypneš, počítají
se jen spoluhráči ve tvé místnosti.

---

## Vývoj

Potřebuješ .NET SDK a nainstalovanou hru.

1. Stáhni verzi BepInEx uvedenou v [`tools/bepinex.json`](tools/bepinex.json) z
   [jeho oficiálních vydání](https://github.com/BepInEx/BepInEx/releases).
2. Připrav `lib/` s assembly hry a BepInEx (nic ze hry se do repozitáře nedostane):
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools/setup-dev.ps1 -GamePath "<Silksong folder>" -BepInExZip "<BepInEx zip>"
   ```
   Skript ověří zip podle SHA-256 v `tools/bepinex.json`.
3. Build: `dotnet build src/SilksongCoop/SilksongCoop.csproj -c Release`. Plugin skončí v `out/SilksongCoop`.
4. Síťové testy (bez hry): `dotnet run --project tests/NetTests -c Release`.
5. Balíček pro hráče: `bash tools/package.sh <BepInEx zip>` vytvoří `out/package/SilksongCoop-<version>.zip` a jeho
   SHA-256. Když přidáš i linuxové a macOS vydání BepInEx (`bash tools/package.sh <Windows zip> <Linux zip>
   <macOS zip>`, také zafixovaná v `tools/bepinex.json`), vytvoří i `-Linux.zip` a `-macOS.zip`. Soubory pro tlačítko
   *Update* ve hře (`tools/make-update.py`, jeden manifest pro každý systém) jdou do
   `out/package/SilksongCoop-<version>-update`; každý manifest je podepsaný klíčem pro vydání, který v tomto
   repozitáři není, a mod přijme jen podepsaný manifest.

## Poděkování

- **[Hollow Knight: Silksong](https://hollowknightsilksong.com/)** patří studiu **Team Cherry**. Tento mod je
  neoficiální fanouškovský projekt a s Team Cherry nijak nesouvisí. Repozitář ani balíček neobsahují žádné soubory
  hry.
- **[BepInEx](https://github.com/BepInEx/BepInEx)** (MIT), loader modů, s HarmonyX, MonoMod a Mono.Cecil (MIT)
  a UnityDoorstop (LGPL-2.1); balíček obsahuje jeho oficiální, neupravené vydání a jejich licence v `licenses/`.
- **[BouncyCastle](https://www.bouncycastle.org/)** (MIT) pro šifrování. Úplná upozornění najdeš v
  [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
- Skiny kompatibilní s formátem **Patchwork**.
- **Použití AI:** tento mod byl vyvíjen s pomocí nástrojů umělé inteligence.

---

## Komunita

Přidej se na **[Discord server](https://discord.gg/xAa9xr9P8h)**, kde najdeš pomoc, můžeš nahlásit chyby přes
formulář, najít lidi na hraní a dozvědět se, kdy vyjde nová verze.

## Podpoř projekt

SilksongCoop je zdarma a dělá ho jeden člověk. Pokud se ti líbí a chceš ho podpořit, můžeš mi koupit kafe na
**[Ko-fi](https://ko-fi.com/yesidrobayo)**. Není to povinné: hodně pomůže i hlášení chyb s logem.

## Licence a příspěvky

- Kód SilksongCoop je licencovaný pod **[MIT](LICENSE)**. Poskytuje se **tak, jak je, bez jakékoli záruky**:
  používáš ho na vlastní riziko, a zálohuj si uložené hry.
- **Pull requesty se nepřijímají** (automaticky se zavírají). Chyby a nápady patří na
  [Discord server](https://discord.gg/xAa9xr9P8h); viz [CONTRIBUTING.md](CONTRIBUTING.md).
- Bezpečnostní problémy se hlásí soukromě: [SECURITY.md](SECURITY.md).
