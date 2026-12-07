"""Second hop: G8 base layout -> another UV layout on the G8F mesh (G9 via Cayman kit, or G8.1).
usage: chain_g8.py <suv_dir from a g3-route run> <out_dir> <res> <tex_head> <tex_body> <tex_arms> <tex_legs>
Reads <suv_dir>/<tile>_suv.npy = per G2F texel (u, v, g3tile) in G8/G3 base layout.
"""
import sys, os, numpy as np, cv2
sys.path.insert(0, '/home/claude/scripts')
import dsf, uvset
from convert_lib import bary_raster, pushpull, tris

S8 = '/mnt/user-data/uploads/samples/Starter essentials/Genesis 8/Female/'
K = '/home/claude/kits/g9g8/kit/Content/data/'
GD = K + 'Cayman/Genesis 9 UVs for Genesis 8/Genesis 9 UVs - Geografts/'
suv_dir, out, RES = sys.argv[1], sys.argv[2], int(sys.argv[3])
MODE = os.environ.get('MODE', 'g9')
src = [cv2.imread(f).astype(np.float32) for f in sys.argv[4:]]
os.makedirs(out, exist_ok=True)
LR = 4096                                        # lookup resolution per G8 tile
G3_TO_UDIM = {0: 0, 1: 1, 2: 3, 3: 2}            # head, body, arms, legs -> G8 UDIM tile
G9T = {'Face': 0, 'Lips': 0, 'Ears': 0, 'EyeSocket': 0, 'Head': 0, 'Torso': 1, 'Body': 1,
       'Arms': 2, 'Fingernails': 2, 'Legs': 3, 'Toenails': 3}

g, V, mats, polys = uvset.load_mesh(S8 + 'Genesis8Female.dsf')
buv, bc = uvset.load_uv(S8 + 'UV Sets/DAZ 3D/Base/Base Female.dsf', polys)
nuv, nc = uvset.load_uv(K + 'DAZ 3D/Genesis 8/Female/UV Sets/Cayman/Genesis 9 UVs for Genesis 8/Genesis 9.dsf', polys)
gg, gV, gm, gp = uvset.load_mesh(GD + 'Geograft_G8F_BASE_1144.dsf')
gbuv, gbc = uvset.load_uv(GD + 'UV Sets/Cayman/Base/default.dsf', gp)
gnuv, gnc = uvset.load_uv(GD + 'UV Sets/Cayman/Base/Genesis 9.dsf', gp)
hidden = set(gg['graft']['hidden_polys']['values'])

# triangle list: G8 layout uv (3,2), new layout uv (3,2), new tile
TB, TN, TT = [], [], []
def add(bu, nu, tile):
    TB.append(bu); TN.append(nu); TT.append(tile)
if MODE == 'g81':   # same mesh, UDIM layout: 1001 face, 1002 head, 1003 body, 1004 legs, 1005 arms
    hidden = set(); gp = []
    nuv, nc = uvset.load_uv('/mnt/user-data/uploads/samples/Starter essentials/Genesis 8.1/Female 8_1/UV Sets/DAZ 3D/Base/Base 8.1 Female.dsf', polys)
    for pi, pl in enumerate(polys):
        if mats[pl[1]] not in G9T: continue
        for t in tris(list(range(len(pl) - 2))):
            n = nuv[[nc[pi][k] for k in t]].copy(); tile = int(np.floor(n[:, 0].mean()))
            if tile > 4: continue
            n[:, 0] -= tile
            add(buv[[bc[pi][k] for k in t]], n, tile)
for pi, pl in enumerate(polys if MODE == 'g9' else []):
    m = mats[pl[1]]
    if pi in hidden or m not in G9T: continue
    for t in tris(list(range(len(pl) - 2))):
        add(buv[[bc[pi][k] for k in t]], nuv[[nc[pi][k] for k in t]], G9T[m])
for pi, pl in enumerate(gp):
    m = gm[pl[1]]
    if m not in G9T: continue
    for t in tris(list(range(len(pl) - 2))):
        add(gbuv[[gbc[pi][k] for k in t]], gnuv[[gnc[pi][k] for k in t]], G9T[m])
TB, TN, TT = np.array(TB), np.array(TN), np.array(TT)
udim = np.floor(TB[:, :, 0].mean(1)).astype(int)
print('lookup triangles', len(TB), 'per G8 tile', np.bincount(udim))

# inverse lookup: per G8 UDIM tile, which triangle covers each texel
look = {}
for t in range(4):
    img = np.full((LR, LR), -1, np.int32)
    ids = np.where(udim == t)[0]
    T = TB[ids].copy(); T[:, :, 0] -= t
    for i, ys, xs, _ in bary_raster(T, LR):
        img[ys, xs] = ids[i]
    # dilate ids a few texels so queries on island edges still find a triangle
    for _ in range(3):
        m = img < 0
        if not m.any(): break
        d = cv2.dilate(img.astype(np.float32), np.ones((3, 3), np.uint8)).astype(np.int32)
        img[m] = d[m]
    look[t] = img

# pad new-layout source maps inside their islands
for si in range(len(src)):
    h, w = src[si].shape[:2]; mask = np.zeros((h, w), bool)
    for _, ys, xs, _ in bary_raster(TN[TT == si], w):
        mask[ys, xs] = True
    src[si] = pushpull(src[si], cv2.dilate(mask.astype(np.uint8), np.ones((3, 3), np.uint8)).astype(bool))

for tile in ['face', 'torso', 'limbs']:
    a = np.load(f'{suv_dir}/{tile}_suv.npy')
    if a.shape[0] != RES: raise SystemExit('suv resolution mismatch')
    cov = a[..., 2] >= 0
    u, v, g3 = a[..., 0][cov], a[..., 1][cov], a[..., 2][cov].astype(int)
    ut = np.vectorize(G3_TO_UDIM.get)(g3)
    px = np.clip((u * LR).astype(int), 0, LR - 1); py = np.clip(((1 - v) * LR).astype(int), 0, LR - 1)
    tri = np.full(len(u), -1)
    for t in range(4):
        m = ut == t
        tri[m] = look[t][py[m], px[m]]
    ok = tri >= 0
    print(tile, 'texels', len(u), 'no G8 triangle found:', int((~ok).sum()))
    # exact barycentric of the query inside its triangle (G8 layout)
    q = np.stack([u + ut, v], -1)[ok]; A, B, C = TB[tri[ok], 0], TB[tri[ok], 1], TB[tri[ok], 2]
    v0, v1, v2 = B - A, C - A, q - A
    den = v0[:, 0] * v1[:, 1] - v1[:, 0] * v0[:, 1]; den[np.abs(den) < 1e-14] = 1e-14
    b1 = (v2[:, 0] * v1[:, 1] - v1[:, 0] * v2[:, 1]) / den; b2 = (v0[:, 0] * v2[:, 1] - v2[:, 0] * v0[:, 1]) / den
    bb = np.stack([1 - b1 - b2, b1, b2], -1)
    nu = (bb[:, :, None] * TN[tri[ok]]).sum(1); nt = TT[tri[ok]]
    su = np.zeros((RES, RES), np.float32); sv = su.copy(); st = np.full((RES, RES), -1, np.int16)
    yy, xx = np.where(cov); yy, xx = yy[ok], xx[ok]
    su[yy, xx], sv[yy, xx], st[yy, xx] = nu[:, 0], nu[:, 1], nt
    outimg = np.zeros((RES, RES, 3), np.float32)
    for si, tex in enumerate(src):
        m = st == si
        if not m.any(): continue
        h, w = tex.shape[:2]
        s = cv2.remap(tex, (su * w - 0.5).astype(np.float32), ((1 - sv) * h - 0.5).astype(np.float32), cv2.INTER_CUBIC, borderMode=cv2.BORDER_REFLECT)
        outimg[m] = s[m]
    c2 = st >= 0
    cv2.imwrite(f'{out}/{tile}_mask.png', (c2 * 255).astype(np.uint8))
    cv2.imwrite(f'{out}/{tile}_D.png', np.clip(pushpull(outimg, c2), 0, 255).astype(np.uint8))
    print(tile, 'done')
