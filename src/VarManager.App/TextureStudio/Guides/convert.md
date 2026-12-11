# Convert

## What it is for
Turn a DAZ skin made for another figure into a skin VaM can use. It works for skins made for Victoria 4, Genesis 3, Genesis 8, 8.1 and 9, and for a VaM character that uses its own UV set.

## What you need
- A folder with the skin's image files, anywhere on disk. The files are only read, never changed.
- Which figure the skin was made for.
- The DAZ files for that figure. The card at the top of the tab lists them, says which DAZ product each comes with, and where to put it. Press **Open DAZ files folder**, copy the files in, then press **Check again**.

## Steps
1. Next to **Skin folder**, press **Browse…** and choose the folder with the skin's images.
2. Under **Made for**, choose the figure the skin was made for. A choice marked "(missing files)" needs DAZ files first.
3. If you chose "G2F character UVs", also choose the character's UV set under **UV set**.
4. Choose the **Tile size**. 4096 px is a good default. The **Output name** shows what the new skin will be called.
5. Check the **Sources** list. When several images could be the same map, choose one there, or choose **Convert all** to make a skin from each.
6. For the genitals tile: under **Genitals tile**, tick **Build the genitals tile after each run** and pick a donor in the list (refused donors show why and can't be picked). **Make default** makes your pick the default.
7. Press **Run** and wait. **Cancel** stops the run and keeps nothing.

## A good result
The **Review sheet** shows each new tile with its UV islands, and the normal map lit. The skin should fill the islands, with no stretched, blurred or missing parts and no hard edges along the seams. The **Preview** shows the new tiles up close.

If a tile looks scrambled, the skin was probably made for another figure: choose another one under **Made for** and run again. If a map is missing, check that the folder has it and that its file name says which map it is. Each run is kept in **History**, so you can use **Re-run** later.

## Where the result goes
The new skin is saved in the app's staging folder (VarManagerData, TextureStaging, studio, convert). Press **Open folder** to see it. Nothing is copied into VaM by this tab. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
