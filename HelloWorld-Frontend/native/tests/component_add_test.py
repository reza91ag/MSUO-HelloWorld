"""Native integration of atomic component (DUP + Metadata) insertion."""
import ctypes as C
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import threading
import sys

root = Path(__file__).resolve().parents[1]
lib = C.CDLL(str(root / ("bin/win-x64/msuo_client.dll" if sys.platform=="win32" else "bin/linux-x64/msuo_client.so")))
P,S,I=C.c_void_p,C.c_char_p,C.c_int32
CB=C.CFUNCTYPE(None,P,S)
def bind(name,args,rest=I):
    fn=getattr(lib,"msuo_"+name);fn.argtypes=args;fn.restype=rest;return fn
version=bind("abi_version",[])
create=bind("create",[S,C.POINTER(P)])
destroy=bind("destroy",[P])
load=bind("load",[P,S])
set_dictionary=bind("set_metadata_dictionary",[P,S])
set_binding=bind("set_metadata",[P,S,S])
set_value=bind("set_value",[P,S,S])
remove=bind("remove",[P,S])
add=bind("add",[P,S,S])
resolve=bind("resolve",[P,S,C.POINTER(P)])
dispatcher=bind("set_observer_dispatcher",[P,CB])
subscribe=bind("subscribe",[P,S,P,CB,C.POINTER(C.c_uint64)])
save_token=bind("save_token",[P,S])
send=bind("send",[P,S])
send_custom=bind("send_custom",[P,S])
send_legacy=bind("send_legacy",[P,S,S,I])
register=bind("set_custom_response_handler",[P,CB,P])
last=bind("last_error",[],P)
free=bind("free_string",[P],None)
def error():
    ptr=last()
    try: return C.string_at(ptr).decode() if ptr else ""
    finally:
        if ptr: free(ptr)
def ok(status):
    if status: raise AssertionError(error())
def enc(value):
    return json.dumps(value,separators=(",",":")).encode()
def node(id,type,value=None,children=None):
    return dict(id=id,type=type,value=value,children=children or [])
row1=node("README.md","Row",{"name":"README.md","kind":"file"})
row2=node("src","Row",{"name":"src","kind":"directory"})
schema=node("App","App",children=[
    node("Page","Page",children=[node("Open","Button","Open"),node("Delete","Button","Delete"),node("Old","Button","Old"),node("Files","Table",{},[row1,row2])]),
    node("OtherPage","Page",children=[node("Other","Row",{"name":"Other"})])
])
calls=[];responses=[]
class Fixture(BaseHTTPRequestHandler):
    def do_POST(self):
        body=json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        calls.append((body,dict(self.headers)))
        data=body.get("data") or body["Data"]
        result=enc(node(data["id"],data["type"],data["value"]))
        self.send_response(200);self.send_header("Content-Type","application/json")
        self.send_header("Content-Length",str(len(result)));self.end_headers();self.wfile.write(result)
    def log_message(self,*_): pass
server=HTTPServer(("127.0.0.1",0),Fixture)
threading.Thread(target=server.serve_forever,daemon=True).start()
h=P()
@CB
def custom(_ctx,raw): responses.append(json.loads(raw))
def expect(row,actions,page="Page",legacy=False):
    body,headers=calls[-1]
    expected=dict(row)
    if legacy: expected["children"]={}
    assert body=={("Data" if legacy else "data"):expected,("Metadata" if legacy else "metadata"):{"id":row["id"],"actions":actions}},body
    assert headers["Page"]==page and headers["App"]=="App",headers
    assert headers["Authorization" if legacy else "auth-token"]=="fixture-token",headers
def read(id):
    out=P()
    ok(resolve(h,id.encode(),C.byref(out)))
    try: return json.loads(C.string_at(out))
    finally: free(out)
def bundle(dup,metadata,parent="Page"):
    return add(h,parent.encode(),enc({"dup":dup,"metadata":metadata}))
def fail(status,reason):
    assert status!=0 and reason in error(),error()
observed=[]
@CB
def observe(_ctx,id):
    try: observed.append(read(id.decode()))
    except Exception as e: observed.append(str(e))
try:
    assert version()==1
    ok(create(f"http://127.0.0.1:{server.server_port}/Ingress".encode(),C.byref(h)))
    ok(save_token(h,b"fixture-token"));ok(load(h,enc(schema)))
    ok(dispatcher(h,observe))
    sub=C.c_uint64()
    ok(subscribe(h,b"OpenFileButton",None,CB(),C.byref(sub)))
    button=node("OpenFileButton","Button","Open")
    ok(bundle(button,{"README.md":["OpenFile","Audit"]}))
    assert read(button["id"])==button and observed==[button],observed
    ok(send(h,b"OpenFileButton"));expect(row1,["OpenFile","Audit"])
    # Failed replacement cannot silently overwrite the original binding.
    fail(bundle(button,{"src":"Bad"}),"already exists")
    ok(send(h,b"OpenFileButton"));expect(row1,["OpenFile","Audit"])
    ok(set_binding(h,b"OpenFileButton",enc({"src":"OpenDirectory"})))
    ok(send(h,b"OpenFileButton"));expect(row2,["OpenDirectory"])
    # Self-send and old metadata form work through the same component API.
    n=node("NewRow","Row",{"name":"new"})
    ok(bundle(n,{"NewRow":"OpenRow"},"Files"))
    ok(send(h,b"NewRow"));expect(n,["OpenRow"])
    legacy=node("LegacyBundle","Button","Legacy")
    ok(bundle(legacy,{"id":"LegacyBundle","actions":["Action"]}))
    ok(send(h,b"LegacyBundle"));expect(legacy,["Action"])
    # Target can be created after sender; no network on unresolved sends.
    future=node("FutureTrigger","Button")
    ok(bundle(future,{"Later":"Action"}))
    count=len(calls)
    fail(send(h,b"FutureTrigger"),"Unknown DUP ID")
    assert len(calls)==count
    later=node("Later","Row",{"name":"later"})
    ok(add(h,b"Files",enc(later)))
    ok(send(h,b"FutureTrigger"));expect(later,["Action"])
    # Malformed bindings / invalid parent don't create orphan registrations.
    for id,entry,parent,reason in [
        ("Invalid",{"src":[1]},"Page","Invalid action"),
        ("Multiple",{"src":"A","README.md":"B"},"Page","exactly one"),
        ("BadParent",{"src":"A"},"missing","Unknown DUP ID"),
        ("WrongLegacy",{"id":"wrong","actions":["A"]},"Page","identify its DUP"),
    ]:
        n=node(id,"Button")
        fail(bundle(n,entry,parent),reason)
        out=P(); fail(resolve(h,id.encode(),C.byref(out)),"Unknown DUP ID")
        ok(add(h,b"Page",enc(n)))
        fail(send(h,id.encode()),"Missing metadata")
    # Component-owned bindings are removed with their DUP, including descendants.
    ok(remove(h,b"OpenFileButton"))
    ok(add(h,b"Page",enc(button)))
    fail(send(h,b"OpenFileButton"),"Missing metadata")
    ok(add(h,b"Page",enc(node("Group","Container"))))
    child=node("Child","Button")
    ok(bundle(child,{"Child":"Action"},"Group"))
    ok(remove(h,b"Group"));ok(add(h,b"Page",enc(child)))
    fail(send(h,b"Child"),"Missing metadata")
    # Separately managed legacy metadata remains separate.
    old=node("Old","Button","Old")
    ok(set_binding(h,b"Old",enc({"id":"Old","actions":["OldAction"]})))
    ok(remove(h,b"Old"));ok(add(h,b"Page",enc(old)))
    ok(send(h,b"Old"));expect(old,["OldAction"])
    ok(bundle(node("Reloaded","Button"),{"Reloaded":"Action"}))
    ok(load(h,enc(schema)));ok(add(h,b"Page",enc(node("Reloaded","Button"))))
    fail(send(h,b"Reloaded"),"Missing metadata")
    ok(send(h,b"Old"));expect(old,["OldAction"])
    print("PASS: native component insertion, paired binding, current target resolution, observer, validation, lifecycle, legacy add/send.")
finally:
    if h: ok(destroy(h))
    server.shutdown();server.server_close()
