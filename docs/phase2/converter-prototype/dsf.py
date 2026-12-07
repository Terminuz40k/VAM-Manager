import json, gzip
def load(p):
    raw = open(p, 'rb').read()
    try: return json.loads(gzip.decompress(raw))
    except Exception: return json.loads(raw)
def summ(d, depth=0, maxd=3):
    if depth > maxd: return
    if isinstance(d, dict):
        for k, v in d.items():
            if isinstance(v, (dict, list)):
                n = len(v)
                print('  '*depth + f'{k}: {type(v).__name__}[{n}]')
                if isinstance(v, list) and v and isinstance(v[0], dict): summ(v[0], depth+1, maxd)
                elif isinstance(v, dict): summ(v, depth+1, maxd)
            else:
                print('  '*depth + f'{k}: {str(v)[:70]}')
