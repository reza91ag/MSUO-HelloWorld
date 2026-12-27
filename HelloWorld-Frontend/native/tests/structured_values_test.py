"""Native ABI test: compact table rows, deep equality, CRUD, and ingress/egress."""
import ctypes as C
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import tempfile
import threading

root = Path(__file__).resolve().parents[1]
lib = C.CDLL(str(root / "bin/linux-x64/msuo_client.so"))
P, S, I, U = C.c_void_p, C.c_char_p, C.c_int32, C.c_uint64
CALLBACK = C.CFUNCTYPE(None, P, S)
def bind(name, args, rest=I):
    fn = getattr(lib, "msuo_" + name)
    fn.argtypes, fn.restype = args, rest
    return fn
create = bind("create", [S, C.POINTER(P)])
destroy = bind("destroy", [P])
load = bind("load", [P, S])
resolve = bind("resolve", [P, S, C.POINTER(P)])
get = bind("get_value", [P, S, C.POINTER(P)])
set_value = bind("set_value", [P, S, S])
modify = bind("modify", [P, S, S])
add = bind("add", [P, S, S])
remove = bind("remove", [P, S])
dispatch = bind("set_observer_dispatcher", [P, CALLBACK])
subscribe = bind("subscribe", [P, S, P, P, C.POINTER(U)])
unsubscribe = bind("unsubscribe", [P, U])
metadata = bind("set_metadata_dictionary", [P, S])
send = bind("send", [P, S])
send_legacy = bind("send_legacy", [P, S, S, I])
free = bind("free_string", [P], None)
last = bind("last_error", [], P)

def owned(ptr):
    try:
        return C.string_at(ptr).decode()
    finally:
        free(ptr)
def ok(status):
    if status != 0:
        raise AssertionError(owned(last()))
def rejected(status):
    assert status != 0
    return owned(last())
def encoded(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode()
def query(fn, h, key):
    output = P()
    ok(fn(h, key, C.byref(output)))
    return json.loads(owned(output))
def node(id, type, value=None, children=None):
    return dict(id=id, type=type, value=value, children=children or [])

# Duplicate field names across different rows, nested objects/arrays and large
# numbers are payload, not indexed DUP IDs. Object key ordering is irrelevant.
v = {"Name": "α", "Count": 1, "id": "row2", "Cells": [True, None, {"rating": 2, "large": 9007199254740993}]}
row1 = node("row1", "Row", v)
row2 = node("row2", "Row", {"Name": "β", "Count": 2})
table = node("Table", "MSUOTable", None, [row1, row2])
schema = node("Root", "App", None, [node("Page", "Page", None, [table])])
requests = []
fixture_errors = []
next_value = {"Name": "from backend", "Cells": [1, {"ok": True}], "Count": 5}

class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        try:
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            assert self.path == "/Ingress" and self.headers["Page"] == "Page"
            if "data" in body:
                assert body["metadata"] == {"id": "Table", "actions": ["UpdateTable"]}
                assert body["data"]["children"][0]["value"] == self.server.expected
                requests.append("canonical")
            else:
                assert body["Metadata"] == {"id": "Table", "actions": ["UpdateTable"]}
                assert body["Data"]["value"] == {"row1": self.server.expected}
                assert body["Data"]["children"]["row2"]["value"] == row2["value"]
                requests.append("legacy")
            response = {"data": node("Table", "MSUOTable", None, [node("row1", "Row", next_value)])}
            self.send_response(200)
        except Exception as e:
            fixture_errors.append(e)
            response = {"error": "wire mismatch"}
            self.send_response(400)
        self.send_header("Content-Type", "application/json")
        self.end_headers()
        self.wfile.write(encoded(response))
    def log_message(self, *_):
        pass

server = HTTPServer(("127.0.0.1", 0), Handler)
thread = threading.Thread(target=server.serve_forever, daemon=True)
thread.start()
h = P()
try:
    ok(create(f"http://127.0.0.1:{server.server_port}/Ingress".encode(), C.byref(h)))
    ok(load(h, encoded(schema)))
    assert query(resolve, h, b"row1") == row1
    assert query(get, h, b"row1") == v
    assert query(resolve, h, b"Table") == table
    events = []
    committed = []
    @CALLBACK
    def changed(_ctx, id):
        events.append(id.decode())
        # Callback reads committed state with original ABI thread semantics.
        if id == b"row1":
            out = P()
            status = get(h, id, C.byref(out))
            committed.append(json.loads(owned(out)) if status == 0 else None)
    ok(dispatch(h, changed))
    subs = []
    for id in (b"row1", b"Table", b"row3"):
        sub = U()
        ok(subscribe(h, id, None, None, C.byref(sub)))
        subs.append(sub)

    # Reordering nested object keys and equivalent numeric spellings is a no-op.
    equivalent = {"Cells": [True, None, {"large": 9007199254740993, "rating": 2.0}],
                  "id": "row2", "Count": 1.0, "Name": "α"}
    ok(set_value(h, b"row1", encoded(equivalent)))
    assert events == []
    ok(modify(h, b"row1", encoded(node("row1", "Row", equivalent))))
    assert events == []
    changed_value = dict(v, Count=3)
    ok(set_value(h, b"row1", encoded(changed_value)))
    assert events == ["row1", "Table"] and committed == [changed_value]
    assert query(resolve, h, b"row1")["value"] == changed_value
    events.clear()

    # Real numerical change inside large nested values cannot round into a no-op.
    changed_value["Cells"] = [True, None, {"rating": 2, "large": 9007199254740992}]
    ok(set_value(h, b"row1", encoded(changed_value)))
    assert events == ["row1", "Table"]
    events.clear()
    changed_value["Cells"].reverse()
    ok(set_value(h, b"row1", encoded(changed_value)))
    assert events == ["row1", "Table"]
    events.clear()

    # A patch replaces the opaque value, not merges it with the old object.
    new_value = {"Cells": ["updated", {"n": None}]}
    ok(modify(h, b"Table", encoded(node("Table", "MSUOTable", None, [node("row1", "Row", new_value)]))))
    assert query(get, h, b"row1") == new_value
    assert query(resolve, h, b"row2") == row2
    assert events == ["row1", "Table"]
    events.clear()
    extra = node("row3", "Row", [{"Name": "γ"}, 3, None])
    ok(add(h, b"Table", encoded(extra)))
    assert query(resolve, h, b"row3") == extra
    assert events == ["row3", "Table"]
    events.clear()
    ok(remove(h, b"row3"))
    assert events == ["row3", "Table"]
    events.clear()
    rejected(set_value(h, b"row1", b'{"bad":'))
    rejected(modify(h, b"row1", encoded(dict(row1, children={}))))
    assert query(get, h, b"row1") == new_value and events == []

    # Ordinary canonical egress with structured values and default ingress
    # patch/observer. Legacy leaf projection preserves the entire JSON object.
    ok(metadata(h, encoded({"Table": {"id": "Table", "actions": ["UpdateTable"]}})))
    server.expected = new_value
    ok(send(h, b"Table"))
    assert query(get, h, b"row1") == next_value
    assert events == ["row1", "Table"]
    events.clear()
    server.expected = next_value
    ok(send_legacy(h, b"Table", b'["row1"]', 0))
    assert requests == ["canonical", "legacy"] and not fixture_errors
    assert events == []   # repeated equivalent response
    assert query(resolve, h, b"row2") == row2

    # Load from file, with arrays as whole values and preserved subscriptions.
    with tempfile.TemporaryDirectory() as temp:
        path = Path(temp) / "GlobalSchema.json"
        path.write_bytes(encoded(schema))
        ok(load(h, str(path).encode()))
    assert query(get, h, b"row1") == v
    events.clear()
    array = [1, {"value": "opaque"}, [None, False]]
    ok(set_value(h, b"row1", encoded(array)))
    assert query(get, h, b"row1") == array and events == ["row1", "Table"]
    events.clear()
    ok(set_value(h, b"row1", encoded(array)))
    assert events == []
    ok(set_value(h, b"row1", b"null"))
    assert query(get, h, b"row1") is None and events == ["row1", "Table"]
    for sub in subs:
        ok(unsubscribe(h, sub))
    print("PASS: structured table load/resolve/get/set/add/remove/modify; deep equality; ancestor observers; canonical and legacy egress; normal ingress patch; file reload.")
finally:
    if h:
        ok(destroy(h))
    server.shutdown()
    server.server_close()
    thread.join()
