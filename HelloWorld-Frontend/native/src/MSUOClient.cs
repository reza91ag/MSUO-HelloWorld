#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.IO;

namespace MSUO.Client;

// Runtime observer contract. Never serialized.
public interface IObserver
{
    void Update(string id);
}

public sealed class Notifier
{
    private readonly Dictionary<string, HashSet<IObserver>> _observers =
        new(StringComparer.Ordinal);

    public void Subscribe(string id, IObserver observer)
    {
        if (!_observers.TryGetValue(id, out var observers))
        {
            observers = new HashSet<IObserver>();
            _observers.Add(id, observers);
        }

        observers.Add(observer);
    }

    public void Unsubscribe(string id, IObserver observer)
    {
        if (!_observers.TryGetValue(id, out var observers)) return;

        observers.Remove(observer);
        if (observers.Count == 0) _observers.Remove(id);
    }

    public void Notify(string id)
    {
        if (!_observers.TryGetValue(id, out var observers)) return;

        // Snapshot: observers may unsubscribe while being notified.
        foreach (var observer in observers.ToArray())
            observer.Update(id);
    }
}

// Recursive DUP. Values may be any JSON value. Structured values are opaque
// data, not indexed DUP children.
public sealed class Data
{
    public string Id { get; }
    public string Type { get; }

    private object? _value;
    internal readonly List<Data> MutableChildren;
    internal LiveJSON? Owner;

    public Data(string id, string type, object? value,
        IEnumerable<Data>? children = null)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Type = type ?? throw new ArgumentNullException(nameof(type));
        _value = NormalizeValue(value);
        MutableChildren = children?.ToList() ?? new List<Data>();
    }

    private static object? NormalizeValue(object? value)
    {
        // Snapshot managed JSON nodes. No caller-owned mutable data is retained.
        if (value is JsonNode node)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
                node.WriteTo(writer);
            using var document = JsonDocument.Parse(stream.ToArray());
            return NormalizeValue(document.RootElement);
        }

        // CLR scalars accepted directly; decoded JSON numbers use Int64/Double.
        // Clone objects/arrays before their source JsonDocument is disposed.
        // JsonElement is immutable and preserves nested JSON numbers exactly.
        if (value is JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Number when element.TryGetInt64(out long n) => n,
                JsonValueKind.Number => NormalizeValue(element.GetDouble()),
                JsonValueKind.Object or JsonValueKind.Array => element.Clone(),
                _ => throw new ArgumentException("Expected a defined JSON value.")
            };
        }

        return value switch
        {
            null => null,
            string s => s,
            bool b => b,
            sbyte n => (long)n,
            byte n => (long)n,
            short n => (long)n,
            ushort n => (long)n,
            int n => (long)n,
            uint n => (long)n,
            long n => n,
            ulong n when n <= (ulong)long.MaxValue => (long)n,
            ulong n => (decimal)n,
            decimal n => n,
            float n when float.IsFinite(n) => (double)n,
            double n when double.IsFinite(n) => n,
            float or double => throw new ArgumentException("Non-finite JSON number."),
            _ => throw new ArgumentException("Expected a JSON-compatible scalar, JsonElement or JsonNode.")
        };
    }

    private static bool ValueEquals(object? a, object? b)
    {
        if (Equals(a, b)) return true;

        // Semantic deep equality: object property order is immaterial, array
        // order matters, nested JSON numbers compare without double rounding.
        if (a is JsonElement left && b is JsonElement right)
            return StructuredEquals(left, right);

        // Match Dart's equality between an integral and floating-point value
        // without rounding a large integral value to a double.
        static bool LongEqualsDouble(long integer, double real) =>
            real >= long.MinValue && real < 9223372036854775808d &&
            Math.Truncate(real) == real && integer == (long)real;

        return (a, b) switch
        {
            (long l, double d) => LongEqualsDouble(l, d),
            (double d, long l) => LongEqualsDouble(l, d),
            (long l, decimal m) => l == m,
            (decimal m, long l) => m == l,
            (double d, decimal m) => DecimalEqualsDouble(m, d),
            (decimal m, double d) => DecimalEqualsDouble(m, d),
            _ => false
        };
    }

    // Use an explicit work stack. JsonElement.DeepEquals uses recursive runtime
    // stack checks that can report insufficient stack on foreign FFI threads
    // (notably Node/Koffi), even for shallow JSON objects.
    private static bool StructuredEquals(JsonElement left, JsonElement right)
    {
        var pending = new Stack<(JsonElement Left, JsonElement Right)>();
        pending.Push((left, right));
        while (pending.TryPop(out var pair))
        {
            var a = pair.Left;
            var b = pair.Right;
            if (a.ValueKind != b.ValueKind) return false;
            switch (a.ValueKind)
            {
                case JsonValueKind.Object:
                    // Queue duplicate property occurrences by name, if present.
                    // Ordinary object property order is irrelevant; names are
                    // case-sensitive, and repeated occurrences are compared in order.
                    var fields = new Dictionary<string, Queue<JsonElement>>(StringComparer.Ordinal);
                    int remaining = 0;
                    foreach (var property in b.EnumerateObject())
                    {
                        if (!fields.TryGetValue(property.Name, out var values))
                            fields[property.Name] = values = new Queue<JsonElement>();
                        values.Enqueue(property.Value);
                        remaining++;
                    }
                    foreach (var property in a.EnumerateObject())
                    {
                        if (!fields.TryGetValue(property.Name, out var values) ||
                            !values.TryDequeue(out var value)) return false;
                        pending.Push((property.Value, value));
                        remaining--;
                    }
                    if (remaining != 0) return false;
                    break;
                case JsonValueKind.Array:
                    if (a.GetArrayLength() != b.GetArrayLength()) return false;
                    var other = b.EnumerateArray();
                    foreach (var item in a.EnumerateArray())
                    {
                        other.MoveNext();
                        pending.Push((item, other.Current));
                    }
                    break;
                case JsonValueKind.String:
                    if (!string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal)) return false;
                    break;
                case JsonValueKind.Number:
                    if (NormalizeJsonNumber(a.GetRawText()) != NormalizeJsonNumber(b.GetRawText())) return false;
                    break;
                case JsonValueKind.Null:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    // Exact equality for JSON number tokens: coefficient and base-10 exponent.
    // Avoid converting large integers and high precision decimals to doubles.
    // JSON has already validated each input token.
    private static (bool Negative, string Digits, BigInteger Exponent) NormalizeJsonNumber(string token)
    {
        int e = token.IndexOfAny(new[] { 'e', 'E' });
        string coefficient = e < 0 ? token : token[..e];
        BigInteger exponent = e < 0 ? BigInteger.Zero :
            BigInteger.Parse(token.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        bool negative = coefficient[0] == '-';
        if (negative) coefficient = coefficient[1..];
        int point = coefficient.IndexOf('.');
        if (point >= 0)
        {
            exponent -= coefficient.Length - point - 1;
            coefficient = coefficient.Remove(point, 1);
        }
        int first = 0;
        while (first < coefficient.Length && coefficient[first] == '0') first++;
        if (first == coefficient.Length) return (false, "0", BigInteger.Zero);
        int last = coefficient.Length - 1;
        while (coefficient[last] == '0') last--;
        exponent += coefficient.Length - last - 1;
        return (negative, coefficient.Substring(first, last - first + 1), exponent);
    }

    private static bool DecimalEqualsDouble(decimal number, double real)
    {
        try { return (decimal)real == number && (double)number == real; }
        catch (OverflowException) { return false; }
    }

    public object? Value
    {
        get => _value;
        set
        {
            object? normalized = NormalizeValue(value);
            if (ValueEquals(_value, normalized)) return;
            _value = normalized;
            Owner?.Changed(Id);
        }
    }

    public IReadOnlyList<Data> Children => Array.AsReadOnly(MutableChildren.ToArray());

    public static Data FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return FromJson(document.RootElement);
    }

    public static Data FromJson(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("DUP must be a JSON object.");

        string id = json.GetProperty("id").GetString()
            ?? throw new ArgumentException("Expected a string ID.");
        string type = json.GetProperty("type").GetString()
            ?? throw new ArgumentException("Expected a string type.");

        var children = new List<Data>();
        if (json.TryGetProperty("children", out JsonElement nodes)
            && nodes.ValueKind != JsonValueKind.Null)
        {
            if (nodes.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Children must be an array.");

            foreach (JsonElement child in nodes.EnumerateArray())
                children.Add(FromJson(child));
        }

        // Constructor normalizes and snapshots the JSON value once.
        return new Data(id, type,
            json.TryGetProperty("value", out JsonElement value) ? value : null,
            children);
    }

    // Write the original DUP shape explicitly, without reflection-based JSON serialization.
    public void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("id", Id);
        writer.WriteString("type", Type);
        writer.WritePropertyName("value");

        WriteValueJson(writer);

        writer.WriteStartArray("children");
        foreach (Data child in MutableChildren)
            child.WriteJson(writer);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private void WriteValueJson(Utf8JsonWriter writer)
    {
        switch (_value)
        {
            case null: writer.WriteNullValue(); break;
            case string s: writer.WriteStringValue(s); break;
            case bool b: writer.WriteBooleanValue(b); break;
            case long n: writer.WriteNumberValue(n); break;
            case double n: writer.WriteNumberValue(n); break;
            case decimal n: writer.WriteNumberValue(n); break;
            case JsonElement structured: structured.WriteTo(writer); break;
            default: throw new InvalidOperationException("Unsupported JSON value.");
        }
    }

    // Value-only access, without serializing the containing subtree.
    public string ValueToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            WriteValueJson(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            WriteJson(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

public sealed class LiveJSON
{
    private Data _root;
    public Data Root => _root;

    public Notifier Notifier { get; } = new();
    private readonly Dictionary<string, Data> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _parents = new(StringComparer.Ordinal);

    // Deduplicate notifications while preserving first-seen order.
    private readonly HashSet<string> _pendingIds = new(StringComparer.Ordinal);
    private readonly List<string> _pending = new();
    private int _batchDepth;

    public LiveJSON(Data root)
    {
        _root = root;
        ValidateTree(root, new HashSet<string>(StringComparer.Ordinal));
        Attach(root, null);
    }

    private static void ValidateTree(Data node, HashSet<string> ids)
    {
        if (node.Owner != null || !ids.Add(node.Id))
            throw new ArgumentException($"Duplicate ID or already owned node: {node.Id}");

        foreach (Data child in node.MutableChildren)
            ValidateTree(child, ids);
    }

    private void Attach(Data node, string? parent)
    {
        _nodes[node.Id] = node;
        node.Owner = this;

        if (parent != null) _parents[node.Id] = parent;

        foreach (Data child in node.MutableChildren)
            Attach(child, node.Id);
    }

    private void MarkPending(string id)
    {
        if (_pendingIds.Add(id)) _pending.Add(id);
    }

    private void Detach(Data node)
    {
        foreach (Data child in node.MutableChildren)
            Detach(child);

        _nodes.Remove(node.Id);
        _parents.Remove(node.Id);
        node.Owner = null;
        MarkPending(node.Id);
    }

    public Data Resolve(string id)
    {
        return Find(id)
            ?? throw new InvalidOperationException($"Unknown DUP ID: {id}");
    }

    // Return the actual live node, not a copy.
    public Data SetID(string id) => Resolve(id);

    // Find the nearest strict ancestor whose type is page.
    public string ResolvePage(string id)
    {
        Resolve(id);

        string? parentId = _parents.GetValueOrDefault(id);
        while (parentId != null)
        {
            Data parent = Resolve(parentId);
            if (parent.Type.Equals("page", StringComparison.OrdinalIgnoreCase))
                return parent.Id;

            parentId = _parents.GetValueOrDefault(parentId);
        }

        throw new InvalidOperationException($"No page ancestor for DUP: {id}");
    }

    // Resolve the nearest application ancestor from the live schema.
    // Page-only schemas remain supported; they have no App header.
    public string? ResolveApp(string id)
    {
        Resolve(id);

        string? parentId = _parents.GetValueOrDefault(id);
        while (parentId != null)
        {
            Data parent = Resolve(parentId);
            if (parent.Type.Equals("app", StringComparison.OrdinalIgnoreCase))
                return parent.Id;

            parentId = _parents.GetValueOrDefault(parentId);
        }

        return null;
    }

    public Data? Find(string id) => _nodes.GetValueOrDefault(id);
    public object? GetValue(string id) => Resolve(id).Value;
    public void SetValue(string id, object? value) => Resolve(id).Value = value;

    public void Subscribe(string id, IObserver observer) =>
        Notifier.Subscribe(id, observer);

    public void Unsubscribe(string id, IObserver observer) =>
        Notifier.Unsubscribe(id, observer);

    internal void Changed(string id)
    {
        string? current = id;
        while (current != null)
        {
            MarkPending(current);
            current = _parents.GetValueOrDefault(current);
        }

        if (_batchDepth == 0) Flush();
    }

    private void Flush()
    {
        string[] ids = _pending.ToArray();
        _pending.Clear();
        _pendingIds.Clear();

        foreach (string id in ids)
            Notifier.Notify(id);
    }

    private void CollectIds(Data node)
    {
        MarkPending(node.Id);
        foreach (Data child in node.MutableChildren)
            CollectIds(child);
    }

    // Validate the entire patch before mutating existing nodes.
    private void ValidatePatch(Data incoming, string? expectedParent)
    {
        Data? existing = Find(incoming.Id);

        if (existing != null)
        {
            if (_parents.GetValueOrDefault(incoming.Id) != expectedParent)
                throw new InvalidOperationException($"Cannot move existing DUP: {incoming.Id}");

            if (existing.Type != incoming.Type)
                throw new InvalidOperationException($"Target type mismatch: {incoming.Id}");
        }

        foreach (Data child in incoming.MutableChildren)
            ValidatePatch(child, incoming.Id);
    }

    // Preserve existing objects and children absent from the patch.
    private void ApplyPatch(Data incoming)
    {
        Data target = Resolve(incoming.Id);
        target.Value = incoming.Value;

        foreach (Data child in incoming.MutableChildren)
        {
            if (_nodes.ContainsKey(child.Id))
            {
                ApplyPatch(child);
            }
            else
            {
                target.MutableChildren.Add(child);
                Attach(child, target.Id);
                CollectIds(child);
                Changed(target.Id);
            }
        }
    }

    public void PatchSubtree(Data incoming)
    {
        Resolve(incoming.Id);
        ValidateTree(incoming, new HashSet<string>(StringComparer.Ordinal));
        ValidatePatch(incoming, _parents.GetValueOrDefault(incoming.Id));

        _batchDepth++;
        try
        {
            ApplyPatch(incoming);
        }
        finally
        {
            _batchDepth--;
            if (_batchDepth == 0) Flush();
        }
    }

    // Compatibility entry point: updates are non-destructive.
    public void ReplaceSubtree(Data incoming) => PatchSubtree(incoming);

    public void RemoveSchema(string id) => RemoveSchema(id, null);

    internal void RemoveSchema(string id, Action? afterDetach)
    {
        Data target = Resolve(id);
        string parentId = _parents.GetValueOrDefault(id)
            ?? throw new InvalidOperationException("Cannot remove the global schema root.");

        Data parent = Resolve(parentId);

        _batchDepth++;
        try
        {
            parent.MutableChildren.Remove(target);
            Detach(target);
            afterDetach?.Invoke();
            Changed(parentId);
        }
        finally
        {
            _batchDepth--;
            if (_batchDepth == 0) Flush();
        }
    }

    // Explicit insertion: the parent must exist and every new ID must be unused.
    public void AddSchema(string parentId, string json) =>
        AddSchema(parentId, Data.FromJson(json));

    public void AddSchema(string parentId, Data incoming) => AddSchema(parentId, incoming, null);

    // All insertion validation runs before the component binding is committed.
    // The callback executes while notifications are batched.
    internal void AddSchema(string parentId, Data incoming, Action? afterAttach)
    {
        Data parent = Resolve(parentId);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        ValidateTree(incoming, ids);
        foreach (string id in ids)
            if (_nodes.ContainsKey(id))
                throw new InvalidOperationException($"DUP ID already exists: {id}");

        _batchDepth++;
        try
        {
            parent.MutableChildren.Add(incoming);
            Attach(incoming, parent.Id);
            afterAttach?.Invoke();
            CollectIds(incoming);
            Changed(parent.Id);
        }
        finally
        {
            _batchDepth--;
            if (_batchDepth == 0) Flush();
        }
    }

    // Explicit ID must match the root of the supplied patch.
    public void ModifySchema(string id, string json)
    {
        Data incoming = Data.FromJson(json);
        if (!string.Equals(id, incoming.Id, StringComparison.Ordinal))
            throw new ArgumentException("Patch root ID must match the target ID.");
        PatchSubtree(incoming);
    }

    // Deserialize a DUP and patch by root ID.
    public void ModifySchema(string json) => PatchSubtree(Data.FromJson(json));
    public void ModifySchema(JsonElement json) => PatchSubtree(Data.FromJson(json));

    // Preserve the LiveJSON instance and ID-based subscriptions.
    public void SetGlobalSchema(string schemaOrPath) => SetGlobalSchema(schemaOrPath, null);

    internal void SetGlobalSchema(string schemaOrPath, Action? afterReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaOrPath);
        var probe = schemaOrPath.AsSpan().TrimStart();
        // Also tolerate a BOM on a JSON string supplied directly.
        if (!probe.IsEmpty && probe[0] == '\uFEFF')
            probe = probe[1..].TrimStart();

        // A valid Global Schema is an object. Treat an opening array as JSON
        // too so invalid root types are rejected by the normal DUP parser.
        // Otherwise the caller supplied a path; preserve its original spelling.
        string json = !probe.IsEmpty && (probe[0] == '{' || probe[0] == '[')
            ? probe.ToString()
            : File.ReadAllText(schemaOrPath, new UTF8Encoding(false, true));

        // Both sources use the same validated, subscription-preserving load.
        SetGlobalSchema(Data.FromJson(json), afterReplace);
    }
    public void SetGlobalSchema(JsonElement json) => SetGlobalSchema(Data.FromJson(json), null);
    internal void SetGlobalSchema(JsonElement json, Action? afterReplace) =>
        SetGlobalSchema(Data.FromJson(json), afterReplace);

    private void SetGlobalSchema(Data incoming, Action? afterReplace)
    {
        ValidateTree(incoming, new HashSet<string>(StringComparer.Ordinal));

        _batchDepth++;
        try
        {
            Detach(_root);
            _root = incoming;
            Attach(incoming, null);
            afterReplace?.Invoke();
            CollectIds(incoming);
        }
        finally
        {
            _batchDepth--;
            if (_batchDepth == 0) Flush();
        }
    }

    public string Serialize(string id) => Resolve(id).ToJson();
    public static LiveJSON FromJson(string json) => new(Data.FromJson(json));
    public string ToJson() => _root.ToJson();
}

public sealed class MetadataPool
{
    private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);

    public void Register(string id, string json) => _entries[id] = json;

    public void SetDictionary(string json)
    {
        using var document = JsonDocument.Parse(json);
        SetDictionary(document.RootElement);
    }

    public void SetDictionary(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Expected a metadata dictionary.");

        var entries = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (JsonProperty entry in json.EnumerateObject())
        {
            entries[entry.Name] = entry.Value.ValueKind == JsonValueKind.String
                ? entry.Value.GetString()!
                : entry.Value.GetRawText();
        }

        _entries.Clear();
        foreach (var entry in entries) _entries.Add(entry.Key, entry.Value);
    }

    public string Resolve(string id)
    {
        return _entries.GetValueOrDefault(id)
            ?? throw new InvalidOperationException($"Missing metadata: {id}");
    }

    // Resolve the sender's declarative data/action binding into the existing
    // wire contract. The original metadata dictionary remains supported:
    // sender -> {id, actions, ...}. The new form is sender -> {DUP_ID: actions}.
    // No new wire format, callback, or C ABI argument is necessary.
    public (string DupId, string WireMetadata) ResolveBinding(string senderId) =>
        ResolveBinding(senderId, Resolve(senderId));

    internal static (string DupId, string WireMetadata) ResolveBinding(string senderId, string raw)
    {
        using var document = JsonDocument.Parse(raw);
        JsonElement entry = document.RootElement;
        if (entry.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Metadata for sender {senderId} must be a JSON object.");

        // Preserve the established id/actions metadata verbatim, including
        // additional application-specific metadata fields.
        if (entry.TryGetProperty("id", out var legacyId) &&
            legacyId.ValueKind == JsonValueKind.String &&
            entry.TryGetProperty("actions", out _))
            return (senderId, raw);

        // A send identifies one component, not a fan-out of requests.
        // Multiple actions for that component remain an ordered list.
        var targets = entry.EnumerateObject();
        if (!targets.MoveNext())
            throw new InvalidOperationException($"No target DUP binding for sender: {senderId}");
        JsonProperty target = targets.Current;
        if (targets.MoveNext())
            throw new InvalidOperationException($"Sender {senderId} must identify exactly one target DUP per send.");
        if (string.IsNullOrWhiteSpace(target.Name))
            throw new InvalidOperationException($"Missing target DUP ID for sender: {senderId}");

        var actions = new List<string>();
        void AddAction(JsonElement action)
        {
            if (action.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(action.GetString()))
                throw new InvalidOperationException($"Invalid action in binding for sender: {senderId}");
            actions.Add(action.GetString()!);
        }
        if (target.Value.ValueKind == JsonValueKind.String)
            AddAction(target.Value);
        else if (target.Value.ValueKind == JsonValueKind.Array)
            foreach (JsonElement action in target.Value.EnumerateArray()) AddAction(action);
        else
            throw new InvalidOperationException($"Action binding for sender {senderId} must be a string or a string array.");

        // Maintain the existing invariant that metadata.id denotes the DUP
        // that is being transmitted. The trigger is a local lookup key.
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", target.Name);
            writer.WriteStartArray("actions");
            foreach (string action in actions) writer.WriteStringValue(action);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return (target.Name, Encoding.UTF8.GetString(stream.ToArray()));
    }

    public void Remove(string id) => _entries.Remove(id);
}

public sealed class Ingress
{
    private readonly LiveJSON _liveJSON;
    private readonly Action<JsonElement> _customRoute;

    public Ingress(LiveJSON liveJSON, Action<JsonElement> customRoute)
    {
        _liveJSON = liveJSON;
        _customRoute = customRoute;
    }

    public void Receive(JsonElement response, bool forceCustomResponse = false)
    {
        if (response.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Response must be a JSON object.");

        // Preserve the canonical lowercase MSUO envelope; a bare response is
        // also supported. Custom dispatch happens BEFORE strict DUP parsing.
        JsonElement payload = response.TryGetProperty("data", out var data)
            ? data : response;

        if (forceCustomResponse)
        {
            _customRoute(payload);
            return;
        }

        string? id = null;
        string? type = null;
        if (payload.ValueKind == JsonValueKind.Object)
        {
            if (payload.TryGetProperty("id", out var idJson) &&
                idJson.ValueKind == JsonValueKind.String)
                id = idJson.GetString();

            if (payload.TryGetProperty("type", out var typeJson) &&
                typeJson.ValueKind == JsonValueKind.String)
                type = typeJson.GetString();
        }

        if (string.Equals(type, "custom", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(id) || _liveJSON.Find(id) == null)
        {
            _customRoute(payload);
            return;
        }

        // A known, non-custom component must still obey the strict DUP
        // contract. A malformed known component is an error, not a bypass.
        Data incoming = Data.FromJson(payload);
        _liveJSON.PatchSubtree(incoming);
    }
}

// Client-owned, in-memory token storage.
public sealed class Storage
{
    private string _token = "";
    public string GetToken() => _token;
    public void SaveToken(string token) => _token = token;
}

public sealed class Egress
{
    private readonly LiveJSON _liveJSON;
    private readonly MetadataPool _metadataPool;
    private readonly Uri _endpoint;
    private readonly HttpClient _transport;
    private readonly Storage _storage;

    public Egress(LiveJSON liveJSON, MetadataPool metadataPool, Uri endpoint,
        HttpClient transport, Storage storage)
    {
        _liveJSON = liveJSON;
        _metadataPool = metadataPool;
        _endpoint = endpoint;
        _transport = transport;
        _storage = storage;
    }

    public Task<JsonElement> SendAsync(string id) => SendAsync(id, null);

    // Non-null projection explicitly selects the deployed dictionary wire
    // format for this send. It never mutates the canonical LiveJSON DUP.
    internal async Task<JsonElement> SendAsync(string id, IReadOnlySet<string>? legacyValueFields)
    {
        // The sender must still exist in LiveJSON. Resolve the actual target
        // at dispatch time, so updated bindings, rows and values are used.
        _liveJSON.Resolve(id);
        var binding = _metadataPool.ResolveBinding(id);
        Data data = _liveJSON.Resolve(binding.DupId);
        string metadata = binding.WireMetadata;
        string token = _storage.GetToken();
        string pageId = _liveJSON.ResolvePage(binding.DupId);
        string? appId = _liveJSON.ResolveApp(binding.DupId);

        bool legacy = legacyValueFields != null;
        string payload = legacy
            ? "{\"Metadata\":" + metadata + ",\"Data\":" +
                SerializeLegacy(data, legacyValueFields!) + "}"
            : "{\"data\":" + data.ToJson() + ",\"metadata\":" + metadata + "}";

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        request.Content = new StringContent(payload, Encoding.UTF8);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        if (!request.Headers.TryAddWithoutValidation("Page", pageId))
            throw new InvalidOperationException("Unable to set MSUO page header.");
        if (appId != null && !request.Headers.TryAddWithoutValidation("App", appId))
            throw new InvalidOperationException("Unable to set MSUO app header.");
        if (legacy)
        {
            if (token.Length != 0 && !request.Headers.TryAddWithoutValidation("Authorization", token))
                throw new InvalidOperationException("Unable to set MSUO authorization header.");
        }
        else if (!request.Headers.TryAddWithoutValidation("auth-token", token))
            throw new InvalidOperationException("Unable to set MSUO authentication header.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using HttpResponseMessage response =
            await _transport.SendAsync(request, timeout.Token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"MSUO HTTP error: {(int)response.StatusCode}");

        string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Response must be a JSON object.");

        return document.RootElement.Clone();
    }

    private static string SerializeLegacy(Data data, IReadOnlySet<string> valueFields)
    {
        using var canonical = JsonDocument.Parse(data.ToJson());
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            WriteLegacyDup(writer, canonical.RootElement, valueFields);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteLegacyDup(Utf8JsonWriter writer, JsonElement node,
                                       IReadOnlySet<string>? valueFields)
    {
        var children = node.GetProperty("children").EnumerateArray().ToArray();
        var value = node.GetProperty("value");
        bool project = valueFields != null && valueFields.Count > 0;
        if (project)
        {
            if (value.ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("Legacy value projection requires a null root value.");
            foreach (string id in valueFields!)
            {
                JsonElement[] matches = children.Where(child => child.GetProperty("id").GetString() == id).ToArray();
                if (matches.Length != 1 || matches[0].GetProperty("children").GetArrayLength() != 0)
                    throw new InvalidOperationException($"Legacy value field must identify a direct leaf: {id}");
            }
        }

        writer.WriteStartObject();
        writer.WriteString("id", node.GetProperty("id").GetString());
        writer.WriteString("type", node.GetProperty("type").GetString());
        writer.WritePropertyName("value");
        if (project)
        {
            writer.WriteStartObject();
            foreach (var child in children)
            {
                string id = child.GetProperty("id").GetString()!;
                if (!valueFields!.Contains(id)) continue;
                writer.WritePropertyName(id);
                child.GetProperty("value").WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        else value.WriteTo(writer);

        writer.WriteStartObject("children");
        foreach (var child in children)
        {
            string id = child.GetProperty("id").GetString()!;
            if (project && valueFields!.Contains(id)) continue;
            writer.WritePropertyName(id);
            WriteLegacyDup(writer, child, null);
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

}

/// <summary>A declarative local component: one identified DUP and its sender metadata.
/// This wrapper is never serialized into LiveJSON or sent to the Kernel.</summary>
public sealed class Component
{
    public Data Dup { get; }
    public string Id => Dup.Id;
    public string MetadataJson { get; }

    public Component(Data dup, string metadataJson)
    {
        Dup = dup ?? throw new ArgumentNullException(nameof(dup));
        ArgumentNullException.ThrowIfNull(metadataJson);
        using var document = JsonDocument.Parse(metadataJson);
        JsonElement entry = document.RootElement;
        // Parse and validate the sender -> target -> actions declaration before
        // insertion. A target may be added later; send resolves it at dispatch.
        _ = MetadataPool.ResolveBinding(Dup.Id, metadataJson);
        // Bundled legacy metadata must describe its own component, and the
        // actions must be real strings. Standalone legacy metadata is unchanged.
        if (entry.TryGetProperty("id", out var legacyId) &&
            legacyId.ValueKind == JsonValueKind.String &&
            entry.TryGetProperty("actions", out var legacyActions))
        {
            if (legacyId.GetString() != Dup.Id ||
                legacyActions.ValueKind != JsonValueKind.Array ||
                legacyActions.EnumerateArray().Any(a => a.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(a.GetString())))
                throw new ArgumentException("Component legacy metadata must identify its DUP and contain an action string array.");
        }
        MetadataJson = metadataJson;
    }

    public static Component FromJson(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object ||
            json.EnumerateObject().Count() != 2 ||
            !json.TryGetProperty("dup", out var dup) ||
            !json.TryGetProperty("metadata", out var metadata))
            throw new ArgumentException("Expected a component object containing exactly dup and metadata.");
        return new Component(Data.FromJson(dup), metadata.ValueKind == JsonValueKind.String
            ? metadata.GetString()! : metadata.GetRawText());
    }
}

public class MSUOClient : IDisposable
{
    public LiveJSON LiveJSON { get; }
    public MetadataPool MetadataPool { get; } = new();
    // Only bindings introduced by bundled Component additions are owned by
    // the component lifetime. Legacy separately managed metadata is untouched.
    private readonly HashSet<string> _componentBindings = new(StringComparer.Ordinal);
    public Storage Storage { get; } = new();
    public Ingress Ingress { get; }
    public Egress Egress { get; }

    private readonly HttpClient _transport;
    private readonly object _gate = new();
    private bool _busy;
    private bool _disposed;
    private NetworkToEdgeConfig _edgeConfig = NetworkToEdgeConfig.Disabled;
    private readonly Uri _endpoint;
    private int? _configuredPort;
    private int _boundPort;
    private TunnelStartupResult _tunnelStatus;
    private Dictionary<string, string> _legacyFields = new(StringComparer.Ordinal);

    public Uri Endpoint => _endpoint;
    public int Port { get { lock (_gate) { CheckDisposed(); return _configuredPort ?? 0; } } }
    public int BoundPort { get { lock (_gate) { CheckDisposed(); return _boundPort; } } }
    public TunnelStartupResult TunnelStatus { get { lock (_gate) { CheckDisposed(); return _tunnelStatus; } } }

    // As with the Dart isolate, direct LiveJSON/Data/Notifier access must be
    // serialized by the host. This gate serializes client operations and ingress,
    // but does not make externally retained Data references thread-safe.
    public MSUOClient(Data root, Uri endpoint)
    {
        _endpoint = endpoint;
        LiveJSON = new LiveJSON(root);

        // Do not forward the proprietary auth-token header to redirect targets.
        _transport = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false
        });

        Ingress = new Ingress(LiveJSON, CustomRoute);
        Egress = new Egress(LiveJSON, MetadataPool, endpoint, _transport, Storage);
    }

    public static MSUOClient Empty(Uri endpoint) =>
        new(new Data("__msuo_uninitialized__", "object", null), endpoint);

    public virtual void CustomRoute(JsonElement response)
    {
        // Custom payloads are raw JSON, not required to be DUPs.
        Debug.WriteLine("Unhandled custom response.");
    }

    private void CheckDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(MSUOClient));
    }

    private void ChangeSchema(Action change)
    {
        lock (_gate)
        {
            CheckDisposed();
            if (_busy)
                throw new InvalidOperationException("Cannot change schema while a request is in progress.");
            change();
        }
    }

    // Initialize directly from the native frontend configuration.
    public static MSUOClient FromConfig(string path)
    {
        var config = ClientConfiguration.Load(path, requireClientSection: true);
        var client = Empty(config.Endpoint!);
        try { client.ApplyConfig(config); return client; }
        catch { client.Dispose(); throw; }
    }

    // Configuration is separate from Global Schema and authentication.
    // An existing authenticated session cannot silently change its backend.
    public TunnelStartupResult LoadConfig(string path) =>
        ApplyConfig(ClientConfiguration.Load(path, requireClientSection: false));

    internal TunnelStartupResult ApplyConfig(ClientConfiguration config)
    {
        lock (_gate)
        {
            CheckDisposed();
            if (_busy)
                throw new InvalidOperationException("Cannot load configuration while a request is in progress.");
            if (config.Endpoint != null && !string.Equals(config.Endpoint.AbsoluteUri, _endpoint.AbsoluteUri, StringComparison.Ordinal))
                throw new InvalidOperationException("Endpoint changed; create a new client from configuration.");
            var port = config.Port ?? _configuredPort;
            if (_boundPort != 0 && port.HasValue && port.Value != 0 && port.Value != _boundPort)
                throw new InvalidOperationException("Configured port differs from the current host listener.");
            var result = StartTunnel(config.Edge, port, _boundPort);
            _edgeConfig = config.Edge;
            _configuredPort = port;
            _legacyFields = config.LegacyFields;
            _tunnelStatus = result;
            return result;
        }
    }

    public string GetLegacyValueFields(string id)
    {
        lock (_gate)
        {
            CheckDisposed();
            return _legacyFields.TryGetValue(id, out var fields) ? fields : "null";
        }
    }

    // The executable host owns its actual listening socket. It reports the
    // kernel-assigned port after binding, without a race-prone probe socket.
    // A native desktop UI does not need to bind an HTTP listener.
    public void ReportBoundPort(int port)
    {
        lock (_gate)
        {
            CheckDisposed();
            if (_busy) throw new InvalidOperationException("Cannot change the bound port during a request.");
            if (port < 0 || port > 65535 ||
                (port != 0 && _configuredPort is > 0 && port != _configuredPort))
                throw new ArgumentException("Bound port must be 0 (unbound) or match the configured fixed port, if any.");
            _boundPort = port;
        }
    }

    private static TunnelStartupResult StartTunnel(NetworkToEdgeConfig config, int? port, int boundPort) =>
        config.Enabled && port == 0 && boundPort == 0
            ? TunnelStartupResult.Deferred
            : NetworkToEdge.BootCloudflareTunnel(config);

    public TunnelStartupResult BootCloudflareTunnel()
    {
        lock (_gate)
        {
            CheckDisposed();
            if (_busy)
                throw new InvalidOperationException("Cannot boot Cloudflare while a request is in progress.");
            return _tunnelStatus = StartTunnel(_edgeConfig, _configuredPort, _boundPort);
        }
    }

    public void SetGlobalSchema(string schemaOrPath) =>
        ChangeSchema(() => LiveJSON.SetGlobalSchema(schemaOrPath, PruneComponentBindings));

    public void SetGlobalSchema(JsonElement json) =>
        ChangeSchema(() => LiveJSON.SetGlobalSchema(json, PruneComponentBindings));

    public void ModifySchema(string json) =>
        ChangeSchema(() => LiveJSON.ModifySchema(json));

    public void ModifySchema(JsonElement json) =>
        ChangeSchema(() => LiveJSON.ModifySchema(json));

    public void ModifySchema(string id, string json) =>
        ChangeSchema(() => LiveJSON.ModifySchema(id, json));

    // Existing ABI msuo_add accepts the paired component as well as an old
    // plain DUP. The two stores are updated together before notifications.
    public void AddSchema(string parentId, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            !root.TryGetProperty("id", out _) &&
            (root.TryGetProperty("dup", out _) || root.TryGetProperty("metadata", out _)))
        {
            AddComponent(parentId, Component.FromJson(root));
            return;
        }
        ChangeSchema(() => LiveJSON.AddSchema(parentId, Data.FromJson(root)));
    }

    public void AddComponent(string parentId, Component component)
    {
        ArgumentNullException.ThrowIfNull(component);
        ChangeSchema(() => LiveJSON.AddSchema(parentId, component.Dup, () =>
        {
            MetadataPool.Register(component.Id, component.MetadataJson);
            _componentBindings.Add(component.Id);
        }));
    }

    private void PruneComponentBindings()
    {
        foreach (string id in _componentBindings.Where(id => LiveJSON.Find(id) is null).ToArray())
        {
            MetadataPool.Remove(id);
            _componentBindings.Remove(id);
        }
    }

    public void RemoveSchema(string id) =>
        ChangeSchema(() => LiveJSON.RemoveSchema(id, PruneComponentBindings));

    public void SetMetadataDictionary(string json)
    {
        lock (_gate)
        {
            CheckDisposed();
            MetadataPool.SetDictionary(json);
        }
    }

    public void SetMetadataDictionary(JsonElement json)
    {
        lock (_gate)
        {
            CheckDisposed();
            MetadataPool.SetDictionary(json);
        }
    }

    public void SetMetadata(string id, string json)
    {
        lock (_gate)
        {
            CheckDisposed();
            MetadataPool.Register(id, json);
        }
    }

    public void RemoveMetadata(string id)
    {
        lock (_gate)
        {
            CheckDisposed();
            MetadataPool.Remove(id);
        }
    }

    public Task SendAsync(string id) => ExecuteAsync(id);

    // Per-invocation choice, never persistent client-wide state.
    public Task SendAsync(string id, bool forceCustomResponse) =>
        ExecuteAsync(id, forceCustomResponse);

    // One request in flight per client, as in the original Dart implementation.
    public Task ExecuteAsync(string id) => ExecuteAsync(id, false);

    public Task ExecuteAsync(string id, bool forceCustomResponse) =>
        ExecuteAsync(id, forceCustomResponse, null);

    // Egress projection is independent of the existing response-routing option.
    public Task SendLegacyAsync(string id, IReadOnlySet<string> valueFields,
                                bool forceCustomResponse = false)
    {
        ArgumentNullException.ThrowIfNull(valueFields);
        return ExecuteAsync(id, forceCustomResponse, new HashSet<string>(valueFields, StringComparer.Ordinal));
    }

    private async Task ExecuteAsync(string id, bool forceCustomResponse,
                                    IReadOnlySet<string>? legacyValueFields)
    {
        Task<JsonElement> request;
        lock (_gate)
        {
            CheckDisposed();
            if (_busy) throw new InvalidOperationException("A request is already in progress.");
            _busy = true;
            request = Egress.SendAsync(id, legacyValueFields);
        }

        try
        {
            JsonElement response = await request.ConfigureAwait(false);
            lock (_gate)
            {
                CheckDisposed();
                Ingress.Receive(response, forceCustomResponse);
            }
        }
        finally
        {
            lock (_gate) _busy = false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _transport.Dispose();
        }
    }
}
