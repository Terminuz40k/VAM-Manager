"""Synthetic test: remap a G8 base skin into the G8.1 layout (same mesh). usage: make_g81.py out_dir res head body arms legs"""
import sys, os, numpy as np, cv2
sys.path.insert(0, '/home/claude/scripts'); import uvset
from convert_lib import bary_raster, pushpull, tris
S8 = '/mnt/user-data/uploads/samples/Starter essentials/Genesis 8/Female/'
out, RES = sys.argv[1], int(sys.argv[2]); os.makedirs(out, exist_ok=True)
head, body, arms, legs = [cv2.imread(f).astype(np.float32) for f in sys.argv[3:7]]
G8SRC = {0: head, 1: body, 2: legs, 3: arms}
g, V, mats, polys = uvset.load_mesh(S8 + 'Genesis8Female.dsf')
buv, bc = uvset.load_uv(S8 + 'UV Sets/DAZ 3D/Base/Base Female.dsf', polys)
nuv, nc = uvset.load_uv('/mnt/user-data/uploads/samples/Starter essentials/Genesis 8.1/Female 8_1/UV Sets/DAZ 3D/Base/Base 8.1 Female.dsf', polys)
SK = ['Torso', 'Face', 'Lips', 'Ears', 'EyeSocket', 'Legs', 'Arms', 'Fingernails', 'Toenails']
for tile in range(5):
    su = np.zeros((RES, RES), np.float32); sv = su.copy(); st = np.full((RES, RES), -1, np.int16)
    for pi, pl in enumerate(polys):
        if mats[pl[1]] not in SK: continue
        for t in tris(list(range(len(pl) - 2))):
            n = nuv[[nc[pi][k] for k in t]]
            if int(np.floor(n[:, 0].mean())) != tile: continue
            T = n.copy(); T[:, 0] -= tile; B = buv[[bc[pi][k] for k in t]]; bt = int(np.floor(B[:, 0].mean()))
            for _, ys, xs, b in bary_raster(T[None], RES):
                uv = b @ B; su[ys, xs], sv[ys, xs], st[ys, xs] = uv[:, 0] - bt, uv[:, 1], bt
    img = np.zeros((RES, RES, 3), np.float32)
    for bt, tex in G8SRC.items():
        m = st == bt
        if not m.any(): continue
        h, w = tex.shape[:2]
        s = cv2.remap(tex, (su * w - 0.5), ((1 - sv) * h - 0.5), cv2.INTER_CUBIC, borderMode=cv2.BORDER_REFLECT); img[m] = s[m]
    cv2.imwrite(f'{out}/G81_100{tile+1}.png', np.clip(pushpull(img, st >= 0), 0, 255).astype(np.uint8)); print('tile', tile + 1, int((st >= 0).sum()))
