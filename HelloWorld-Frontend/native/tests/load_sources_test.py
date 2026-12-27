"""Verify the existing msuo_load export accepts JSON content or a file path."""
import ctypes as C
import json
import os
from pathlib import Path
import tempfile

lib = C.CDLL(str(Path(__file__).resolve().parents[1] / "bin/linux-x64/msuo_client.so"))
P, S, I = C.c_void_p, C.c_char_p, C.c_int32
CB = C.CFUNCTYPE(None, P, S)
def bind(symbol, params, result=I):
    fn = getattr(lib, symbol); fn.argtypes = params; fn.restype = result
    return fn
create = bind("msuo_create", [S, C.POINTER(P)])
destroy = bind("msuo_destroy", [P])
load = bind("msuo_load", [P, S])
resolve = bind("msuo_resolve", [P, S, C.POINTER(P)])
dispatcher = bind("msuo_set_observer_dispatcher", [P, CB])
subscribe = bind("msuo_subscribe", [P, S, P, P, C.POINTER(C.c_uint64)])
last_error = bind("msuo_last_error", [], P)
free = bind("msuo_free_string", [P], None)
def last():
    p = last_error()
    try: return C.string_at(p).decode() if p else "(none)"
    finally:
        if p: free(p)
def check(status, message):
    if status != 0: raise RuntimeError(f"{message}: {last()}")
    print(message + ": OK", flush=True)
def schema(value):
    return {"id": "Home", "type":"Page", "value":None,
            "children":[{"id":"Status","type":"string","value":value,"children":[]}]}
def get():
    p = P()
    assert resolve(client,b"Home",C.byref(p)) == 0
    try: return json.loads(C.string_at(p))
    finally: free(p)
def enc(x): return json.dumps(x,ensure_ascii=False).encode("utf-8")

client = P()
check(create(b"http://127.0.0.1:5000/Ingress", C.byref(client)), "create")
events = []
@CB
def updated(context, id_bytes):
    events.append(id_bytes.decode())
try:
    check(load(client,b"  \n\t" + enc(schema("inline"))), "load inline JSON")
    assert get() == schema("inline")
    check(dispatcher(client,updated), "register observer dispatcher")
    subscription = C.c_uint64()
    check(subscribe(client,b"Status",None,None,C.byref(subscription)), "subscribe to Status")
    with tempfile.TemporaryDirectory() as d:
        path = Path(d)/"Clïent Global Schema.json"
        path.write_text(json.dumps(schema("from-file — ä"),ensure_ascii=False),encoding="utf-8-sig")
        check(load(client,os.fsencode(path)), "load absolute UTF-8/BOM file path")
        assert get() == schema("from-file — ä") and events == ["Status"]
        oldcwd=os.getcwd()
        try:
            os.chdir(d)
            path.write_text(json.dumps(schema("relative")),encoding="utf-8")
            check(load(client,os.fsencode(path.name)), "load relative file path with spaces")
            assert get() == schema("relative") and events == ["Status","Status"]
        finally: os.chdir(oldcwd)
        path.write_text("{bad JSON",encoding="utf-8")
        assert load(client,os.fsencode(path)) != 0
        assert last()
        assert get()==schema("relative") and events==["Status","Status"]
        assert load(client,os.fsencode(Path(d)/"missing.json")) != 0
        assert last()
        assert get()==schema("relative") and events==["Status","Status"]
    check(load(client,b"\xef\xbb\xbf  " + enc(schema("inline again"))), "reload inline JSON with BOM")
    assert get()==schema("inline again") and events==["Status","Status","Status"]
    assert load(client,b"[]") != 0 and load(client,b"{") != 0 and load(client,b"  ") != 0
    assert get()==schema("inline again") and len(events)==3
    print("PASS: same msuo_load symbol accepts both sources; validation, state and subscriptions preserved on success and failure.",flush=True)
finally:
    destroy(client)
