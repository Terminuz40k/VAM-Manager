# Convert

## What it is for
Turn a DAZ skin made for another figure into a skin VaM can use. It works for skins made for Victoria 4, Genesis 3, Genesis 8, 8.1 and 9, and for a VaM character that uses its own UV set.

## What you need
- A folder with the skin's image files, anywhere on disk. For a whole set, a folder or a .var package. The files are only read, never changed.
- Which figure the skin was made for.
- The DAZ files for that figure. A card at the top of the settings lists them, says which DAZ product each comes with, and where to put it. Press **Open folder**, copy the files in, then press **Check again**.

## Steps
1. On the **Convert the skin in** card at the top, press **Browse…** and choose the folder with the skin's images.
2. Under **Made for**, choose the figure the skin was made for. A choice marked "(missing files)" needs DAZ files first.
3. If you chose "G2F character UVs", also choose the character's UV set under **UV set**.
4. Choose the **Tile size**. 4096 px is a good default. Under it, the settings say what the new files will be named.
5. If several images could be the same map, **Choose the files** shows a picker for each; open **Technical details** to see every source. Choose one there, or choose **Convert all** to make a skin from each. A **Left out** line means the folder also has make-up, lip or eye files: to convert those too, press **Whole set** at the top.
6. For the genitals tile: tick **Also make the genital map** and pick a donor under **Genital map** (refused donors show why and can't be picked). **Make default** makes your pick the default.
7. Press **Convert the skin** and wait. **Cancel** stops the run and keeps nothing.

## A whole set
A set is everything that came with a skin: the plain maps, make-up faces, lip maps, eye maps, bump and specular maps. **Whole set** converts all of it in one run, in this order:

- Press **Whole set** under **Convert** in the settings.
- On the **Convert the skin in** card, press **Browse…** to choose a folder, or **Package…** to choose a .var package.
- Choose **Made for** (and the **UV set** for "G2F character UVs") and the **Tile size**, as above.
- Check **Images and classes**, the first view of the picture. Each image has a small picture, what it was taken for and why (its file name or how it looks), and a picker. Where the class is wrong, choose the right one: for example a make-up face, a lip map, an eye map, or skip for an image that shouldn't be converted. Your change is marked, and **Reset classes** puts every class back.
- **Technical details** lists the skins the run makes (the base skin, one per make-up face or lip map, one per eye map) and what is left out, and why. A lip map on its own is black around the mouth; use the file ending in _face_detail, in the face Detail slot.
- When the set holds two characters who share a body, each gets a skin with their own head. Make-up and lips go on the head with the same name, and the list says which head each one uses. If the second head is the same face with make-up, choose the make-up class for it in **Images and classes**.
- Press **Convert the set**. The results, the review sheets and **Earlier runs** work as for a single skin; the set's own review sheet shows every file with its class, and each row of **Images and classes** says what happened to its file: converted (into which skin) or skipped, and why.

## A good result
The picture shows each new tile; pick a part above it. The skin should fill the islands, with no stretched, blurred or missing parts and no hard edges along the seams. **Light it** shows the normal map lit.

If a tile looks scrambled, the skin was probably made for another figure: choose another one under **Made for** and run again. If a map is missing, check that the folder has it and that its file name says which map it is. Each run is kept under **Earlier runs**, so you can use **Re-run** later.

## Where the result goes
The new skin is saved in the app's staging folder (VarManagerData, TextureStaging, studio, convert). Press **Open folder** to see it. Each new file keeps the name of the image it was made from, with a short code at the end. A normal map also has _N. A map that several skins share, such as the body, is saved once. The file ending in _outputs lists which files belong to which skin; leave it in the folder, because the other tabs read it. Nothing is copied into VaM by this tab. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
