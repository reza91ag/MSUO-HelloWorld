"""Verify App and Page HTTP headers through the compiled C ABI."""
import ctypes as C
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import threading

root = Path(__file__).resolve().parents[1]
lib = C.CDLL(str(root / "bin/linux-x64/msuo_client.so"))
P, S, I = C.c_void_p, C.c_char_p, C.c_int32
CB = C.CFUNCTYPE(None, P, S)

def bind(name, args, rest=I):
    fn = getattr(lib, "msuo_" + name)
    fn.argtypes, fn.restype = args, rest
    return fn

create = bind("create", [S, C.POINTER(P)])
destroy = bind("destroy", [P])
load = bind("load", [P, S])
metadata = bind("set_metadata_dictionary", [P, S])
save_token = bind("save_token", [P, S])
send = bind("send", [P, S])
send_custom = bind("send_custom", [P, S])
send_legacy = bind("send_legacy", [P, S, S, I])
register = bind("set_custom_response_handler", [P, CB, P])
last = bind("last_error", [], P)
free = bind("free_string", [P], None)

def message():
    ptr = last()
    try:
        return C.string_at(ptr).decode() if ptr else ""
    finally:
        if ptr:
            free(ptr)

def ok(status):
    if status != 0:
        raise AssertionError(message())

def enc(value):
    return json.dumps(value, separators=(",", ":")).encode()

def node(id, type, children=None, value=None):
    return dict(id=id, type=type, value=value, children=children or [])

calls = []
class Fixture(BaseHTTPRequestHandler):
    def do_POST(self):
        payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        calls.append((self.path, self.headers.get_all("App"), self.headers.get_all("Page"),
                      self.headers.get("auth-token"), self.headers.get("Authorization"), payload))
        data = payload.get("data") or payload["Data"]
        result = enc({"data": node(data["id"], "Button", value=data["value"])})
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(result)))
        self.end_headers()
        self.wfile.write(result)
    def log_message(self, *_):
        pass

server = HTTPServer(("127.0.0.1", 0), Fixture)
threading.Thread(target=server.serve_forever, daemon=True).start()
h = P()
responses = []
@CB
def custom(_context, raw):
    responses.append(json.loads(raw))

def install(schema, *ids):
    ok(load(h, enc(schema)))
    ok(metadata(h, enc({id: {"id": id, "actions": ["Action"]} for id in ids})))

def check(app, page, id, legacy=False):
    path, apps, pages, auth, authorization, payload = calls[-1]
    assert path == "/Ingress"
    assert apps == ([app] if app is not None else None), (apps, app)
    assert pages == [page], pages
    assert (auth, authorization) == ((None, "fixture-token") if legacy else ("fixture-token", None))
    meta = {"id": id, "actions": ["Action"]}
    expected = node(id, "Button", value=7)
    if legacy:
        expected["children"] = {}
        assert payload == {"Data": expected, "Metadata": meta}, payload
    else:
        assert payload == {"data": expected, "metadata": meta}, payload

try:
    ok(create(f"http://127.0.0.1:{server.server_port}/Ingress".encode(), C.byref(h)))
    ok(register(h, custom, None))
    ok(save_token(h, b"fixture-token"))

    # Two distinct application subtrees; nested component and mixed-case types.
    a = node("AppOne", "aPp", [node("FirstPage", "pAgE", [
        node("Group", "Container", [node("First", "Button", value=7)])])])
    b = node("AppTwo", "APP", [node("SecondPage", "Page", [node("Second", "Button", value=7)])])
    install(node("Workspace", "object", [a, b]), "First", "Second")
    ok(send(h, b"First")); check("AppOne", "FirstPage", "First")
    ok(send_custom(h, b"Second")); check("AppTwo", "SecondPage", "Second")
    assert len(responses) == 1 and responses[-1]["id"] == "Second"
    ok(send_legacy(h, b"First", b"[]", 1)); check("AppOne", "FirstPage", "First", True)
    assert len(responses) == 2 and responses[-1]["id"] == "First"

    # Nested App: nearest typed ancestor wins; resolution is not cached from config.
    nested = node("Outer", "App", [node("Inner", "App", [node("NestedPage", "Page", [
        node("First", "Button", value=7)])])])
    install(nested, "First")
    ok(send(h, b"First")); check("Inner", "NestedPage", "First")

    # Old page-only schemas must still work without inventing an application.
    install(node("LegacyPage", "Page", [node("First", "Button", value=7)]), "First")
    ok(send(h, b"First")); check(None, "LegacyPage", "First")
    ok(send_legacy(h, b"First", b"[]", 1)); check(None, "LegacyPage", "First", True)

    # The existing Page requirement still prevents transmission.
    install(node("AppOnly", "App", [node("First", "Button", value=7)]), "First")
    previous = len(calls)
    assert send(h, b"First") != 0 and "No page ancestor" in message()
    assert len(calls) == previous
    assert len(calls) == 6
    print("PASS: App ancestry, case-insensitive types, nested/multiple apps, reload, normal/custom/legacy headers, legacy omission, unchanged payloads.")
finally:
    if h:
        ok(destroy(h))
    server.shutdown()
    server.server_close()
