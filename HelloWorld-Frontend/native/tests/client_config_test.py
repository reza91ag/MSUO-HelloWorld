"""Verify native config initialization, endpoint egress and hosting preference."""
import ctypes as C
import json
import socket
import tempfile
import threading
from http.server import HTTPServer, BaseHTTPRequestHandler
from pathlib import Path

lib = C.CDLL(str(Path(__file__).resolve().parents[1] / "bin/linux-x64/msuo_client.so"))
P, S, I = C.c_void_p, C.c_char_p, C.c_int32
CB = C.CFUNCTYPE(None, P, S)
def bind(name, args, rest=I):
    fn = getattr(lib, "msuo_" + name)
    fn.argtypes, fn.restype = args, rest
    return fn
create = bind("create_from_config", [S, C.POINTER(P)])
destroy = bind("destroy", [P])
get_port = bind("get_port", [P, C.POINTER(I)])
get_bound = bind("get_bound_port", [P, C.POINTER(I)])
report = bind("report_bound_port", [P, I])
get_status = bind("get_tunnel_status", [P, C.POINTER(I)])
get_endpoint = bind("get_endpoint", [P, C.POINTER(P)])
get_fields = bind("get_legacy_value_fields", [P, S, C.POINTER(P)])
get_token = bind("get_token", [P, C.POINTER(P)])
save = bind("save_token", [P, S])
load_config = bind("load_config", [P, S, C.POINTER(I)])
boot = bind("boot_cloudflare_tunnel", [P, C.POINTER(I)])
last = bind("last_error", [], P)
free = bind("free_string", [P], None)
load = bind("load", [P, S])
metadata = bind("set_metadata_dictionary", [P, S])
register = bind("set_custom_response_handler", [P, CB, P])
send = bind("send_legacy", [P, S, S, I])

def owned(p):
    assert p
    try: return C.string_at(p).decode()
    finally: free(p)

def ok(rc):
    assert rc == 0, owned(last()) if rc else ""

def qint(fn, h):
    n = I(-99)
    ok(fn(h, C.byref(n)))
    return n.value

def query(fn, h, *args):
    p = P()
    ok(fn(h, *args, C.byref(p)))
    return owned(p.value)

seen = []
class Fixture(BaseHTTPRequestHandler):
    def log_message(self, *_): pass
    def do_POST(self):
        seen.append((self.path, self.headers.get("Authorization"),
                     json.loads(self.rfile.read(int(self.headers["Content-Length"])))))
        raw = b'{"id":"unknown","type":"CUSTOM","value":{"AuthToken":"test-auth"}}'
        self.send_response(200)
        self.send_header("Content-Type","application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers(); self.wfile.write(raw)

with HTTPServer(("127.0.0.1", 0), Fixture) as server, tempfile.TemporaryDirectory() as tmp:
    threading.Thread(target=server.serve_forever, daemon=True).start()
    endpoint = f"http://127.0.0.1:{server.server_port}/Ingress"
    path = Path(tmp)/"Config.json"
    def config(port=5002, url=endpoint, enabled=False, token=""):
        return {"App":{"Network-to-Edge":{"Enabled":enabled,"Provider":{"Cloudflare":{"Token":token}}}},
                "MSUO-Client":{"Port":port,"Endpoint":url},
                "LegacyValueFields":{"SignUp":["E-Mail","Password"]}}
    def write(c):
        path.write_text(json.dumps(c), encoding="utf-8-sig")
        return str(path).encode()
    h = P()
    ok(create(write(config()), C.byref(h)))
    try:
        assert query(get_endpoint,h) == endpoint
        assert qint(get_port,h) == 5002
        assert qint(get_bound,h) == 0
        assert qint(get_status,h) == 0
        assert json.loads(query(get_fields,h,b"SignUp")) == ["E-Mail","Password"]
        assert query(get_fields,h,b"missing") == "null"
        assert report(h, 5003) == -1; owned(last())
        ok(report(h,5002)); assert qint(get_bound,h) == 5002
        ok(report(h,0)); assert qint(get_bound,h) == 0
        ok(save(h,b"existing-auth"))
        responses = []
        @CB
        def callback(ctx, raw): responses.append(json.loads(raw))
        schema = {"id":"Authenticate","type":"Page","value":None,"children":[
          {"id":"SignUp","type":"RegistrationForm","value":None,"children":[
           {"id":"E-Mail","type":"string","value":"hello@world","children":[]},
           {"id":"Password","type":"string","value":"HelloWorld!","children":[]}]}]}
        ok(load(h,json.dumps(schema).encode()))
        ok(metadata(h,b'{"SignUp":{"id":"SignUp","actions":["SignUp"]}}'))
        ok(register(h,callback,None))
        ok(send(h,b"SignUp",query(get_fields,h,b"SignUp").encode(),1))
        assert len(responses) == 1 and responses[0]["value"]["AuthToken"] == "test-auth"
        assert seen[0][0:2] == ("/Ingress","existing-auth")
        assert seen[0][2]["Data"]["value"] == {"E-Mail":"hello@world","Password":"HelloWorld!"}
        out = I()
        assert load_config(h,write(config(url="http://127.0.0.1:12345/Ingress")),C.byref(out)) == -1
        assert "new client" in owned(last())
        assert query(get_token,h) == "existing-auth" and query(get_endpoint,h) == endpoint
        assert qint(get_port,h) == 5002
        ok(load_config(h,write(config(0)),C.byref(out)))
        assert qint(get_port,h) == 0
        with socket.socket() as sock:
            sock.bind(("127.0.0.1",qint(get_port,h))); sock.listen()
            actual = sock.getsockname()[1]
            ok(report(h,actual))
            assert qint(get_bound,h) == actual != 0
            assert load_config(h,write(config(1)),C.byref(out)) == -1; owned(last())
            ok(report(h,0))
        ok(load_config(h,write({"App":{}}),C.byref(out)))
        assert qint(get_port,h) == 0 and query(get_endpoint,h) == endpoint
    finally:
        ok(destroy(h))

    for bad in [config(-1),config(65536),config("5002"),config(2.5),config(url="file:///tmp/x"),
                config(url="http://user:pass@localhost"),config(url="http://localhost/#fragment"),
                config(enabled=True),{"App":{}}, {"App":{},"MSUO-Client":{}}, []]:
        h = P(123)
        assert create(write(bad), C.byref(h)) == -1 and not h.value
        owned(last())
    path.write_text("{",encoding="utf-8")
    assert create(str(path).encode(), C.byref(h)) == -1 and not h.value; owned(last())
    # No tunnel may start with a dynamic port before a host binds it.
    ok(create(write(config(0,enabled=True,token="fixture-not-a-real-token")),C.byref(h)))
    try:
        assert qint(get_status,h) == 3
        assert qint(boot,h) == 3
    finally:
        ok(destroy(h))
    server.shutdown()
print("PASS native config, actual HTTP egress, projection, auth, invalid configs, fixed/dynamic host port and deferred tunnel")
