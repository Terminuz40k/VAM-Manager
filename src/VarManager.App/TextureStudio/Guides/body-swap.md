# Body swap

## What it is for
Give a look a new body skin while it keeps its own face. The body comes from another skin set, and the skin tone is matched so the face and the body look like one person.

## What you need
- A look whose face you want to keep. Pick it in the **Look** list.
- A body set with torso, limbs and genitals maps. Pick it in the **Body set** list.
- Both need diffuse maps. Normal, specular and gloss maps are used when both have them.
- The DAZ files for the Genesis 2 female figure. The card at the top of the tab says if they are found. If not, press **Open DAZ files folder**, copy the files in, then press **Check again**.

## Steps
1. Pick the look in the **Look** list, then the body set in the **Body set** list.
2. Leave **Tone match** and **Neck seam** ticked. Tone match matches the skin colour. Neck seam hides the line where the face meets the neck.
3. Choose **Body to the face's tone** (the usual choice) or **Face to the body's tone**.
4. Leave the mode on **Global**. Try **Spatial** if the look has tan lines or blush on the body that you want to keep.
5. Move **Strength** to choose how fully the tone is matched, and **Face share** to choose how much of the neck correction the face takes.
6. Under **Nipples and genitals**, choose their colour. **Natural** gives them the soft pink of real pale skin, **Vibrant pink** a stronger one, **Like the look's own** copies the look's colours, and **As the skin** lets them get paler with the skin. This works when the body becomes much paler; otherwise they keep their colour.
7. Under **Skin material**, choose **Look's specular and gloss** or **Body set's specular and gloss**.
8. Check the **Sources** list. If something is missing, a warning under it says what.
9. For the genitals tile: under **Genitals tile**, tick **Build the genitals tile after each run** and pick a donor in the list (refused donors show why and can't be picked). Your pick is kept for this look; **Make default** makes it the default for every look. The tile gets the colour you chose under **Nipples and genitals** for that run; with **Like the look's own** it gets **Natural**, because it comes from the donor.
10. Press **Run** and wait. **Cancel** stops the run and keeps nothing.

## A good result
The **Review sheet** shows the neck before and after: after, there is no visible line or colour step at the neck. In the **Preview**, choose **Before / after** and drag the split across the skin, or **Seam strip** to see the whole neck band.

If the body is too pale, too dark or too red, lower **Strength** and run again. If the nipples or genitals look too grey or too strong, pick another colour under **Nipples and genitals**. If you still see a line at the neck, try the other direction, or move **Face share**. Each run is kept in **History**, so you can compare and use **Re-run** later.

## Where the result goes
The new maps are saved in the app's staging folder (VarManagerData, TextureStaging, studio, body-swap). Press **Open folder** to see them. Nothing is copied into VaM by this tab. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
