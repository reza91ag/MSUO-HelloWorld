"""Native C ABI integration test for sender -> target DUP -> actions."""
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
try:
    assert version()==1
    ok(create(f"http://127.0.0.1:{server.server_port}/Ingress".encode(),C.byref(h)))
    ok(register(h,custom,None));ok(save_token(h,b"fixture-token"));ok(load(h,enc(schema)))
    old={"id":"Old","actions":["OldAction"],"extra":42}
    ok(set_dictionary(h,enc({"Open":{"README.md":"OpenFile"},"Delete":{"README.md":["DeleteFile","Audit"]},"Old":old})))
    ok(send(h,b"Open"));expect(row1,["OpenFile"])
    ok(send_custom(h,b"Delete"));expect(row1,["DeleteFile","Audit"]);assert responses[-1]==row1
    ok(send_legacy(h,b"Delete",b"[]",1));expect(row1,["DeleteFile","Audit"],legacy=True);assert responses[-1]==row1
    ok(send(h,b"Old"));assert calls[-1][0]["metadata"]==old
    # Runtime row selection updates metadata through the existing export; target
    # needs no separate entry. The current row's value is resolved at dispatch.
    ok(set_binding(h,b"Open",enc({"src":"OpenDirectory"})))
    updated=node("src","Row",{"name":"updated","kind":"directory"})
    ok(set_value(h,b"src",enc(updated["value"])))
    ok(send(h,b"Open"));expect(updated,["OpenDirectory"])
    ok(set_binding(h,b"Open",enc({"Other":"OpenOther"})))
    ok(send(h,b"Open"));expect(node("Other","Row",{"name":"Other"}),["OpenOther"],"OtherPage")
    ok(set_dictionary(h,enc({"Open":json.dumps({"src":["OpenDirectory"]})})))
    ok(send(h,b"Open"));expect(updated,["OpenDirectory"])
    count=len(calls)
    for entry,reason in [({"src":"A","README.md":"B"},"exactly one"),({"src":[1]},"Invalid action"),({"missing":"OpenFile"},"Unknown DUP ID"),({},"No target DUP binding")]:
        ok(set_binding(h,b"Open",enc(entry)));assert send(h,b"Open")!=0 and reason in error(),error()
        assert len(calls)==count
    ok(set_binding(h,b"Open",enc({"README.md":"OpenFile"})));ok(remove(h,b"README.md"))
    assert send(h,b"Open")!=0 and "Unknown DUP ID" in error();assert len(calls)==count
    ok(set_binding(h,b"Open",enc({"src":"OpenDirectory"})));ok(send(h,b"Open"));expect(updated,["OpenDirectory"])
    assert len(calls)==count+1
    print("PASS: native sender/data/action binding, both wire formats, old metadata, dynamic rebinding, failures, callbacks and headers.")
finally:
    if h: ok(destroy(h))
    server.shutdown();server.server_close()
