import json, sys, urllib.request, time
import os
BASE = os.environ.get("BASE", "http://127.0.0.1:9270")
def raw(path, body, headers=None, method="POST", ctype="application/json"):
    h = {"Content-Type": ctype}
    if headers: h.update(headers)
    data = body if isinstance(body, (bytes, type(None))) else body.encode()
    req = urllib.request.Request(BASE + path, data=data, headers=h, method=method)
    t = time.time()
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            return r.status, r.read().decode("utf-8", "replace"), time.time() - t, dict(r.headers)
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "replace"), time.time() - t, dict(e.headers)
def rpc(fn, *args, headers=None):
    h = {"X-Lyn-Rpc": "1"}
    if headers: h.update(headers)
    return raw("/_lyn/rpc", json.dumps({"fn": fn, "args": list(args)}, ensure_ascii=False), h)
def show(label, res, n=400):
    st, body, dt, _ = res
    print(f"{label}: {st} {dt*1000:.1f}ms {body[:n]}")
