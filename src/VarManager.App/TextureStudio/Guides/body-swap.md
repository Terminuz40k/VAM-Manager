# Body swap

## What it is for
Give a look a new body skin while it keeps its own face. The body comes from another skin set, and the skin tone is matched so the face and the body look like one person.

## What you need
- A look whose face you want to keep. It is the top card, **Keep the face of**; press **Change…** to pick another.
- A body set with torso, limbs and genitals maps. It is the second card, **Use the body of**.
- Both need diffuse maps. Normal, specular and gloss maps are used when both have them.
- The DAZ files for the Genesis 2 female figure. A card at the top of the settings says if they are found. If not, press **Open DAZ files folder**, copy the files in, then press **Check again**.

## Steps
1. Pick the look in **Keep the face of**, then the body set in **Use the body of**.
2. Leave **Match the skin tone** and **Smooth the border at the neck** ticked. The first matches the skin colour; the second hides the line where the face meets the neck.
3. Under **Change the tone of**, choose **The body** (the usual choice) or **The face**.
4. Leave **Match** on **Overall**. Try **Area by area** if the look has tan lines or blush on the body that you want to keep.
5. Move **Strength** to choose how fully the tone is matched, and **How much the face adapts** to choose how much of the neck correction the face takes.
6. Under **Nipples and genitals**, choose their colour. **Natural** gives them the soft pink of real pale skin, **Vibrant pink** a stronger one, **Like the look's own** copies the look's colours, and **As the skin** lets them get paler with the skin. This works when the body becomes much paler; otherwise they keep their colour.
7. Under **Shine of the skin from**, choose **The look** or **The body**.
8. Open **Technical details** to see the sources. If something is missing, a warning there says what.
9. For the genitals tile: tick **Also make the genital map** (under **Genital map**) and pick a donor in **Genital map** (refused donors show why and can't be picked). Your pick is kept for this look; **Make default** makes it the default for every look. The tile gets the colour you chose under **Nipples and genitals** for that run; with **Like the look's own** it gets **Natural**, because it comes from the donor.
10. Press **Swap the body** and wait. **Cancel** stops the run and keeps nothing. When it is done, the orange button becomes **Send to Skin Builder**.

## A good result
The picture shows the neck before and after: after, there is no visible line or colour step at the neck. Pick **Neck border** under the picture to see the whole neck band, or use the slider on the before and after view to compare.

If the body is too pale, too dark or too red, lower **Strength** and run again. If the nipples or genitals look too grey or too strong, pick another colour under **Nipples and genitals**. If you still see a line at the neck, try the other direction, or move **How much the face adapts**. Each run is kept under **Earlier runs**, so you can compare later.

## Where the result goes
The new maps are saved in the app's staging folder (VarManagerData, TextureStaging, studio, body-swap). Press **Open folder** to see them. Nothing is copied into VaM by this tab. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
