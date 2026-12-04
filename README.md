# Mod Closet 2

Your [Penumbra](https://github.com/xivdev/Penumbra) mods as a closet. Mod Closet 2 is a Dalamud plugin for
FINAL FANTASY XIV that sorts your mods onto shelves by what they are on you (tops, shoes, earrings, tails, nails…),
lets you try one on with a click, and keeps it only when you say so.

> **Status: test build (0.8.1).** It has been used on one large mod library. Expect rough edges, and please report them.

## What it does

- **Shelves by piece.** The closet looks inside each mod and works out what it is on the body, also when a jacket is
  worn through the ring slot. A mod it is unsure about waits under "To sort"; drag a card to another shelf and the
  closet remembers.
- **Try on, Keep, Put back.** A click tries a mod on over your look. Keep makes it stay, Put back ends the try, Undo
  takes the last step back. Nothing is kept until you say so.
- **Moving is locked.** The lock beside Undo stops a mod from being dragged onto a wrong shelf by accident; click it
  to drag mods freely. Move to… in a card's menu always works.
- **Options and colours beside the closet.** Click a mod and a panel opens next to the closet with its colours and
  every option laid out, so you can pick the right face, tail or size before you keep it. Drag it away to place it
  anywhere.
- **Bodies, skin and makeup apart.** Body mods, skin textures, face sculpts and makeup each have their own shelf; a
  skin goes over the body you wear and makeup over the sculpt.
- **Which slot a mod uses.** Every card names the game slot it is worn through, marked when it is unusual (a jacket
  in the wrist slot), and a slot filter shows only the mods of one slot
  (the right and the left ring slot apart).
- **Body and race filters.** Show only the mods made for your body (Rue, YAB, Bibo+, TBSE…) or for your race.
- **Options at a glance.** A card whose mod has options to set (sleeves, length, a face number…) says so, and
  shows which ones when you point at it.
- **Rings for either hand.** Rings sit on a right and a left shelf. A ring made for one hand can be copied into a mod
  of your own that is worn through the other ring slot, to free up a slot.
- **A photo on every card.** The closet draws a picture of each piece itself, in the background: clothes, jewellery,
  hair, tails, makeup and skin, on a dummy made from the game's own head and body. Nothing is put on your character.
- **Outfit colours.** Recolour what you wear: one area, a whole piece in one step, or the whole outfit.
- **Looks.** What you wear together is saved as a look by itself, or with Save look under a name of your own.
  A look's sheet lets you choose, piece by piece, what it keeps: clothes, jewellery, weapons, your skin, hair,
  eye and lip colours, whether the weapon and hat show, and it can put itself on when you switch gearset or job,
  or become a Glamourer design.
- **New look.** The plus beside Save look walks you through a character step by step: the basics (gender, clan,
  face, height, the colours of skin, hair, eyes and lips), hair, body, skin, face, makeup, then ears, tail and nails,
  and clothes for the slots that are still empty. Every pick shows on you at once; skin and makeup can be several at a
  time, in an order you set. Finish keeps it all as one step and saves the look as a Glamourer design that turns its
  own mods on and your other body, skin, face and makeup mods off, so two looks never mix (for Glamourer to switch the
  mods with a design, turn on "Always Apply Associated Mods" in its settings). Cancel puts everything back.
  The basics also have face paint and the facial features. While you pick, a line above the bar says what does not go
  together (a skin for another body, makeup for another face, a layer that is covered whole), "Show before" shows your
  character as it was for a moment, and on Clothes "Propose clothes" fills the empty slots from your own clothes (by
  maker, names and body; the closet does not know a mod's colours beyond what its name says). "Save draft" keeps a look
  for later. "My looks" lists drafts and finished looks: wear one, change it, copy it, share it as a look pack (a
  small text that names its mods; it holds no mod files), or pick jobs and seasons it is put on for by itself.
- **Weapons.** Main hand and Off hand shelves; a tried weapon goes in your hand when your job can hold it.
- **On you.** Point at a part of your character to flip through that shelf.
- **Fit on your body.** The panel of a top, gloves, legs or shoes checks how the piece sits on the body you wear (your
  body mod, as Penumbra uses it): where your body shows through, where there is a hole or gap, and seams that stand
  off. Nothing is changed by the check. It looks at the standing pose the model is made in; "Check in your pose"
  checks it again in the pose your character stands in right now (an emote, a /gpose pose), with your body in the
  same pose.
- **Fix and port the fit.** From the same panel, "Fix automatically" pushes the piece out where your body shows
  through and pulls seams onto the body; or port it from the body it was made for (each size of your installed body
  mods, such as Rue S, M or L) to the body you wear. You see how it fits after the change before anything is written,
  and "Save as a new mod" saves it beside the original, which stays as it is. "Fill holes" closes small holes in the
  piece where the check finds a gap under them (openings the body goes through, like a sleeve's end, stay open).
- **Open in Blender.** The same panel opens the piece in Blender with your body beside it (Blender is found where it
  is usually installed, or set with `/closet2 blender <path of blender.exe>`). Move points or delete faces there, press
  "Send back to Mod Closet" in the Mod Closet tab of Blender's sidebar, and the panel shows how it fits now, ready to
  save as a new mod. New faces come back too; their new points take the UVs and weights of the nearest old point.
- **See it in 3D.** "Show it in 3D" draws the piece on your body, turned in 45 degree steps: red where your body shows
  through, blue where the cloth stands far off. Ports learn from mods you own that offer a piece in two sizes, and
  cloth that hangs from the game's physics bones (skirts, coat tails) is only a warning, since the game's physics
  usually pushes it off.
- **Make it its own mod.** Copy one piece out of a big mod into a new mod of its own. The mod it comes from is not
  changed.
- **Only things to wear.** Animations, effects, sounds and other files that are nothing to wear are hidden; a switch in
  Settings shows them on Everything else.
- **Three shapes.** A wide window, a slim one, and On you. English and German.

## Requirements

- [Dalamud](https://github.com/goatcorp/Dalamud) (through XIVLauncher), API level 15
- [Penumbra](https://github.com/xivdev/Penumbra) and [Glamourer](https://github.com/Ottermandias/Glamourer),
  installed and enabled

## Install

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add `https://raw.githubusercontent.com/Coasted-create/ModCloset2/main/repo.json`, tick it, and save.
3. Open `/xlplugins`, search for **Mod Closet 2**, and install it.

## Use

`/closet2` opens the closet. The first start reads all your mods in the background; with a large library that takes
about half a minute.

- Keep turns mods on or off in your Penumbra collection, as if you had done it there by hand.
- Photos come by themselves: the shelf you look at first, the rest while the closet is open. They are kept in the
  plugin's own folder. Settings → "Photos of your pieces" switches them off.
- `/closet2 rescan` reads your mods again. `/closet2 debug` opens a plain fallback window.

## Credits and licence

Apache-2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). Mod Closet 2 is not affiliated with Penumbra, Glamourer,
Dalamud or SQUARE ENIX. FINAL FANTASY XIV © SQUARE ENIX CO., LTD.
