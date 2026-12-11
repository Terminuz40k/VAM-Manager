# Skin Builder

## What it is for
Gather the maps the other tools make for one look in one place: the converted face, torso, limbs and genitals maps, the make-up faces, the make-up and lip detail maps, a merged face detail and the eye maps. Later steps build one VaM skin preset per look from them. For now the tab holds the tray.

## What you need
- A run of a tool that made maps: Convert, Body swap, Cleanup, Brows, or the genitals tile.
- For a merge of layers, or a whole set converted outside the app with vmtex, the folder the job wrote its maps to.

## Steps
1. Run a tool on its own tab. When it is done, press **Send to Skin Builder** under its results. The genitals tile card has its own **Send to Skin Builder** button.
2. To send an earlier run, find it in the tool's **History** and press **Send to Skin Builder** there.
3. For a merge of layers or a set converted with vmtex, open this tab and press **Add from a job folder…**, then choose the folder the job wrote to. A whole set arrives as one group marked Set.
4. Check what each map is in the tray. When the file name didn't say, pick the right kind in the list above the file name.
5. Take out what you don't need with the cross on a map, or **Remove** on a group. **Remove missing** takes out every map whose file is gone.

## A good result
Each send is one group, named after the tool and the look or set it came from, with a thumbnail of every map. Every map shows the right kind: Face D, Torso N, Makeup detail, Lip detail, Eye and so on. A map marked missing was moved, renamed or deleted since it was sent: run the tool again and send it again, or take it out.

## Where the result goes
The tray only points at the files where the tools saved them, in the app's staging folder (VarManagerData, TextureStaging, studio) or in the job's own output folder. Nothing is copied, moved or put into VaM. **Open folder** on a group shows its files. Files only reach VaM through the **Pending** list, where you check them and press **Apply**.
