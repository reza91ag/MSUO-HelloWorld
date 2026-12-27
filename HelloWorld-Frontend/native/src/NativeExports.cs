using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace MSUO.Client.Native;

public static unsafe class NativeExports
{
    private const int Ok = 0, Error = -1;
    private static long _nextHandle;
    private static readonly ConcurrentDictionary<nint, Session> Sessions = new();
    [ThreadStatic] private static string? _lastError;

    // Deliver queued notifications after the mutation has fully committed.
    // In particular, HTTP ingress can run on a .NET worker while the ABI caller
    // waits. Foreign callbacks run on the original ABI calling thread instead.
    private sealed class NativeClient : MSUOClient
    {
        private readonly Action<JsonElement> _custom;
        public NativeClient(Uri endpoint, Action<JsonElement> custom)
            : base(new Data("__msuo_uninitialized__", "object", null), endpoint)
        {
            _custom = custom;
        }
        public override void CustomRoute(JsonElement response) => _custom(response);
    }

    private abstract record Event;
    private sealed record ChangedEvent(Subscription Observer, string Id) : Event;
    private sealed record CustomEvent(string Json) : Event;

    private sealed class Subscription : IObserver
    {
        public readonly Session Session;
        public readonly ulong Number;
        public readonly string Id;
        public readonly nint Context;
        public readonly nint CustomCallback;
        public Subscription(Session s, ulong number, string id, nint context, nint custom)
        {
            Session = s;
            Number = number;
            Id = id;
            Context = context;
            CustomCallback = custom;
        }
        public void Update(string id) => Session.Pending.Enqueue(new ChangedEvent(this, id));
    }

    private sealed class Session
    {
        public readonly object Gate = new();
        public readonly MSUOClient Client;
        public readonly ConcurrentQueue<Event> Pending = new();
        public readonly Dictionary<ulong, Subscription> Subscriptions = new();
        public nint Dispatcher;
        public nint CustomResponseHandler;
        public nint CustomResponseContext;
        public ulong NextSubscription;
        public bool Closed;
        public bool Dispatching;

        public Session(Uri endpoint)
        {
            Client = new NativeClient(endpoint, data =>
                Pending.Enqueue(new CustomEvent(data.GetRawText())));
        }

        public ulong Subscribe(string id, nint context, nint custom)
        {
            if (Dispatcher == 0)
                throw new InvalidOperationException("Register the standard observer dispatcher before subscribing.");

            var number = checked(++NextSubscription);
            var observer = new Subscription(this, number, id, context, custom);
            Client.LiveJSON.Subscribe(id, observer);
            Subscriptions.Add(number, observer);
            return number;
        }

        public void Unsubscribe(ulong number)
        {
            if (!Subscriptions.Remove(number, out var observer))
                throw new InvalidOperationException("Unknown subscription ID.");
            Client.LiveJSON.Unsubscribe(observer.Id, observer);
        }

        public void Drain()
        {
            if (Dispatching) return;
            Dispatching = true;
            try
            {
                while (Pending.TryDequeue(out Event? ev))
                {
                    if (ev is ChangedEvent change)
                    {
                        Subscription observer = change.Observer;
                        if (!Subscriptions.ContainsKey(observer.Number)) continue;

                        // Standard update runs first, even when a custom hook exists.
                        Invoke(Dispatcher, observer.Context, change.Id);

                        // It is legal for the standard callback to unsubscribe itself.
                        // Do not call an optional hook whose context may have been freed.
                        if (observer.CustomCallback != 0 &&
                            Subscriptions.ContainsKey(observer.Number))
                            Invoke(observer.CustomCallback, observer.Context, change.Id);
                    }
                    else if (ev is CustomEvent custom && CustomResponseHandler != 0)
                    {
                        Invoke(CustomResponseHandler, CustomResponseContext, custom.Json);
                    }
                }
            }
            finally
            {
                Dispatching = false;
            }
        }

        private static void Invoke(nint function, nint context, string value)
        {
            if (function == 0) return;
            byte* valueUtf8 = Allocate(value);
            try
            {
                ((delegate* unmanaged[Cdecl]<nint, byte*, void>)function)(context, valueUtf8);
            }
            finally
            {
                Marshal.FreeCoTaskMem((nint)valueUtf8);
            }
        }
    }

    private static string Read(byte* value)
    {
        if (value == null) throw new ArgumentNullException(nameof(value));
        return Marshal.PtrToStringUTF8((nint)value)
            ?? throw new ArgumentException("Expected a UTF-8 string.");
    }

    private static byte* Allocate(string value) =>
        (byte*)Marshal.StringToCoTaskMemUTF8(value);

    private static Session Get(nint h) =>
        Sessions.TryGetValue(h, out var session)
            ? session : throw new InvalidOperationException("Unknown MSUO client handle.");

    private static int Fail(Exception ex)
    {
        _lastError = ex.Message;
        return Error;
    }

    private static void EnsureOpen(Session s)
    {
        if (s.Closed) throw new ObjectDisposedException("MSUO client");
    }

    // Only callback-thread reads and unsubscribe may be reentrant.
    // Cross-thread access is serialized by the session gate.
    private static int Run(nint h, Action<Session> operation, bool allowDuringCallback = false)
    {
        try
        {
            _lastError = null;
            var s = Get(h);
            lock (s.Gate)
            {
                EnsureOpen(s);
                if (s.Dispatching && !allowDuringCallback)
                    throw new InvalidOperationException("Mutations are not allowed inside an observer callback.");

                try { operation(s); }
                finally { s.Drain(); }
            }
            _lastError = null;
            return Ok;
        }
        catch (Exception ex) { return Fail(ex); }
    }

    private static int Query(nint h, byte** output, Func<Session, string> operation)
    {
        if (output == null) return Fail(new ArgumentNullException(nameof(output)));
        *output = null;
        return Run(h, s => *output = Allocate(operation(s)), allowDuringCallback: true);
    }

    [UnmanagedCallersOnly(EntryPoint = "msuo_abi_version", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int AbiVersion() => 1;

    [UnmanagedCallersOnly(EntryPoint = "msuo_create", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Create(byte* endpoint, nint* output)
    {
        if (output == null) return Fail(new ArgumentNullException(nameof(output)));
        *output = 0;
        try
        {
            _lastError = null;
            if (!Uri.TryCreate(Read(endpoint), UriKind.Absolute, out var uri)
                || (uri.Scheme != "https" && uri.Scheme != "http"))
                throw new ArgumentException("Expected an absolute HTTP(S) endpoint.");

            nint handle = checked((nint)Interlocked.Increment(ref _nextHandle));
            var session = new Session(uri);
            if (handle == 0 || !Sessions.TryAdd(handle, session))
            {
                session.Client.Dispose();
                throw new InvalidOperationException("MSUO handle allocation failed.");
            }
            *output = handle;
            return Ok;
        }
        catch (Exception ex) { return Fail(ex); }
    }

    [UnmanagedCallersOnly(EntryPoint = "msuo_create_from_config", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int CreateFromConfig(byte* path, nint* output)
    {
        if (output == null) return Fail(new ArgumentNullException(nameof(output)));
        *output = 0;
        Session? session = null;
        try
        {
            _lastError = null;
            var config = ClientConfiguration.Load(Read(path), requireClientSection: true);
            session = new Session(config.Endpoint!);
            session.Client.ApplyConfig(config);
            nint handle = checked((nint)Interlocked.Increment(ref _nextHandle));
            if (handle == 0 || !Sessions.TryAdd(handle, session))
                throw new InvalidOperationException("MSUO handle allocation failed.");
            *output = handle;
            return Ok;
        }
        catch (Exception ex) { session?.Client.Dispose(); return Fail(ex); }
    }

    [UnmanagedCallersOnly(EntryPoint = "msuo_get_endpoint", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetEndpoint(nint h, byte** output) =>
        Query(h, output, s => s.Client.Endpoint.AbsoluteUri);

    private static int QueryInt(nint h, int* output, Func<Session, int> operation)
    {
        if (output == null) return Fail(new ArgumentNullException(nameof(output)));
        *output = -1;
        return Run(h, s => *output = operation(s), allowDuringCallback: true);
    }

    [UnmanagedCallersOnly(EntryPoint = "msuo_get_port", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetPort(nint h, int* output) => QueryInt(h, output, s => s.Client.Port);

    [UnmanagedCallersOnly(EntryPoint = "msuo_get_bound_port", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetBoundPort(nint h, int* output) => QueryInt(h, output, s => s.Client.BoundPort);

    [UnmanagedCallersOnly(EntryPoint = "msuo_report_bound_port", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int ReportBoundPort(nint h, int port) => Run(h, s => s.Client.ReportBoundPort(port));

    [UnmanagedCallersOnly(EntryPoint = "msuo_get_tunnel_status", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetTunnelStatus(nint h, int* output) => QueryInt(h, output, s => (int)s.Client.TunnelStatus);

    [UnmanagedCallersOnly(EntryPoint = "msuo_get_legacy_value_fields", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetLegacyValueFields(nint h, byte* id, byte** output) =>
        Query(h, output, s => s.Client.GetLegacyValueFields(Read(id)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_destroy", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Destroy(nint h) => Run(h, s =>
    {
        s.Client.Dispose();
        s.Closed = true;
        s.Subscriptions.Clear();
        s.Pending.Clear();
        Sessions.TryRemove(h, out _);
    });

    [UnmanagedCallersOnly(EntryPoint = "msuo_load", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Load(nint h, byte* schemaOrPath) =>
        Run(h, s => s.Client.SetGlobalSchema(Read(schemaOrPath)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_modify", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Modify(nint h, byte* id, byte* json) =>
        Run(h, s => s.Client.ModifySchema(Read(id), Read(json)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_resolve", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Resolve(nint h, byte* id, byte** output) =>
        Query(h, output, s => s.Client.LiveJSON.Serialize(Read(id)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_add", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Add(nint h, byte* parentId, byte* json) =>
        Run(h, s => s.Client.AddSchema(Read(parentId), Read(json)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_remove", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Remove(nint h, byte* id) =>
        Run(h, s => s.Client.RemoveSchema(Read(id)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_get_value", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetValue(nint h, byte* id, byte** output) =>
        Query(h, output, s => s.Client.LiveJSON.Resolve(Read(id)).ValueToJson());

    [UnmanagedCallersOnly(EntryPoint = "msuo_set_value", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SetValue(nint h, byte* id, byte* valueJson) => Run(h, s =>
    {
        using var doc = JsonDocument.Parse(Read(valueJson));
        s.Client.LiveJSON.SetValue(Read(id), doc.RootElement);
    });

    [UnmanagedCallersOnly(EntryPoint = "msuo_set_metadata_dictionary", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SetMetadataDictionary(nint h, byte* json) =>
        Run(h, s => s.Client.SetMetadataDictionary(Read(json)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_set_metadata", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SetMetadata(nint h, byte* id, byte* json) =>
        Run(h, s => s.Client.SetMetadata(Read(id), Read(json)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_remove_metadata", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int RemoveMetadata(nint h, byte* id) =>
        Run(h, s => s.Client.RemoveMetadata(Read(id)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_save_token", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SaveToken(nint h, byte* token) =>
        Run(h, s => s.Client.Storage.SaveToken(Read(token)));

    [UnmanagedCallersOnly(EntryPoint = "msuo_get_token", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetToken(nint h, byte** output) =>
        Query(h, output, s => s.Client.Storage.GetToken());

    [UnmanagedCallersOnly(EntryPoint = "msuo_load_config", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int LoadConfig(nint h, byte* path, int* status)
    {
        if (status == null) return Fail(new ArgumentNullException(nameof(status)));
        *status = -1;
        return Run(h, s => *status = (int)s.Client.LoadConfig(Read(path)));
    }

    [UnmanagedCallersOnly(EntryPoint = "msuo_boot_cloudflare_tunnel", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int BootCloudflareTunnel(nint h, int* status)
    {
        if (status == null) return Fail(new ArgumentNullException(nameof(status)));
        *status = -1;
        return Run(h, s => *status = (int)s.Client.BootCloudflareTunnel());
    }

    // The send path and observer registration are independent.
    // Caller's thread blocks during HTTP; notifications run on that same thread.
    [UnmanagedCallersOnly(EntryPoint = "msuo_send", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Send(nint h, byte* id) =>
        Run(h, s => s.Client.SendAsync(Read(id)).GetAwaiter().GetResult());

    // Force custom handling for this response only. No persistent routing flag.
    [UnmanagedCallersOnly(EntryPoint = "msuo_send_custom", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SendCustom(nint h, byte* id) => Run(h, s =>
    {
        if (s.CustomResponseHandler == 0)
            throw new InvalidOperationException("Register a custom response handler before forcing custom routing.");
        s.Client.SendAsync(Read(id), forceCustomResponse: true).GetAwaiter().GetResult();
    });

    [UnmanagedCallersOnly(EntryPoint = "msuo_send_legacy", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SendLegacy(nint h, byte* id, byte* fieldsJson, int forceCustomResponse) => Run(h, s =>
    {
        if (forceCustomResponse != 0 && forceCustomResponse != 1)
            throw new ArgumentException("force_custom_response must be 0 or 1.");
        if (forceCustomResponse == 1 && s.CustomResponseHandler == 0)
            throw new InvalidOperationException("Register a custom response handler before forcing custom routing.");
        using var doc = JsonDocument.Parse(Read(fieldsJson));
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("Legacy value fields must be a JSON string array.");
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(item.GetString())
                || !fields.Add(item.GetString()!))
                throw new ArgumentException("Legacy value fields must be unique nonempty string IDs.");
        }
        s.Client.SendLegacyAsync(Read(id), fields, forceCustomResponse == 1).GetAwaiter().GetResult();
    });

    [UnmanagedCallersOnly(EntryPoint = "msuo_set_observer_dispatcher", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SetObserverDispatcher(nint h, nint dispatcher) => Run(h, s =>
    {
        if (dispatcher == 0 && s.Subscriptions.Count != 0)
            throw new InvalidOperationException("Unsubscribe all observers before clearing the dispatcher.");
        s.Dispatcher = dispatcher;
    });

    [UnmanagedCallersOnly(EntryPoint = "msuo_subscribe", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Subscribe(nint h, byte* id, nint context, nint custom, ulong* output)
    {
        if (output == null) return Fail(new ArgumentNullException(nameof(output)));
        *output = 0;
        return Run(h, s => *output = s.Subscribe(Read(id), context, custom));
    }

    [UnmanagedCallersOnly(EntryPoint = "msuo_unsubscribe", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Unsubscribe(nint h, ulong number) =>
        Run(h, s => s.Unsubscribe(number), allowDuringCallback: true);

    [UnmanagedCallersOnly(EntryPoint = "msuo_set_custom_response_handler", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int SetCustomResponseHandler(nint h, nint callback, nint context) => Run(h, s =>
    {
        s.CustomResponseHandler = callback;
        s.CustomResponseContext = context;
    });

    [UnmanagedCallersOnly(EntryPoint = "msuo_last_error", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte* LastError()
    {
        try { return Allocate(_lastError ?? ""); }
        catch { return null; }
    }

    [UnmanagedCallersOnly(EntryPoint = "msuo_free_string", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void FreeString(byte* output)
    {
        if (output != null) Marshal.FreeCoTaskMem((nint)output);
    }
}
