# Skin Builder

## What it is for
Gather the maps the other tools make for one look in one place, and see the skin on the body: the converted face, torso, limbs and genitals maps, the make-up faces, the make-up and lip detail maps, a merged face detail and the eye maps. Then put them together as one VaM skin preset: which map goes in which slot, the character it is for, and the skin sliders. Saving the preset comes in a later version.

## What you need
- A run of a tool that made maps: Convert, Body swap, Cleanup, Brows, or the genitals tile.
- For a merge of layers, or a whole set converted outside the app with vmtex, the folder the job wrote its maps to.
- To choose between all of VaM's characters: the Var Manager plugin loaded on a Person in VaM once, then Refresh here. Until then only VaM's default character is listed.

## Steps
1. Run a tool on its own tab. When it is done, press **Send to Skin Builder** under its results. The genitals tile card has its own **Send to Skin Builder** button.
2. To send an earlier run, find it in the tool's **History** and press **Send to Skin Builder** there.
3. For a merge of layers or a set converted with vmtex, open this tab, open **Sent from the other tabs** under the slots and press **Add from a job folder…**, then choose the folder the job wrote to. A whole set arrives as one group marked Set.
4. Check what each map is in **Sent from the other tabs**. When the file name didn't say, pick the right kind in the list under the picture.
5. Look at the slots on the left. A converted skin fills them by itself when the grid is empty, or when you haven't changed it. To use another group's maps, press **Fill grid** on that group. **More maps** shows the Detail and Decal slots; it opens by itself when one of them has a map.
6. To change one slot, drag a map from **Sent from the other tabs** onto it (the column scrolls when you drag near its top or bottom edge), or press the slot: its menu lists the sent maps for it, such as the make-up faces, and **Pick a file…**. **Empty this slot**, or the Delete key, takes the map out. **Empty the grid** starts over.
7. Check the **Character** at the top. The list holds the characters that fit the maps. A warning means the skin won't line up with the body: press one of the names under it, or change the slots it names.
8. Look at the picture on the right. It shows the skin on the body as you change the slots, the character and the sliders; it is only an approximation, the real check is in VaM. Press **Face**, **Torso** or **Limbs** above the picture, or **Body** in the toolbar, to look at that part; drag the picture to turn the figure and use the wheel to come closer. Under the picture the bar says how much is filled, such as "6 of 24 maps, for Female 3", and what is missing or wrong.
9. Open **Genitals blend** under the slots. Leave it as it is when the genitals tile is in its slots: VaM's own blend is off then. With empty genitals slots, tick the color blend to let VaM color them to match the torso.
10. Open **Skin sliders** and set them. They have the names VaM uses. Drag a slider or type a number: a number outside VaM's usual span is kept as you typed it. Press a color to open its picker. Double-click a slider, or press the arrow beside it, to put that one back.
11. Pick a **Profile** to set every slider at once, for example Kayla. **Save as new…** keeps your own settings under a name; **Save changes** writes them over your own profile. The two built-in profiles can't be changed.
12. Press **Attach this profile to the set** when the profile suits the maps in the slots. It then loads by itself each time that set fills the slots. If you had changed the sliders yourself, your changes stay, and **Load the set's profile** appears.
13. Take out what you don't need with the cross on a map, or **Remove** on a group. **Remove missing** takes out every map whose file is gone.

## A good result
The face, torso and limbs rows have a Diffuse map, the line under the character says it uses the same UV set as the maps, the picture shows the skin on the body, and no slot shows a warning sign. The sliders show the profile you want, or say they are changed. Empty slots are fine: VaM shows the character's own map there.

Each send is one group in **Sent from the other tabs**, named after the tool and the look or set it came from, with a thumbnail of every map. Every map shows the right kind: Face D, Torso N, Makeup detail, Lip detail, Eye and so on. A map marked missing was moved, renamed or deleted since it was sent: run the tool again and send it again, or take it out.

## Where the result goes
The tray and the slots only point at the files where the tools saved them, in the app's staging folder (VarManagerData, TextureStaging, studio) or in the job's own output folder. Nothing is copied, moved or put into VaM, and your choices and slider profiles are still here the next time you start the app. **Open folder** on a group shows its files. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
