"""Exercise the actual native ABI; default is an isolated local fixture.

Pass --live explicitly to create ONE synthetic registration on OptiSpec.
No independent HTTP client is used: the test opens the C ABI shared library.
"""
import argparse
import ctypes as C
import json
from pathlib import Path
import secrets
import threading
import time
from http.server import BaseHTTPRequestHandler, HTTPServer

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--library", type=Path, default=Path(__file__).resolve().parents[1] / "bin/linux-x64/msuo_client.so")
parser.add_argument("--live", action="store_true", help="Create one synthetic signup on the real OptiSpec backend")
args = parser.parse_args()
token_suffix = secrets.token_hex(4)
email = f"msuo-v12-test-20261226-{token_suffix}@example.invalid" if args.live else "fixture@example.invalid"
password = "Aa9!" + secrets.token_hex(12)
token_fixture = "local-fixture-token"

# Local server checks the request received from native Egress byte-for-byte in
# terms of JSON structure and header semantics. It is not a request translator.
requests_seen = []
server = None
class Fixture(BaseHTTPRequestHandler):
    def log_message(self, *_): pass
    def do_POST(self):
        try:
            assert self.path == "/Ingress"
            assert self.headers.get("Page") == "Authenticate"
            assert self.headers.get("auth-token") is None
            expected_token = token_fixture if requests_seen else None
            assert self.headers.get("Authorization") == expected_token
            assert self.headers.get("Content-Type").startswith("application/json")
            payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            assert payload == {
                "Metadata": {"id": "SignUp", "actions": ["SignUp"]},
                "Data": {"id": "SignUp", "type": "RegistrationForm",
                         "value": {"E-Mail": email, "Password": password}, "children": {}},
            }
            requests_seen.append(True)
            status = 200
            result = {"id": "MSUO-Response", "type": "Success",
                      "value": {"Message": "Fixture registered", "AuthToken": token_fixture},
                      "children": {}}
        except Exception:
            status = 400
            result = {"error": "Native legacy wire contract mismatch"}
        raw = json.dumps(result).encode()
        self.send_response(status); self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw))); self.end_headers(); self.wfile.write(raw)

if args.live:
    endpoint = "https://optispec-api.msuo-runtime.io/Ingress"
else:
    server = HTTPServer(("127.0.0.1", 37065), Fixture)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    endpoint = "http://127.0.0.1:37065/Ingress"

lib = C.CDLL(str(args.library.resolve()))
P, S, I = C.c_void_p, C.c_char_p, C.c_int32
CB = C.CFUNCTYPE(None, P, S)
def bind(symbol, params, result=I):
    fn = getattr(lib, symbol); fn.argtypes = params; fn.restype = result
    return fn
create = bind("msuo_create", [S, C.POINTER(P)])
destroy = bind("msuo_destroy", [P])
load = bind("msuo_load", [P, S])
resolve = bind("msuo_resolve", [P, S, C.POINTER(P)])
metadata = bind("msuo_set_metadata_dictionary", [P, S])
register = bind("msuo_set_custom_response_handler", [P, CB, P])
send_legacy = bind("msuo_send_legacy", [P, S, S, I])
save = bind("msuo_save_token", [P, S])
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
def enc(x): return json.dumps(x,separators=(",",":")).encode()
def snapshot():
    p = P()
    check(resolve(client, b"SignUp", C.byref(p)), "msuo_resolve")
    try: return json.loads(C.string_at(p))
    finally: free(p)

client = P()
check(create(endpoint.encode(), C.byref(client)), "msuo_create")
responses = []
@CB
def response_handler(ctx, raw):
    responses.append(json.loads(raw))
try:
    node = {"id": "SignUp", "type": "RegistrationForm", "value": None,
            "children": [{"id":"E-Mail","type":"string","value":email,"children":[]},
                         {"id":"Password","type":"string","value":password,"children":[]}]}
    check(load(client,enc({"id":"Authenticate","type":"Page","value":None,"children":[node]})), "msuo_load(strict schema)")
    check(metadata(client,enc({"SignUp":{"id":"SignUp","actions":["SignUp"]}})), "msuo_set_metadata_dictionary")
    check(register(client,response_handler,None), "msuo_set_custom_response_handler")
    if not args.live:
        assert send_legacy(client,b"SignUp",b'["not-a-child"]',1) != 0
        assert "direct leaf" in last()
        assert send_legacy(client,b"SignUp",b'["E-Mail","E-Mail"]',1) != 0
        assert send_legacy(client,b"SignUp",b'["E-Mail","Password"]',2) != 0
        assert not requests_seen
    print("Synthetic registration email:",email,flush=True)
    t = time.monotonic()
    status = send_legacy(client,b"SignUp",b'["E-Mail","Password"]',1)
    print("Elapsed seconds:",round(time.monotonic()-t,2),flush=True)
    check(status, "msuo_send_legacy (native HTTP, forced custom route)")
    assert len(responses)==1
    response = responses[0]
    assert response.get("type") == "Success", "Expected successful registration"
    auth = response["value"]["AuthToken"]
    assert isinstance(auth,str) and auth
    print("Custom callback: Success; AuthToken present (redacted).",flush=True)
    check(save(client,auth.encode()), "msuo_save_token")
    assert snapshot() == node, "Wire projection must not mutate canonical LiveJSON"
    if not args.live:
        # The second send exercises automatic routing of unknown ID instead of
        # forced routing, and the native Authorization header with a saved token.
        check(send_legacy(client,b"SignUp",b'["E-Mail","Password"]',0), "msuo_send_legacy (automatic route, stored token)")
        assert len(responses)==2 and len(requests_seen)==2
        assert snapshot()==node
    print("PASS: direct native Egress, raw custom callback, native token storage, unchanged canonical LiveJSON.",flush=True)
finally:
    destroy(client)
    if server:
        server.shutdown(); server.server_close()
