using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MSUO.Client.Native;

// Exercise the actual UnmanagedCallersOnly entrypoints using Cdecl function
// pointers. This can run using the managed SDK, without an installed AOT pack.
static unsafe class Test
{
    static int checks;
    static readonly ConcurrentQueue<JsonElement> customResponses = new();
    static byte* Utf8(string s) => (byte*)Marshal.StringToCoTaskMemUTF8(s);
    static string Error()
    {
        delegate* unmanaged[Cdecl]<byte*> last = &NativeExports.LastError;
        delegate* unmanaged[Cdecl]<byte*, void> free = &NativeExports.FreeString;
        byte* ptr = last();
        try { return Marshal.PtrToStringUTF8((nint)ptr) ?? ""; }
        finally { free(ptr); }
    }
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL: " + label);
        checks++; Console.WriteLine("PASS: " + label);
    }
    static void Ok(int status)
    {
        if (status != 0) throw new Exception(Error());
    }
    static int Call(delegate* unmanaged[Cdecl]<nint, byte*, int> fn, nint h, string arg)
    {
        byte* p=Utf8(arg);
        try{return fn(h,p);} finally{Marshal.FreeCoTaskMem((nint)p);}
    }
    static int Call2(delegate* unmanaged[Cdecl]<nint,byte*,byte*,int> fn,nint h,string a,string b)
    {
        byte* p=Utf8(a);byte* q=Utf8(b);
        try{return fn(h,p,q);}finally{Marshal.FreeCoTaskMem((nint)p);Marshal.FreeCoTaskMem((nint)q);}
    }
    static int Legacy(nint h,string id,string fields,int custom)
    {
        delegate* unmanaged[Cdecl]<nint,byte*,byte*,int,int> fn=&NativeExports.SendLegacy;
        byte* p=Utf8(id);byte* q=Utf8(fields);
        try{return fn(h,p,q,custom);}finally{Marshal.FreeCoTaskMem((nint)p);Marshal.FreeCoTaskMem((nint)q);}
    }
    [UnmanagedCallersOnly(CallConvs=new[]{typeof(CallConvCdecl)})]
    static void Custom(nint context,byte* json)
    {
        using var doc=JsonDocument.Parse(Marshal.PtrToStringUTF8((nint)json)!);
        customResponses.Enqueue(doc.RootElement.Clone());
    }
    static void Main()
    {
        const string schema = """
        {"id":"App","type":"App","value":null,"children":[
          {"id":"Page","type":"Page","value":null,"children":[
            {"id":"Open","type":"Button","value":"Open","children":[]},
            {"id":"Delete","type":"Button","value":"Delete","children":[]},
            {"id":"Legacy","type":"Button","value":"Legacy","children":[]},
            {"id":"Files","type":"Table","value":{},"children":[
              {"id":"README.md","type":"Row","value":{"name":"README.md","kind":"file"},"children":[]},
              {"id":"src","type":"Row","value":{"name":"src","kind":"directory"},"children":[]}
            ]}
          ]},
          {"id":"OtherPage","type":"Page","value":null,"children":[{"id":"OtherRow","type":"Row","value":{"name":"other"},"children":[]}]}
        ]}
        """;
        var reservation=new TcpListener(IPAddress.Loopback,0);
        reservation.Start(); int port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();
        string url=$"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(url);listener.Start();
        var requests=new ConcurrentQueue<(JsonElement Body,string? App,string? Page,string? Auth,string? LegacyAuth)>();
        var worker=Task.Run(()=>{
            try {
                while(listener.IsListening){
                    var ctx=listener.GetContext();
                    using var reader=new StreamReader(ctx.Request.InputStream);
                    using var json=JsonDocument.Parse(reader.ReadToEnd());
                    var payload=json.RootElement.Clone();
                    requests.Enqueue((payload,ctx.Request.Headers["App"],ctx.Request.Headers["Page"],ctx.Request.Headers["auth-token"],ctx.Request.Headers["Authorization"]));
                    var data=payload.TryGetProperty("data",out var canonical)?canonical:payload.GetProperty("Data");
                    // Return the concrete DUP, not the trigger. Convert legacy
                    // leaf children back to the canonical array in the fixture.
                    byte[] response=Encoding.UTF8.GetBytes($"{{\"id\":{JsonSerializer.Serialize(data.GetProperty("id").GetString())},\"type\":{JsonSerializer.Serialize(data.GetProperty("type").GetString())},\"value\":{data.GetProperty("value").GetRawText()},\"children\":[]}}");
                    ctx.Response.ContentType="application/json";ctx.Response.ContentLength64=response.Length;
                    ctx.Response.OutputStream.Write(response);ctx.Response.Close();
                }
            }catch(HttpListenerException) when(!listener.IsListening){}
             catch(ObjectDisposedException) when(!listener.IsListening){}
        });
        nint h=0;
        delegate* unmanaged[Cdecl]<byte*,nint*,int> create=&NativeExports.Create;
        delegate* unmanaged[Cdecl]<nint,int> destroy=&NativeExports.Destroy;
        delegate* unmanaged[Cdecl]<nint,byte*,int> send=&NativeExports.Send;
        delegate* unmanaged[Cdecl]<nint,byte*,int> sendCustom=&NativeExports.SendCustom;
        delegate* unmanaged[Cdecl]<nint,byte*,int> setDictionary=&NativeExports.SetMetadataDictionary;
        delegate* unmanaged[Cdecl]<nint,byte*,byte*,int> setBinding=&NativeExports.SetMetadata;
        delegate* unmanaged[Cdecl]<nint,byte*,byte*,int> setValue=&NativeExports.SetValue;
        delegate* unmanaged[Cdecl]<nint,byte*,int> remove=&NativeExports.Remove;
        delegate* unmanaged[Cdecl]<nint,nint,nint,int> register=&NativeExports.SetCustomResponseHandler;
        delegate* unmanaged[Cdecl]<int> version=&NativeExports.AbiVersion;
        byte* endpoint=Utf8(url+"Ingress");
        try {
            Check(version()==1,"ABI version stays 1");
            nint created=0;Ok(create(endpoint,&created));h=created;Ok(Call(&NativeExports.Load,h,schema));Ok(Call(&NativeExports.SaveToken,h,"fixture-token"));
            Ok(register(h,(nint)(delegate* unmanaged[Cdecl]<nint,byte*,void>)&Custom,0));
            Ok(Call(setDictionary,h,"""{"Open":{"README.md":"OpenFile"},"Delete":{"README.md":["DeleteFile","Audit"]},"Legacy":{"id":"Legacy","actions":["OldAction"],"extra":42}}"""));
            void Verify(string id,string action,string page="Page",bool legacy=false)
            {
                Check(requests.TryDequeue(out var req),"one HTTP request for "+id);
                var data=req.Body.GetProperty(legacy?"Data":"data");
                var md=req.Body.GetProperty(legacy?"Metadata":"metadata");
                Check(data.GetProperty("id").GetString()==id && md.GetProperty("id").GetString()==id,"wire data and metadata identity = "+id);
                Check(md.GetProperty("actions")[0].GetString()==action,"resolved action = "+action);
                Check(req.App=="App"&&req.Page==page,"headers follow resolved target");
                Check(legacy? req.LegacyAuth=="fixture-token":req.Auth=="fixture-token","auth envelope unchanged");
            }
            Ok(Call(send,h,"Open"));Verify("README.md","OpenFile");
            Ok(Call(sendCustom,h,"Delete"));Verify("README.md","DeleteFile");
            Check(customResponses.TryDequeue(out var response)&&response.GetProperty("id").GetString()=="README.md","custom callback receives target DUP");
            // Ordinary legacy entry remains identical, including extra fields.
            Ok(Call(send,h,"Legacy"));
            Check(requests.TryDequeue(out var older)&&older.Body.GetProperty("metadata").GetProperty("extra").GetInt32()==42&&older.Body.GetProperty("data").GetProperty("id").GetString()=="Legacy","legacy metadata preserved verbatim semantically");
            // Change the selected target without changing the sender ID or requiring
            // the target's own binding. A separate dictionary entry is not needed.
            Ok(Call2(setBinding,h,"Open","""{"src":["OpenDirectory"]}"""));
            Ok(Call2(setValue,h,"src","""{"name":"updated","kind":"directory"}"""));
            Ok(Call(send,h,"Open"));Verify("src","OpenDirectory");
            Ok(Call2(setBinding,h,"Open","""{"OtherRow":"OpenOther"}"""));
            Ok(Call(send,h,"Open"));Verify("OtherRow","OpenOther","OtherPage");
            Ok(Call2(setBinding,h,"Open","""{"README.md":["OpenFile","Audit"]}"""));
            Ok(Legacy(h,"Open","[]",1));
            Check(requests.TryPeek(out var legacyWire)&&legacyWire.Body.GetProperty("Metadata").GetProperty("actions").GetArrayLength()==2&&legacyWire.Body.GetProperty("Metadata").GetProperty("actions")[1].GetString()=="Audit","ordered actions and legacy projection");
            Verify("README.md","OpenFile",legacy:true);
            Check(customResponses.TryDequeue(out var legacyResp)&&legacyResp.GetProperty("id").GetString()=="README.md","legacy forced callback unchanged");
            // String-encoded metadata dictionary entries supported by older Studio.
            Ok(Call(setDictionary,h,"""{"Open":"{\"src\":\"OpenDirectory\"}"}"""));
            Ok(Call(send,h,"Open"));Verify("src","OpenDirectory");
            // Error before transport; another send remains possible afterward.
            void Reject(string entry,string message)
            {
                Ok(Call2(setBinding,h,"Open",entry));
                Check(Call(send,h,"Open")!=0&&Error().Contains(message)&&requests.IsEmpty,"reject without dispatch: "+message);
            }
            Reject("""{"README.md":["OpenFile"],"src":["OpenDirectory"]}""","exactly one");
            Reject("""{"README.md":[7]}""","Invalid action");
            Reject("""{"missing":"OpenFile"}""","Unknown DUP ID");
            Reject("""{}""","No target DUP binding");
            Ok(Call2(setBinding,h,"Open","""{"README.md":"OpenFile"}"""));
            Ok(Call(remove,h,"README.md"));
            Check(Call(send,h,"Open")!=0&&Error().Contains("Unknown DUP ID")&&requests.IsEmpty,"removed target never sends stale data");
            Ok(Call2(setBinding,h,"Open","""{"src":"OpenDirectory"}"""));
            Ok(Call(send,h,"Open"));Verify("src","OpenDirectory");
            Check(requests.IsEmpty,"no spurious or duplicate requests");
            Console.WriteLine($"PASS: {checks} assertions through Cdecl entrypoints (managed runtime, local HTTP fixture).");
        } finally {
            if(h!=0)Ok(destroy(h));
            Marshal.FreeCoTaskMem((nint)endpoint);
            listener.Stop();worker.GetAwaiter().GetResult();
        }
    }
}
