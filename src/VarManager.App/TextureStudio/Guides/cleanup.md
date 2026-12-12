# Cleanup

## What it is for
Remove blemishes, moles, scars and pubic hair from one part of a look's skin. The diffuse, normal, specular and gloss maps are cleaned together, so the spots don't come back in the light.

## What you need
- A look with the skin maps you want to clean. Pick it in the **Look** list.
- At least a diffuse map for the part you clean. The other maps are cleaned too when the look has them.
- The DAZ files for the Genesis 2 female figure. The card at the top of the tab says if they are found. If not, press **Open DAZ files folder**, copy the files in, then press **Check again**.
- To clean the genitals map: a look that has one, the genitals UV template in the DAZ files folder, and the VaM folder set in Settings. The tab says so if something is missing.

## Steps
1. Pick the look in the **Look** list.
2. Choose the part to clean: **Face**, **Torso**, **Limbs** or **Genitals**. Genitals is greyed out when the look has no genitals map; VaM then makes the genitals from the torso. If hair runs from the torso onto the genitals map, clean both parts, in any order.
3. Press **Find spots**. Nothing is changed yet: the spots are only marked on the tile.
4. Look at each spot. Click a spot on the tile, or untick it in the list, to keep it as it is. **Tick all** and **Untick all** do every spot at once.
5. Move **Sensitivity** to the left to find only clear blemishes, or to the right to find fainter spots too.
6. To mark areas by hand, choose a brush and paint on the tile: **Fix** for things to clean, **Protect** for things to keep (a tattoo or a beauty mark), **Hair** for hair to remove, **Donor area** for where clean skin may be taken from. **Eraser** rubs paint out. Set the brush with **Size**. **Mirror** copies your painting to the other side of the body.
7. On the torso, for the genitals tile: under **Genitals tile**, tick **Build the genitals tile after each run** and pick a donor in the list (refused donors show why and can't be picked). The tile is built again from the cleaned torso after each clean. If a **Body swap** run in **History** made that torso, the tile gets the same colour under **Nipples and genitals**; otherwise its colour follows the skin.
8. Press **Clean**. **Cancel** stops the run and keeps nothing.

## A good result
The **Review sheet** shows the tile before and after: the spots are gone and the skin around them looks the same as before, with no smudges or flat patches. Use the **Preview** with **Before / after** and **Relit** to check the skin up close.

If a spot was missed, paint it with **Fix** and press **Clean** again. On the genitals map the labia, the inner skin and the anus are left alone; to clean there, paint over them with **Fix** or **Hair**.

If something was removed that should stay, untick it, or paint it with **Protect**. **Reset** clears everything on this tile and starts again; **Undo reset** puts it back.

## The list below
**Changes on this tile** lists everything the next clean will change. You can switch each entry off, hide it on the tile, remove it, or click it to find it on the tile.

## Where the result goes
The cleaned maps are saved in the app's staging folder (VarManagerData, TextureStaging, studio, cleanup). Press **Open folder** to see them. Nothing is copied into VaM by this tab. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
