"""Prototype: legacy skin -> G2F base UV conversion via mesh correspondence.
usage: convert.py <route: v4|g3> <out_dir> <res> <tex_face_or_head> <tex_torso_or_body> <tex_limbs_or_arms> [tex_legs]
"""
import sys, os, numpy as np, cv2
sys.path.insert(0, '/home/claude/scripts')
import dsf, uvset
from scipy.spatial import cKDTree

S = '/mnt/user-data/uploads/samples/Genesis2female/Genesis 2 DSF files/Female/'
V4UV = '/home/claude/v4zip/Content/data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf'
G3K = '/home/claude/kits/g3g2f/kit/Content/data/'
G3UV = G3K + 'DAZ 3D/Genesis 2/Female/UV Sets/Cayman/Genesis 3 UVs/Genesis 3 Female.dsf'
GRAFTS = ['Head/gg_head_989', 'Shldr_L/gg_shldr_l_224', 'Shldr_R/gg_shldr_r_224', 'Leg_L/gg_leg_l_138', 'Leg_R/gg_leg_r_138']

# VaM G2F target tiles (from the VaM UV templates)
TGT = {'face': ['Face', 'Lips', 'Nostrils'],
       'torso': ['Ears', 'Head', 'Hips', 'Neck', 'Nipples', 'Torso'],
       'limbs': ['Feet', 'Fingernails', 'Forearms', 'Hands', 'Legs', 'Shoulders', 'Toenails']}
SKIN = sum(TGT.values(), [])

route, out, RES = sys.argv[1], sys.argv[2], int(sys.argv[3])
texfiles = sys.argv[4:]
os.makedirs(out, exist_ok=True)
src = [cv2.imread(f, cv2.IMREAD_COLOR).astype(np.float32) for f in texfiles]

g, V, mats, polys = uvset.load_mesh(S + 'Genesis2Female.dsf')
tuv, tc = uvset.load_uv(S + 'UV Sets/DAZ 3D/Base/Base Female.dsf', polys)
suv, sc = uvset.load_uv(V4UV if route == 'v4' else G3UV, polys)

def tris(corners):
    return [(c[0], c[1], c[2]) for c in [corners]] + ([(corners[0], corners[2], corners[3])] if len(corners) == 4 else [])

def bary_raster(T, res):
    """T: (N,3,2) uv. yields (tri_idx, ys, xs, bary(n,3))"""
    P = np.stack([T[..., 0] * res - 0.5, (1 - T[..., 1]) * res - 0.5], -1)
    for i, p in enumerate(P):
        x0, y0 = np.floor(p.min(0)).astype(int); x1, y1 = np.ceil(p.max(0)).astype(int)
        x0, y0 = max(x0, 0), max(y0, 0); x1, y1 = min(x1, res - 1), min(y1, res - 1)
        if x1 < x0 or y1 < y0: continue
        ys, xs = np.mgrid[y0:y1 + 1, x0:x1 + 1]
        a, b, c = p
        d = (b[1] - c[1]) * (a[0] - c[0]) + (c[0] - b[0]) * (a[1] - c[1])
        if abs(d) < 1e-12: continue
        l0 = ((b[1] - c[1]) * (xs - c[0]) + (c[0] - b[0]) * (ys - c[1])) / d
        l1 = ((c[1] - a[1]) * (xs - c[0]) + (a[0] - c[0]) * (ys - c[1])) / d
        l2 = 1 - l0 - l1
        m = (l0 >= -1e-4) & (l1 >= -1e-4) & (l2 >= -1e-4)
        if m.any():
            yield i, ys[m], xs[m], np.stack([l0[m], l1[m], l2[m]], -1)

def pushpull(img, mask):
    """fill unmasked pixels from masked ones (pyramid push-pull)."""
    if mask.all() or not mask.any(): return img
    w = mask.astype(np.float32)[..., None]
    levels = [(img * w, w)]
    while min(levels[-1][1].shape[:2]) > 1:
        c, ww = levels[-1]
        c2 = cv2.resize(c, (max(1, c.shape[1] // 2), max(1, c.shape[0] // 2)), interpolation=cv2.INTER_AREA)
        w2 = cv2.resize(ww, (c2.shape[1], c2.shape[0]), interpolation=cv2.INTER_AREA)
        if c2.ndim == 2: c2 = c2[..., None]
        if w2.ndim == 2: w2 = w2[..., None]
        levels.append((c2, w2))
    fill = levels[-1][0] / np.maximum(levels[-1][1], 1e-6)
    for c, ww in reversed(levels[:-1]):
        up = cv2.resize(fill, (c.shape[1], c.shape[0]), interpolation=cv2.INTER_LINEAR)
        if up.ndim == 2: up = up[..., None]
        known = c / np.maximum(ww, 1e-6)
        a = np.clip(ww * 4, 0, 1)
        fill = known * a + up * (1 - a)
    return np.where(mask[..., None], img, fill)

# ---- source tile assignment per G2F material (empirical: where do its UVs land on skin?) ----
def lum_at(tex, uvs):
    h, w = tex.shape[:2]
    x = np.clip((uvs[:, 0] * w).astype(int), 0, w - 1); y = np.clip(((1 - uvs[:, 1]) * h).astype(int), 0, h - 1)
    return tex[y, x].mean(1)
# candidate source maps per surface (index into texfiles); several candidates -> decided by skin coverage
if route == 'v4':   # FACE, TORSO, LIMBS
    CAND = {m: [0] for m in TGT['face']} | {m: [1] for m in TGT['torso']} | {m: [2] for m in TGT['limbs']}
else:               # HEAD, BODY, ARMS, LEGS (G3/G8 base)
    CAND = {'Face': [0], 'Lips': [0], 'Nostrils': [0], 'Ears': [0], 'Head': [1], 'Neck': [1],
            'Torso': [1], 'Nipples': [1], 'Hips': [1],
            'Shoulders': [2], 'Forearms': [2], 'Hands': [2], 'Fingernails': [2],
            'Legs': [3], 'Feet': [3], 'Toenails': [3]}
src_tile = {}
for m in SKIN:
    mi = mats.index(m); cand = CAND[m]
    if len(cand) == 1: src_tile[m] = cand[0]; continue
    pts = np.concatenate([suv[sc[pi]] for pi, pl in enumerate(polys) if pl[1] == mi])
    cov = [(lum_at(src[t], pts) > 25).mean() for t in cand]
    src_tile[m] = cand[int(np.argmax(cov))]; print(m, 'coverage', dict(zip(cand, np.round(cov, 2))))
print('source tile per material:', {m: os.path.basename(texfiles[t]) for m, t in src_tile.items()})

# ---- grafts (G3 route) ----
hidden = set()
graft_tris = []; GNAMES = []  # (3d tri, src uv tri, src tile)
if route == 'g3':
    G3TILE = {'Face': src_tile['Face'], 'Torso': src_tile['Torso'], 'Arms': src_tile['Forearms'], 'Legs': src_tile['Legs']}
    for gname in GRAFTS:
        d, nm = gname.split('/')
        gg, gV, gm, gp = uvset.load_mesh(G3K + f'Cayman/Genesis 3 UVs/Geograft_{d}/{nm}.dsf')
        guv, gc = uvset.load_uv(G3K + f'Cayman/Genesis 3 UVs/Geograft_{d}/UV Sets/Cayman/Base/Genesis 3 Female.dsf', gp)
        hidden |= set(gg['graft']['hidden_polys']['values']); GNAMES.append(nm)
        pairs = np.array(gg['graft']['vertex_pairs']['values'])
        print(nm, 'pair distance max (cm):', np.abs(gV[pairs[:, 0]] - V[pairs[:, 1]]).max().round(4))
        for pi, pl in enumerate(gp):
            for t in tris(list(range(len(pl) - 2))):
                vi = [pl[2 + k] for k in t]; ui = [gc[pi][k] for k in t]
                graft_tris.append((gV[vi], guv[ui], G3TILE[gm[pl[1]]], len(GNAMES)*10 + ['Face','Torso','Arms','Legs'].index(gm[pl[1]])))
    GT = np.array([t[0] for t in graft_tris]); GU = np.array([t[1] for t in graft_tris]); GS = np.array([t[2] for t in graft_tris]); GID = np.array([t[3] for t in graft_tris])
    tree = cKDTree(GT.mean(1))
    print('hidden G2F polys:', len(hidden), 'graft triangles:', len(GT))

def project(P):
    """closest graft triangle (approx: 8 nearest centroids, plane projection + clamp)."""
    _, idx = tree.query(P, k=8)
    best_d = np.full(len(P), np.inf); best_t = np.zeros(len(P), int); best_b = np.zeros((len(P), 3))
    for k in range(idx.shape[1]):
        t = idx[:, k]; A, B, C = GT[t, 0], GT[t, 1], GT[t, 2]
        v0, v1, v2 = B - A, C - A, P - A
        d00 = (v0 * v0).sum(1); d01 = (v0 * v1).sum(1); d11 = (v1 * v1).sum(1); d20 = (v2 * v0).sum(1); d21 = (v2 * v1).sum(1)
        den = d00 * d11 - d01 * d01 + 1e-20
        b1 = (d11 * d20 - d01 * d21) / den; b2 = (d00 * d21 - d01 * d20) / den
        bb = np.clip(np.stack([1 - b1 - b2, b1, b2], -1), 0, None); bb /= bb.sum(1, keepdims=True)
        Q = (bb[:, :, None] * GT[t]).sum(1); dist = ((Q - P) ** 2).sum(1)
        better = dist < best_d
        best_d[better], best_t[better], best_b[better] = dist[better], t[better], bb[better]
    return best_t, best_b, np.sqrt(best_d)

# ---- pad sources inside their own islands ----
for si, tex in enumerate(src):
    h, w = tex.shape[:2]; mask = np.zeros((h, w), bool)
    T = []
    for pi, pl in enumerate(polys):
        if mats[pl[1]] in SKIN and src_tile[mats[pl[1]]] == si and pi not in hidden:
            for t in tris(sc[pi]): T.append(suv[list(t)])
    if route == 'g3':
        T += [GU[i] for i in np.where(GS == si)[0]]
    for _, ys, xs, _ in bary_raster(np.array(T), w):
        mask[ys, xs] = True
    mask = cv2.dilate(mask.astype(np.uint8), np.ones((3, 3), np.uint8)).astype(bool)
    src[si] = pushpull(tex, mask)

# ---- build each target tile ----
for tile, tmats in TGT.items():
    su = np.full((RES, RES), np.nan, np.float32); sv = su.copy(); st = np.full((RES, RES), -1, np.int16); dbg = np.full((RES, RES), -1, np.int16)
    hid_P, hid_yx = [], []
    for pi, pl in enumerate(polys):
        m = mats[pl[1]]
        if m not in tmats: continue
        for t in tris(list(range(len(pl) - 2))):
            T = tuv[[tc[pi][k] for k in t]][None]
            for _, ys, xs, b in bary_raster(T, RES):
                if pi in hidden:
                    hid_P.append(b @ V[[pl[2 + k] for k in t]]); hid_yx.append((ys, xs))
                else:
                    uv = b @ suv[[sc[pi][k] for k in t]]
                    su[ys, xs], sv[ys, xs], st[ys, xs] = uv[:, 0], uv[:, 1], src_tile[m]; dbg[ys, xs] = pl[1]
    if hid_P:
        P = np.concatenate(hid_P); ys = np.concatenate([a for a, _ in hid_yx]); xs = np.concatenate([b for _, b in hid_yx])
        ti, bb, dist = project(P)
        uv = (bb[:, :, None] * GU[ti]).sum(1)
        su[ys, xs], sv[ys, xs], st[ys, xs] = uv[:, 0], uv[:, 1], GS[ti]; dbg[ys, xs] = 100 + GID[ti]
        print(tile, 'graft texels:', len(P), 'projection distance p99 (cm):', np.percentile(dist, 99).round(4))
    outimg = np.zeros((RES, RES, 3), np.float32)
    for si, tex in enumerate(src):
        m = st == si
        if not m.any(): continue
        h, w = tex.shape[:2]
        mx = (np.nan_to_num(su) * w - 0.5).astype(np.float32); my = ((1 - np.nan_to_num(sv)) * h - 0.5).astype(np.float32)
        s = cv2.remap(tex, mx, my, cv2.INTER_CUBIC, borderMode=cv2.BORDER_REFLECT)
        outimg[m] = s[m]
    cov = st >= 0
    outimg = pushpull(outimg, cov)
    np.save(f'{out}/{tile}_dbg.npy', dbg); np.save(f'{out}/{tile}_suv.npy', np.stack([su, sv, st.astype(np.float32)], -1))
    cv2.imwrite(f'{out}/{tile}_mask.png', (cov*255).astype(np.uint8))
    cv2.imwrite(f'{out}/{tile}_D.png', np.clip(outimg, 0, 255).astype(np.uint8))
    print(tile, 'done, coverage px:', int(cov.sum()))
