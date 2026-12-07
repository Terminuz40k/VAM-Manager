import numpy as np, sys
sys.path.insert(0, '/home/claude/scripts'); import dsf
def load_mesh(p):
    g = dsf.load(p)['geometry_library'][0]
    V = np.array(g['vertices']['values'], float)
    mats = g['polygon_material_groups']['values']
    polys = g['polylist']['values']
    return g, V, mats, polys
def load_uv(p, polys):
    u = dsf.load(p)['uv_set_library'][0]
    uv = np.array(u['uvs']['values'], float)
    # per-polygon-corner uv index; default = vertex index
    corner = [list(pl[2:]) for pl in polys]
    over = {}
    for pi, vi, ui in u['polygon_vertex_indices']:
        over[(pi, vi)] = ui
    cuv = [[over.get((pi, v), v) for v in c] for pi, c in enumerate(corner)]
    return uv, cuv
