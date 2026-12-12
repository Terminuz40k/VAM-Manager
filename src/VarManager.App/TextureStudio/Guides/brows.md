# Brows

## What it is for
Take the eyebrow bumps out of a look's face, or replace them with new brow hairs. It works on the face normal map, the map that makes the skin catch the light. Use it when the skin's own brows clash with brows you add in VaM.

## What you need
- A look with a face diffuse map. Only looks that have one are listed when you press **Change…**; the list says how many are left out.
- A face normal map, for removing or regrowing the brows. The painted colour of the brows stays as it is.
- The DAZ files for the Genesis 2 female figure. A card at the top of the settings says if they are found. If not, press **Open DAZ files folder**, copy the files in, then press **Check again**.

## Steps
1. Pick the look with **Change…** on the **Work on the face of** card.
2. Under **What to do**, choose **Find the brows**, then press **Run: find the brows**. The brows are outlined in **Brows found**; pick **Hair flow** under the picture to see which way the hairs grow.
3. Check that the outline covers both brows and nothing else.
4. Choose **Remove the brows**, or **Remove and regrow** for new hairs.
5. Press **Run: remove the brows** or **Run: remove and regrow**. **Cancel** stops the run and keeps nothing.

## A good result
The picture zooms on the brows and shows the face **Before / after**, and lit with **Light it**. After a remove, the brow area is smooth skin and the brow ridge is still there. After a regrow, the new hairs follow the direction of the old ones.

If the outline misses part of a brow or covers too much, the remove will too. Check the look's face maps, or try another look. Each run is kept under **Earlier runs**, so you can compare later.

## Where the result goes
The new face normal map is saved in the app's staging folder (VarManagerData, TextureStaging, studio, brows). Press **Open folder** to see it. Nothing is copied into VaM by this tab. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
