ITEM MARKERS FOR MEITOU (4.2.0)

A C# mod inspired by Item Markers (QoL) by LEOPARD. It contains none of that mod's code or art.

REQUIREMENTS

It needs the newest Meitou with code mods allowed (built and tested on 0.30.3-nightly.20261215; its checks also pass on 0.30.2). Older versions are not supported. Markers show with both UI themes, the classic one and Meitou's own. It does not work in original Kenshi or RE_Kenshi. If a later Meitou changes how item cells are drawn, the mod turns itself off with one line in the log until it is updated.

WHAT IT SHOWS

- The grade of weapons, covered armour, crossbows and prosthetic limbs, in inventory, loot, trade, storage, container, furnace and crafting bench windows.
- A background gradient in one colour, behind the item.
- A shape for each grade, so colour is not the only clue: 0 Prototype open sides, 1 Shoddy square, 2 Standard rounded, 3 High cut corners, 4 Specialist stepped corners and a double line, 5 Masterwork scooped corners with gems and a double line. Grades 0 and 1 are hidden until you lower Minimum grade.
- Stars or a number in the bottom-left corner.
- What a blueprint teaches, as an icon in its bottom-right corner, each with its own shape and colour: a red sword for weapons, a pale blue breastplate for armour and backpacks, a purple crossbow, a teal cog for robotic limbs, a green house for buildings, and a crate for other items. Each blueprint also gets a frame in that colour, so a row of blueprints is easy to count and sort at a glance.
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
- Works with NUE (Native UI Enhancement).
- Grade profiles go in the grades folder beside ItemMarkers.dll and are read when the game starts. The example is turned off: rename a copy to .json and replace its example ids. Bad files are skipped.

Source files are included in this package.
