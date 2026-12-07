import numpy as np, cv2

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
