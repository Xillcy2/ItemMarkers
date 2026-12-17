ITEM MARKERS FOR MEITOU (4.3.2)

A C# mod inspired by Item Markers (QoL) by LEOPARD. It contains none of that mod's code or art.

REQUIREMENTS

It needs the newest Meitou with code mods allowed (built and tested on 0.33.0). Older versions are not supported. Markers show with both UI themes, the classic one and Meitou's own. It does not work in original Kenshi or RE_Kenshi. If a later Meitou changes how item cells are drawn, the mod turns itself off with one line in the log until it is updated.

WHAT IT SHOWS

- The grade of weapons, covered armour, crossbows and prosthetic limbs, in inventory, loot, trade, storage, container, furnace and crafting bench windows.
- A background gradient in one colour, behind the item.
- A shape for each grade, so colour is not the only clue: 0 Prototype open sides, 1 Shoddy square, 2 Standard rounded, 3 High cut corners, 4 Specialist stepped corners and a double line, 5 Masterwork scooped corners with gems and a double line. Grades 0 and 1 are hidden until you lower Minimum grade.
- Stars or a number in the bottom-left corner.
- What a blueprint teaches. The colour of the frame and icon is its family: red weapons, green armour, pale blue gear (crossbows and backpacks, on the game's yellow paper), teal robotic limbs, orange buildings, cream supplies. The blueprint keeps the game's own paper. The icon in the bottom-right corner is the exact kind: sword, breastplate, crossbow, backpack, cog; for buildings a house (homes, furniture, tents), tower (walls and defences), lightning (power and lights), sprout (farming and food), pickaxe (mining) or anvil (crafting, storage, training); for supplies a cross (medicine), bowl (food), bolts (ammunition) or crate (parts). A row of blueprints is easy to count and sort at a glance.
- Badges in the top-right corner: a red triangle for stolen, U faction uniform, K blueprint you know, M map whose places you have all found, B stock that reverses a sale, S your item that reverses a purchase (B and S only during the open trade). Badges that do not fit become one +N badge.

SETTINGS (Settings, then Mods; changes show at once)

- Item markers, Storage and machines, Item grades: on or off
- Background: Rising light, Diagonal, Glowing edge or None
- Outline: Full, Corners, Classic or None. Classic is a plain square, so only its colour shows the grade.
- Grade mark: Stars, Number or None
- Grade colours: Kenshi, Classic RPG, Game tooltip or High contrast
- Blueprint kinds: Icon and frame, Icon only, or Off
- Minimum grade, each badge, marker size and marker opacity

Updating from version 3: the old Style and Stars settings are gone, so everyone starts with the new look. Other saved settings are kept.

The shapes were checked without colour, and High contrast was checked with colour-blindness simulations.

GOOD TO KNOW

- It only reads the game. Items, ownership, stats, saves and trades are unchanged.
- Maps that can reveal random places stay unmarked until you have found every place they could reveal.
- An item being dragged is not marked.
- Without ItemMarkers_Atlas.png, or with the wrong version of it, the mod draws plain frames instead.
- Works with NUE (Native UI Enhancement), including NUE 2.0: marks show in its inventory, trade, loot and storage windows (trade, loot and storage since 4.3.2).
- The Meitou launcher 1.26.2 may list code mods made for the newest game as "Will not load" when they load fine. Since 4.3.2 this mod is not listed that way.
- Grade profiles go in the grades folder beside ItemMarkers.dll and are read when the game starts. The example is turned off: rename a copy to .json and replace its example ids. Bad files are skipped.

Source files are included in this package.
