# MSUOClient C ABI v1.9

A native C ABI over the standalone C# MSUOClient previously agreed upon.
The README includes tested Dart FFI and Node FFI binding examples and integration guidance for Flutter, React desktop and other native frontend languages. No separate frontend application, RAG, Studio backend or frontend generator is included.

## Deliverables

**v1.9:** add a complete component (DUP + Metadata) in a single native
operation. The same `msuo_add` accepts a plain DUP or a component envelope.
The component ID is taken from its DUP and used to register that sender's
metadata. `msuo_send(client, component_id)` resolves the current bound DUP
and actions as before. No new export, ABI version or wire format.

**v1.8:** declarative sender → target DUP → action list binding.
The existing C ABI version 1 and all 33 exported signatures are retained.
The native client resolves the current target and action list from Metadata;
the frontend still calls `msuo_send(client, sender_id)`.
Legacy Metadata and both existing wire envelopes remain supported.

**v1.7:** automatic `App` HTTP header based on the nearest typed application
ancestor of the resolved sending component. `Page`, token handling, request
body, configuration, exports, ABI version 1 and response routing are unchanged.
The Linux x64 NativeAOT library is rebuilt.

**v1.6:** full JSON values in LiveJSON (scalar, null, object, array).
Compact table rows can store column data directly in their value. All 33
v1.5 exports, signatures, ABI version 1, config and transport behavior
are retained. The Linux x64 NativeAOT library is rebuilt.

**v1.5:** native initialization from Config.json now loads
`MSUO-Client.Endpoint` and `MSUO-Client.Port` directly. The host can report
its actual bound port. All 26 v1.4 exports and the existing schema,
authentication, DUP send, response, observer and tunnel safeguards remain.
The native Linux x64 library has been rebuilt; Windows build scripts are
included, but no Windows DLL is claimed.

- **bin/linux-x64/msuo_client.so**: native Linux x64 shared library.
- **include/msuo_client.h**: authoritative C ABI, including signatures and memory/lifetime contract.
- **src/**: C# source and NativeAOT project.
- **install-prerequisites.ps1**: one-time installer for the required SDK and C++ build tools.
- **build-windows.ps1**: one-command Windows x64 native publish script.
- **build-linux.sh**: one-command Linux x64 native publish script.
- **tests/**: native ABI contract test and strictly local synthetic HTTP fixture.

## Runtime contract

Create a client from its frontend Config.json (recommended), or explicitly with a target MSUO ingress endpoint for legacy callers. Load Global Schema JSON, register metadata
for the action IDs, and save the token if required. The same client owns LiveJSON for its lifetime.

| API | Function |
|---|---|
| Load JSON content or JSON file path (rebuild indexes internally) | msuo_load |
| Patch a DUP by ID | msuo_modify |
| Retrieve serialized DUP by ID | msuo_resolve |
| Add a complete component or plain DUP under parent ID | msuo_add |
| Remove subtree by ID | msuo_remove |
| Read/write complete JSON value by ID | msuo_get_value, msuo_set_value |
| Register standard observer bridge once | msuo_set_observer_dispatcher |
| Bind/unbind frontend observer | msuo_subscribe, msuo_unsubscribe |
| Install metadata | msuo_set_metadata_dictionary, msuo_set_metadata, msuo_remove_metadata |
| Authentication (client-local auth token, not Cloudflare) | msuo_save_token, msuo_get_token |
| Initialize native client from frontend config path | msuo_create_from_config |
| Read backend endpoint and local host port preference | msuo_get_endpoint, msuo_get_port |
| Report/read actual host listener port | msuo_report_bound_port, msuo_get_bound_port |
| Read optional declared legacy wire-field IDs | msuo_get_legacy_value_fields |
| Load frontend configuration and optionally bootstrap Cloudflare | msuo_load_config |
| Read last tunnel startup result | msuo_get_tunnel_status |
| Recheck/start the configured Cloudflare tunnel | msuo_boot_cloudflare_tunnel |
| Resolve and dispatch request | msuo_send |
| Dispatch request and force its response to the custom handler | msuo_send_custom |
| Dispatch request with explicit deployed-format DUP projection | msuo_send_legacy |
| Register optional raw custom-response handler | msuo_set_custom_response_handler |
| Lifecycle, error and memory | msuo_create, msuo_destroy, msuo_abi_version, msuo_last_error, msuo_free_string |

A typical frontend registers its standard update function once:

```c
void update(void *component, const char *id) {
    // Update the frontend component associated with context and re-resolve id.
}
msuo_client_handle client;
msuo_subscription_id binding;
msuo_create_from_config("Config.json", &client);
msuo_set_observer_dispatcher(client, update);
msuo_load(client, global_schema_json);
msuo_subscribe(client, "Balance", component, NULL, &binding);
// ... mutations, sends, or responses notify the observer automatically ...
msuo_unsubscribe(client, binding);
msuo_destroy(client);
```

The example omits error checks for brevity; all status-returning calls must be checked in real code.

The optional per-subscription callback is an **additional hook**, not a replacement for the
standard update. A NULL optional callback still causes the standard update. One ID can have
zero, one or multiple independent observers. The sender does not need to be an observer.

`load` internally rebuilds the tree and ID/parent indexes, preserves ID subscriptions,
and notifies affected observers. No separate public reinitialize call is exposed.
`modify` requires the payload root ID to equal the explicit ID and performs the original
non-destructive subtree patch; omitted children survive. Patches can merge new descendants
(as in the original Dart client). `add` explicitly inserts a new subtree under an existing
parent and rejects collisions. Remove deletes descendants and notifies removed IDs and ancestors.
Root cannot be removed. Registering a subscription on an absent ID is supported.

## Component insertion (v1.9)

Conceptually:

```text
this.add(component<DUP, Metadata>);
this.send(component.ID);
```

The native C interface uses the same three arguments as before. Given
an existing `Page` parent and a target row `README.md`:

```c
const char *component =
    "{\"dup\":{\"id\":\"Open\",\"type\":\"Button\","
    "\"value\":\"Open\",\"children\":[]},"
    "\"metadata\":{\"README.md\":[\"OpenFile\"]}}";

msuo_add(client, "Page", component);
msuo_send(client, "Open");
```

The local component JSON is:

```json
{
  "dup": {
    "id": "Open",
    "type": "Button",
    "value": "Open",
    "children": []
  },
  "metadata": {
    "README.md": ["OpenFile"]
  }
}
```

The metadata object is the **entry for this component**, not the entire
Metadata.json dictionary. Its key is the DUP to transmit, not necessarily
the sender. For self-sends use the component's own ID as the target, or the
legacy `{"id":"Open","actions":["OpenFile"]}` form. An empty action array
is accepted. A target may be inserted later; send resolves it at dispatch.

For managed callers:

```csharp
var component = new Component(
    new Data("Open", "Button", "Open"),
    """{"README.md":["OpenFile"]}""");
client.AddComponent("Page", component);
await client.SendAsync(component.Id);
```

The client inserts the ordinary DUP into LiveJSON and registers its metadata
before publishing observer notifications. A malformed binding, missing parent,
or colliding ID rejects the entire insertion. No wrapper enters GlobalSchema,
LiveJSON, or the wire payload. The earlier plain-DUP form of `msuo_add` and
the separately managed metadata exports remain available.

Removing a component (or a subtree containing one) removes bindings introduced
by bundled additions. Reloading a schema also drops those bindings if their
sender IDs disappear; bindings for surviving IDs are retained. Separately
registered legacy metadata is not pruned simply because its DUP disappears.
Existing setters can rebind an added component at runtime.

## Declarative DUP resolution (v1.8)

Existing Metadata can bind a component to its own data:

```json
{"OpenFileButton":{"id":"OpenFileButton","actions":["OpenFile"]}}
```

The new nested form binds a trigger to the DUP it should send and the action or ordered action list:

```json
{
  "OpenFileButton": {"README.md": ["OpenFile"]},
  "DeleteFileButton": {"README.md": ["DeleteFile", "Audit"]}
}
```

A single action can also be expressed as a string, e.g.
`{"OpenFileButton":{"README.md":"OpenFile"}}`.

The trigger and target must both exist in LiveJSON. The target needs no separate metadata entry. The renderer only sends the trigger ID:

```c
msuo_set_metadata_dictionary(client, metadata_json);
msuo_send(client, "OpenFileButton");
```

The native resolver looks up the sender's entry, resolves the target's current live DUP,
and emits the existing wire representation, with the target DUP ID as `metadata.id`
and the specified list as `metadata.actions`. The trigger is a local lookup key.
`App` and `Page` are derived from the transmitted DUP's ancestry. Legacy entries
continue to send themselves and retain their original metadata fields. No new export,
function parameter, wire envelope, or backend action dispatch convention is introduced.

To change the currently selected file at runtime, update the binding instead of
rewriting the renderer's send call:

```c
msuo_set_metadata(client, "OpenFileButton",
                  "{\"src\":[\"OpenDirectory\"]}");
msuo_send(client, "OpenFileButton");
```

Existing `msuo_set_metadata_dictionary` supports both JSON objects and serialized
JSON object strings as entries. It can contain a mix of old and new bindings.
Each sender has exactly one target per send and can have multiple actions in its
ordered list. Multiple targets, invalid action types, and unknown or removed DUPs
fail before transmitting. This preserves the single-component, single-request
contract; it does not implicitly fan out to multiple ingress calls.
The existing client and ABI synchronization behavior protects the dispatch snapshot.
Normal, forced-custom, and legacy-projection sends all use the same resolver.
For legacy sends, projected field IDs are direct leaves of the resolved target,
not necessarily of the sender. Legacy configuration field lookups stay keyed by
the sender ID. Response routing and subscriptions continue to use actual response IDs,
so updates to the target row reach that row's existing observers.

The new Metadata syntax is supported by this C ABI build; Studio's binding editor
also needs the corresponding schema and UI update before it can author it natively.
No anonymous templates, custom executable LiveJSON, or implicit selected-row aliases
are introduced in this release.

## Structured values and compact table rows (v1.6)

A DUP's value can be any valid JSON value; its children remain the same
array of DUP nodes, with globally unique IDs. For example:

```json
{
  "id": "Measurements",
  "type": "MSUOTable",
  "value": null,
  "children": [
    {
      "id": "row-1",
      "type": "Row",
      "value": {"Name": "Sample A", "Channels": [0.2, 0.4], "Ready": true},
      "children": []
    },
    {
      "id": "row-2",
      "type": "Row",
      "value": {"Name": "Sample B", "Channels": [0.1, 0.5], "Ready": false},
      "children": []
    }
  ]
}
```

Nested properties are opaque JSON data, not separate DUP IDs. Choose child
DUPs instead when an individual field requires its own globally discoverable
ID, metadata or subscription. To change one column, retrieve the row's
value, edit the object in the frontend and set the complete value back;
there is no new JSON-path ABI or implicit property merge. A modify patch
replaces that DUP's complete value while retaining omitted child DUPs.

```c
char *row_json = NULL;
msuo_get_value(client, "row-1", &row_json);
// parse/edit the object; free the native allocation after copying it
msuo_free_string(row_json);
msuo_set_value(client, "row-1",
    "{\"Name\":\"Sample A\",\"Channels\":[0.2,0.4],\"Ready\":false}");
```

Loaded, added, resolved and modified DUPs, canonical/legacy outgoing JSON,
and ordinary known-component response patches all retain complete values.
Structured values are immutable, owned JsonElement snapshots in C#; managed
callers can also supply JsonObject, JsonArray or other JsonNode values. The
existing CLR scalar representation is unchanged. Value equality is iterative
and deep: object key ordering does not matter, array ordering does, and
equivalent nested number spellings compare exactly. Property names are
case-sensitive. A real value change notifies the row and its subscribed
ancestors once per mutation; equivalent values are no-ops. Explicit schema
reload retains its existing initialization notification behavior. Structured
data is not a custom response merely because it contains an object or array.

Dart's jsonEncode/jsonDecode and JavaScript's JSON.stringify/JSON.parse
support objects and arrays directly. JavaScript numbers still have the
normal JS precision limits when decoded into TypeScript/JavaScript values;
use raw JSON text when exact large-number representation is needed.

```sh
python3 tests/structured_values_test.py
dotnet run --project tests/managed_values/ManagedValues.csproj -p:PublishAot=false
```

## Frontend configuration and Network-to-Edge (v1.5)

`MSUO-Client` is a top-level sibling of `App`. Endpoint is the remote
backend ingress URL; Port is the **local frontend hosting preference**.
These are different ports. Both values are read by C# inside the C ABI;
the frontend supplies only the configuration file path.

```json
{
  "App": {
    "Name": "MyApplication",
    "Package": "",
    "Version": "1.0.0",
    "LicenseKey": "",
    "Network-to-Edge": {
      "Provider": {
        "Cloudflare": {
          "Token": ""
        }
      },
      "Enabled": false
    }
  },
  "MSUO-Client": {
    "Port": 5002,
    "Endpoint": "http://127.0.0.1:5001/Ingress"
  }
}
```

`msuo_create_from_config(path, &client)` reads and validates the actual
UTF-8/BOM file in one pass, creates the egress client with the configured
endpoint, and loads the optional tunnel configuration. On failure it returns
MSUO_ERROR with a null output handle. Port must be an integer from 0 to
65535; Endpoint must be an absolute HTTP(S) URL. Loading GlobalSchema and
metadata is separate. The optional existing `LegacyValueFields` mapping
can be read through `msuo_get_legacy_value_fields(client, id, &json)`,
which returns an owned JSON array or the text `null`; the normal and legacy
send semantics are unchanged.

```c
msuo_client_handle client = NULL;
int32_t port, tunnel_status;
if (msuo_create_from_config("Config.json", &client) != MSUO_OK)
    return 1;
if (msuo_get_port(client, &port) != MSUO_OK ||
    msuo_get_tunnel_status(client, &tunnel_status) != MSUO_OK) {
    msuo_destroy(client);
    return 1;
}
// Continue with msuo_load(client, "GlobalSchema.json") and metadata.
// A host with an HTTP listener uses port as its bind preference.
```

### Hosting port policy

- **Executable HTTP host:** obtain Port with `msuo_get_port`. For a positive
  port bind the actual listener to that number; for 0 bind to port 0 and
  let the OS assign a free port. Read the actual address from the listener
  and call `msuo_report_bound_port(client, assigned_port)`. The client
  records it in memory; `msuo_get_bound_port` returns the reported number
  (0 = no reported listener). It does not open a probe socket, start a
  separate server, or write a transient port into Config.json. Fixed port
  mismatches are rejected. Only the executable host can bind its real socket.
- **Static web build hosted by npx:** choose a fixed positive port in
  Config.json and explicitly start the host on it, for example
  `npx serve -s build/web -l 5002`. The external web server is already
  running before browser code initializes, so do not use port 0 in this
  mode. This is a hosting convention, not a Flutter Web/C ABI implementation;
  browser JavaScript cannot load a native library directly.
- **Native desktop UI without an HTTP listener:** the configuration is loaded
  normally; bound port stays 0. No frontend listener is created by the C ABI.

The original Cloudflare launcher extracted from MSUOTools remains native.
Absent Network-to-Edge/Enabled or Enabled=false disables it. Enabled=true
requires a nonempty token without whitespace. When a dynamic port is requested
and no bound port is reported, startup is deferred; after the actual listener
is bound and reported, call `msuo_boot_cloudflare_tunnel` to retry. The
Cloudflare origin must independently point to the real listener; the token
does not configure the dashboard's origin URL. Fixed-port initialization
retains the v1.4 automatic startup behavior.

An existing handle can reload the same endpoint's configuration via
`msuo_load_config`. A changed endpoint or a configured fixed port conflicting
with the reported listener is rejected; create a new client to change the
remote endpoint rather than silently redirecting a stored authentication token.
The older `msuo_create(endpoint, &client)` and App-only legacy
`msuo_load_config` remain available; old App.Port is not used as a new
hosting preference. An absent MSUO-Client section is accepted on legacy reload
but not by the new initializer. The last successful settings are retained on
a failed reload.

| Output status | Meaning |
|---|---|
| 0 — MSUO_TUNNEL_DISABLED | No launch requested |
| 1 — MSUO_TUNNEL_ALREADY_RUNNING | Matching token process found; reused |
| 2 — MSUO_TUNNEL_STARTED | New local Cloudflared process started |
| 3 — MSUO_TUNNEL_DEFERRED | Dynamic host port not yet reported; no launch |
| -1 | Error; inspect msuo_last_error on the same thread |

### Binding the native initializer (Flutter, JavaScript, TypeScript, React)

The existing complete binding examples below use the original explicit endpoint
constructor for backward compatibility. For new apps replace the constructor's
endpoint argument with the config path and resolve `msuo_create_from_config`
instead of `msuo_create` (same native signature). Do not load Config.json in
presentation code to obtain the endpoint, and do not call loadConfig again just
after creation.

Dart FFI (Flutter native desktop; run startup on a worker isolate when needed):

```dart
final create = lib.lookupFunction<
    Int32 Function(Pointer<Utf8>, Pointer<Pointer<Void>>),
    int Function(Pointer<Utf8>, Pointer<Pointer<Void>>)>(
    'msuo_create_from_config');
final input = configPath.toNativeUtf8();
final out = calloc<Pointer<Void>>();
try {
  check(create(input, out)); // check uses msuo_last_error on failure
  final handle = out.value; // retain until msuo_destroy
  // Initialize schema and metadata with the existing binding.
} finally {
  malloc.free(input);
  calloc.free(out);
}
```

Node.js / TypeScript (Koffi, in a trusted native host):

```js
const create = lib.func(
  'int32_t msuo_create_from_config(const char *path, _Out_ void **out)');
const out = [null];
check(create(configPath, out));
const handle = out[0];
const getPort = lib.func(
  'int32_t msuo_get_port(void *client, _Out_ int32_t *port)');
const port = [0];
check(getPort(handle, port));
// port[0] is the host's configured bind preference.
```

In TypeScript, the existing `openMsuo(libraryPath: string, endpoint: string)`
declaration becomes `openMsuo(libraryPath: string, configPath: string)` for a
config-first wrapper. Electron/React and VS Code webviews continue to call the
trusted Node/native host with their established IPC bridge. Do not expose
Config.json secrets to browser code. Other languages with native FFI use the
same authoritative signatures in include/msuo_client.h.

### Duplicate-token safeguard

- No existing processes are killed. The original unconditional kill loop
  has been removed. Different known tokens can run at the same time.
- The check and launch are serialized across cooperating MSUO clients using
  a Windows global named mutex or a Linux OS file lock
  (`/tmp/msuo-cloudflared-startup-v1.lock`; do not delete while clients may
  be running).
- Search running Cloudflared processes independently of whether they were
  launched by the client, the backend, a terminal, or a service manager.
  Compare full token strings exactly, not substrings and not process names
  alone. Both `--token TOKEN` and `--token=TOKEN` are inspected. Linux
  environment-only TUNNEL_TOKEN is also inspected. Token-file matches are
  conservative: a matching current file prevents a duplicate, a different file
  does not prove a running process uses a different token because the file
  may have been changed after launch.
- Windows command-line inspection uses the OS process API, with no WMI,
  PowerShell or reflection dependency. If the identity of an existing
  Cloudflared instance cannot be established (e.g. permissions, Windows
  environment-only tokens, or an unknown configuration/credentials-file mode),
  return an error rather than create a possible duplicate. A known matching
  process can be reused even if another instance is uninspectable.
- The lock prevents concurrent launches through the updated MSUO client on
  the same OS with a shared lock namespace. Other independent launchers,
  including the original backend loader, do not acquire this lock; the
  safeguard sees their existing processes but cannot atomically prevent them
  from starting between the scan and launch. Likewise it cannot see processes
  hidden in another PID namespace/container or installed on another machine.
  All cooperating launchers must use the same safeguard for that stronger
  guarantee. No external process is stopped or managed.
- Cloudflared must already be installed and available on the host's PATH
  (check `cloudflared --version`; see [official installation instructions](https://developers.cloudflare.com/cloudflare-one/networks/connectors/cloudflare-tunnel/downloads/)).
  The [official run parameters](https://developers.cloudflare.com/tunnel/reference/run-parameters/) document the token flags and environment variables.
  The launcher retains HTTP/2 from the source loader, passes arguments
  without shell interpolation, and leaves origin TLS verification enabled.
  The command line is visible to privileged process-inspection tools;
  protect Config.json, never put real tunnel tokens into source control,
  and do not copy it into a browser bundle. Cloudflared's normal logs use
  the host's standard streams.
- STARTED means local process startup, not proof of edge registration or
  origin availability. There is no background watchdog or automatic retry.
  Destroying a client or loading a disabled config does not kill a shared
  tunnel. Manage process shutdown through the host/service manager.
- Enabled startup supports Windows and Linux; other platforms can load
  disabled configuration. Launch can block while acquiring the safeguard
  (up to 15 seconds) and checking initial process startup. Run it off the
  UI thread, as with Send. Use only a trusted configuration path.

### Authentication token storage

The original in-memory client `Storage.GetToken()` and `Storage.SaveToken()`
are now both available through the ABI:

```c
msuo_save_token(client, auth_token);
char *token = NULL;
if (msuo_get_token(client, &token) == MSUO_OK) {
    // Use token in trusted native/frontend code only; never log it.
    msuo_free_string(token);
}
msuo_save_token(client, ""); // sign out / clear authentication token
```

The getter returns an owned UTF-8 string using the existing output ownership
contract. Tokens remain isolated across client handles; the Cloudflare
configuration neither loads nor overwrites this auth token store.

## Loading the Universal Global Schema (v1.3)

The same exported function accepts JSON content or a file path:

```c
msuo_load(client, global_schema_json);
msuo_load(client, "GlobalSchema.json");
```

A string starting with `{` or `[` after optional whitespace or an initial
BOM is interpreted as JSON; the strict parser still requires an object root.
Any other nonempty string is interpreted as a filesystem path. Relative paths
are resolved from the application's current working directory. To disambiguate
a filename starting with a bracket, prefix it with `./` or use an absolute path.
Only accessible files can be loaded; use a trusted schema source. Both forms
apply the same validated schema initialization procedure, retaining subscriptions.
Missing files, invalid JSON, and invalid schema content return an error without
replacing the active schema. Exported names, signatures, and major ABI version
are unchanged.

## Explicit compatibility at Egress (v1.2)

The canonical DUP contract and LiveJSON model retain array-based children.
From v1.6, values can also be JSON objects or arrays. The serializer projects a resolved component into the older
deployed OptiSpec wire format only when `msuo_send_legacy` is used. It writes
`Metadata` and `Data` (uppercase), dictionary children keyed by ID, and
`Authorization` with the raw stored token only if that token is present.
The standard send methods retain the original lowercase envelope and
`auth-token` header. HTTP header names are case-insensitive.

The caller supplies a JSON array containing the IDs of direct leaf children
that need to become properties of the resolved root DUP's `value` object.
If this array is empty, the normal root value is retained. The root
value must be null when projecting fields; projected children cannot have
descendants, IDs must be unique and present, and unprojected children remain
as dictionary children. No values are discarded or written back to LiveJSON.

```c
// Assume strict LiveJSON contains the SignUp node with two direct scalar
// children "E-Mail" and "Password", and matching action metadata.
msuo_set_custom_response_handler(client, on_response, context);
msuo_send_legacy(client, "SignUp", "[\"E-Mail\",\"Password\"]", 1);
```

The last argument is 0 for automatic v1.1 custom/normal response routing or 1
for forced custom routing. Ingress and its raw custom callback semantics are
unchanged from v1.1. No endpoint, application, or form-specific IDs are hardcoded
inside the native library.

## Automatic application and page headers (v1.7)

All native send variants (`msuo_send`, `msuo_send_custom`, and
`msuo_send_legacy`) resolve the outgoing component by ID, then traverse
its live schema ancestors. The nearest node of type `App` supplies its
ID for the `App` HTTP header; the nearest node of type `Page` supplies
its ID for the `Page` header. Both type comparisons are case-insensitive.
For example, sending SignUp in HelloWorld > Authenticate > SignUp:

```http
App: HelloWorld
Page: Authenticate
```

The client does not take the application ID from Config.json or the metadata
dictionary, nor does the frontend have to pass it separately. The headers are
resolved afresh on every send, including after a schema reload. For backwards
compatibility, if a valid page-only schema has no App ancestor, the App header
is omitted; the existing Page ancestor requirement is unchanged. The native
client's globally unique DUP IDs requirement also remains unchanged. This
header alone does not implement backend multi-app routing or authorization.

## Response routing

The normal MSUO wire body uses lowercase `data` / `metadata`,
array-based DUP children, and full JSON DUP values. Headers include the original
`auth-token` and `Page`, and an `App` header when an App ancestor is present. The response dispatcher inspects the raw JSON before DUP
deserialization. It unwraps the canonical lowercase `data` envelope if present;
otherwise it uses the bare response. Then:

1. A response forced to be custom for this send goes directly to the custom handler.
2. A response whose type is `custom` (case-insensitive, e.g. `Custom`, `CUSTOM`)
   goes directly to the custom handler, even if its ID exists in LiveJSON.
3. An otherwise unidentifiable response (missing/non-string ID or ID not in
   LiveJSON) also goes directly to the custom handler.
4. A known, non-custom component is strictly deserialized as a DUP, patched in
   LiveJSON, and its observers notified. Invalid normal DUPs report an error.
   No custom response bypasses this validation implicitly for a known ID.

The custom handler receives the original JSON payload without reserialization
as a DUP. It can contain structured values and fields not in the DUP schema.
Custom dispatch does not mutate LiveJSON or notify its observers. If no handler
is registered, automatic custom routes remain unhandled, as before. Deliberately
forcing custom handling requires a registered handler; otherwise the call
fails before sending.

```c
void on_response(void *context, const char *response_json) {
    // Copy/consume response_json here (borrowed until callback returns).
    // E.g. marshal to the UI thread, then save an authentication token.
}
msuo_set_custom_response_handler(client, on_response, context);
msuo_send_custom(client, "SignUp");   // This response only: forced custom.
msuo_send(client, "Refresh");        // Normal routing rules again.
```

All existing ABI signatures and the ABI major version 1 remain unchanged;
`msuo_send_custom` was added in v1.1 and `msuo_send_legacy` in v1.2. At the managed C#
level, the virtual `CustomRoute` signature is now
`CustomRoute(JsonElement response)` rather than `CustomRoute(Data data)`,
so overriding subclasses must update that method. `SendAsync(id, true)`
opts into custom routing for one send. No persistent flag is introduced and
the request data and metadata are identical for both send methods.

## Foreign-host contract

The native ABI receives opaque client and component tokens, not frontend-language object instances.
The foreign language binding owns its component context and callable callback pointers. Keep them
valid until unsubscribed and until the callback has returned. The native runtime never dereferences
component context or keeps a pointer into frontend-owned JSON strings.

Callbacks run on the native thread that invoked the mutation/send, AFTER the complete state
change. The runtime queues synchronous managed Observer.Update notifications internally during
the operation to avoid invoking foreign code from arbitrary HTTP continuation threads.
Callbacks may re-resolve state or unsubscribe on the same thread. Other reentrant mutations
are rejected. Do not throw exceptions across the unmanaged boundary, and do not block
waiting for another thread that needs this same client. If called from a worker thread,
the host binding must asynchronously marshal updates to its UI thread (copy borrowed
callback strings before returning). Multiple calls on a single handle are serialized,
including blocking send. Separate handles operate independently.

Outputs returned via char** or msuo_last_error must be released with msuo_free_string.
Callback ID/response strings are borrowed for the duration of the callback only.
The C ABI does not directly expose managed object references: msuo_resolve returns a JSON snapshot.
Unknown, removed and invalid ID accesses report an error; observer registrations survive load.
Overflow, out-of-memory and invalid-pointer misuse are not promised to be recoverable.

## Frontend integration guide

The shared library exposes a C ABI, not a Flutter-specific or React-specific
API. FFI (Foreign Function Interface) is how a host language calls those
native exports. The application loads an OS/CPU-compatible binary and uses
the signatures in `include/msuo_client.h`. The library already contains its
NativeAOT-compiled C# implementation; the frontend does not recompile it for
every generated application or require a .NET runtime installation just to
consume a compatible prebuilt NativeAOT library.

| Frontend runtime | Native binding approach |
|---|---|
| Flutter desktop (Windows/Linux/macOS) | Dart `dart:ffi`, optionally generated with `ffigen` |
| React in Electron | React renderer + isolated Node utility process + C FFI (e.g. Koffi) |
| C/C++ and Rust desktop | Include the C header / declare extern C functions |
| Python desktop | `ctypes` or CFFI |
| .NET desktop | P/Invoke |
| Swift or Kotlin/Java native apps | Platform C interop / JNI bridge, with a compatible native build |
| React in a browser / Flutter Web | Cannot directly load an OS DLL or SO; requires a separate web-compatible client or an authorized native-host bridge |

The supplied binary is **Linux x64**. A Windows x64 DLL is obtained via the
included Windows build procedure. macOS, mobile, other CPU architectures and
browser WASM support are **not** prebuilt or verified by this package.

### Shared generation workflow

The AI receives the Universal Global Schema JSON, metadata/action mapping,
the C header, and these binding instructions. It generates presentation code
from the supplied schema; it does not invent a separate state model or implement
another networking client. A reusable language binding is built once.

1. Create a client with the MSUO ingress URL.
2. Load the same supplied Global Schema using `msuo_load` (JSON text or file path).
3. Load action metadata using `msuo_set_metadata_dictionary`.
4. Register the standard observer dispatcher once and subscribe each relevant
   presentation component by its DUP ID. Resolve it for initial rendering.
5. On UI input, use `msuo_set_value` or `msuo_modify` on the existing ID.
6. On an action, call `msuo_send(client, actionId)`. MSUOClient resolves the
   action DUP and its metadata; the presentation layer does not assemble a
   request envelope.
7. For an explicitly custom response, use `msuo_send_custom(client, actionId)`
   after registering a custom handler. Save any returned token with
   `msuo_save_token` after the send has returned; navigation is frontend logic.
8. On unmount, unsubscribe by subscription handle. Destroy the client once
   when the application/session closes.

For illustration only, a supplied canonical schema might contain:

```json
{
  "id": "App",
  "type": "App",
  "value": null,
  "children": [
    {
      "id": "Home",
      "type": "Page",
      "value": null,
      "children": [
        {"id": "Status", "type": "string", "value": "Ready", "children": []},
        {"id": "Refresh", "type": "Component", "value": null, "children": []}
      ]
    }
  ]
}
```

The separately supplied metadata file might contain:

```json
{"Refresh":{"id":"Refresh","actions":["App.Refresh"]}}
```

These example IDs are NOT built into MSUOClient. Use the actual schema,
metadata and backend action names for the application. Normal `send(id)` needs
only the ID. The optional v1.2 legacy wire projection requires explicit field
IDs; when using it, keep that projection in trusted application configuration,
not reconstructed from widgets. v1.3 does not automatically infer that mapping.

### Flutter desktop (Dart FFI)

**Build/setup.** From an existing Flutter desktop project:

```sh
flutter pub add ffi
```

Obtain the native library for the target OS and architecture before running the
app. For Windows x64, run the prerequisite and Windows build scripts in this
archive on Windows, then use `bin/win-x64/msuo_client.dll`. For Linux x64, use
the supplied `bin/linux-x64/msuo_client.so`.

No changes to the Dart compiler are necessary. The examples below load an
explicit absolute library path with `DynamicLibrary.open`. During packaging,
include the binary in the desktop app bundle and resolve its actual installed
path (e.g. adjacent to the executable on Windows or in the Linux bundle's
library directory). Use Flutter's native code-asset build hooks or desktop
runner packaging configuration to automate this copy. The DLL/SO must be a
real filesystem library, not bytes inside a Flutter asset archive.

For larger projects use `ffigen` to generate the function signatures from
`include/msuo_client.h`; it requires a suitable libclang installation when
generating bindings. A hand-written FFI binding also works. This is a minimal
reusable binding example (`lib/msuo.dart`), not a full Flutter application:


```dart
import 'dart:convert';
import 'dart:ffi';
import 'package:ffi/ffi.dart';

typedef H = Pointer<Void>;
typedef T = Pointer<Utf8>;
typedef _Notice = Void Function(H, T);
typedef _UnaryN = Int32 Function(H, T);
typedef _UnaryD = int Function(H, T);

class Msuo {
  final DynamicLibrary _lib;
  late final H _client;
  late final NativeCallable<_Notice> _observer, _custom;
  final events = <Map<String, String>>[];

  Msuo(String libraryPath, String endpoint)
      : _lib = DynamicLibrary.open(libraryPath) {
    final create = _lib.lookupFunction<
        Int32 Function(T, Pointer<H>),
        int Function(T, Pointer<H>)>('msuo_create');
    final out = calloc<H>();
    try {
      _text(endpoint, (p) => _check(create(p, out)));
      _client = out.value;
    } finally {
      calloc.free(out);
    }
    _observer = NativeCallable<_Notice>.isolateLocal(_changed);
    _custom = NativeCallable<_Notice>.isolateLocal(_response);
    try {
      final dispatcher = _lib.lookupFunction<
          Int32 Function(H, Pointer<NativeFunction<_Notice>>),
          int Function(H, Pointer<NativeFunction<_Notice>>)>(
          'msuo_set_observer_dispatcher');
      final custom = _lib.lookupFunction<
          Int32 Function(H, Pointer<NativeFunction<_Notice>>, H),
          int Function(H, Pointer<NativeFunction<_Notice>>, H)>(
          'msuo_set_custom_response_handler');
      _check(dispatcher(_client, _observer.nativeFunction));
      _check(custom(_client, _custom.nativeFunction, nullptr));
    } catch (_) {
      close();
      rethrow;
    }
  }

  R _text<R>(String text, R Function(T) f) {
    if (text.contains('\u0000')) throw ArgumentError('Embedded NUL');
    final p = text.toNativeUtf8();
    try { return f(p); } finally { malloc.free(p); }
  }

  String _owned(T p) {
    if (p == nullptr) throw StateError('Missing native string');
    try { return p.toDartString(); }
    finally {
      _lib.lookupFunction<Void Function(T), void Function(T)>(
          'msuo_free_string')(p);
    }
  }

  void _check(int status) {
    if (status != 0) {
      final p = _lib.lookupFunction<T Function(), T Function()>(
          'msuo_last_error')();
      throw StateError(_owned(p));
    }
  }

  void _unary(String name, String arg) {
    final fn = _lib.lookupFunction<_UnaryN, _UnaryD>(name);
    _text(arg, (p) => _check(fn(_client, p)));
  }

  // String is deliberately forwarded unchanged: JSON or file path.
  void load(String input) => _unary('msuo_load', input);
  void setMetadata(String json) =>
      _unary('msuo_set_metadata_dictionary', json);
  void send(String id) => _unary('msuo_send', id);
  void sendCustom(String id) => _unary('msuo_send_custom', id);
  void saveToken(String token) => _unary('msuo_save_token', token);
  String getToken() {
    final fn = _lib.lookupFunction<Int32 Function(H, Pointer<T>),
        int Function(H, Pointer<T>)>('msuo_get_token');
    final out = calloc<T>();
    try {
      _check(fn(_client, out));
      return _owned(out.value);
    } finally { calloc.free(out); }
  }
  int loadConfig(String path) {
    final fn = _lib.lookupFunction<Int32 Function(H, T, Pointer<Int32>),
        int Function(H, T, Pointer<Int32>)>('msuo_load_config');
    final out = calloc<Int32>();
    try {
      _text(path, (p) => _check(fn(_client, p, out)));
      return out.value;
    } finally { calloc.free(out); }
  }
  int bootCloudflareTunnel() {
    final fn = _lib.lookupFunction<Int32 Function(H, Pointer<Int32>),
        int Function(H, Pointer<Int32>)>('msuo_boot_cloudflare_tunnel');
    final out = calloc<Int32>();
    try {
      _check(fn(_client, out));
      return out.value;
    } finally { calloc.free(out); }
  }

  void setValue(String id, Object? value) {
    final fn = _lib.lookupFunction<Int32 Function(H, T, T),
        int Function(H, T, T)>('msuo_set_value');
    _text(id, (i) => _text(jsonEncode(value),
        (v) => _check(fn(_client, i, v))));
  }

  Object? getValue(String id) {
    final fn = _lib.lookupFunction<Int32 Function(H, T, Pointer<T>),
        int Function(H, T, Pointer<T>)>('msuo_get_value');
    final out = calloc<T>();
    try {
      _text(id, (p) => _check(fn(_client, p, out)));
      return jsonDecode(_owned(out.value));
    } finally { calloc.free(out); }
  }

  Map<String, dynamic> resolve(String id) {
    final fn = _lib.lookupFunction<Int32 Function(H, T, Pointer<T>),
        int Function(H, T, Pointer<T>)>('msuo_resolve');
    final out = calloc<T>();
    try {
      _text(id, (p) => _check(fn(_client, p, out)));
      return jsonDecode(_owned(out.value)) as Map<String, dynamic>;
    } finally { calloc.free(out); }
  }

  int subscribe(String id) {
    final fn = _lib.lookupFunction<
        Int32 Function(H, T, H, Pointer<NativeFunction<_Notice>>, Pointer<Uint64>),
        int Function(H, T, H, Pointer<NativeFunction<_Notice>>, Pointer<Uint64>)>(
        'msuo_subscribe');
    final out = calloc<Uint64>();
    try {
      _text(id, (p) => _check(fn(_client, p, nullptr, nullptr, out)));
      return out.value;
    } finally { calloc.free(out); }
  }

  void unsubscribe(int sub) {
    final fn = _lib.lookupFunction<Int32 Function(H, Uint64),
        int Function(H, int)>('msuo_unsubscribe');
    _check(fn(_client, sub));
  }

  // Copy borrowed strings synchronously. Do not mutate the client here.
  void _changed(H context, T id) =>
      events.add({'kind': 'changed', 'id': id.toDartString()});
  void _response(H context, T json) =>
      events.add({'kind': 'response', 'json': json.toDartString()});

  List<Map<String, String>> drainEvents() {
    final copy = List<Map<String, String>>.of(events);
    events.clear();
    return copy;
  }

  // Call once on the same owning isolate after outstanding work finishes.
  void close() {
    final destroy = _lib.lookupFunction<Int32 Function(H),
        int Function(H)>('msuo_destroy');
    _check(destroy(_client)); // removes subscriptions and callback handlers
    _observer.close();
    _custom.close();
  }
}
```

**Use the shared schema.** In your Flutter project, use this binding in a
worker isolate that owns the native handle. The following one-shot sample
shows the exact sequence. For a real application, use a long-lived worker
isolate with a ReceivePort and a request/reply command queue: initialize once,
retain the same client across pages, and serialize all operations on that
isolate.

```dart
import 'dart:io';
import 'dart:isolate';
import 'msuo.dart';

Future<Map<String, dynamic>> refreshOnce(
    String libraryPath, String endpoint,
    String globalSchemaPath, String metadataPath) {
  return Isolate.run(() {
    final client = Msuo(libraryPath, endpoint);
    try {
      client.load(globalSchemaPath); // same msuo_load accepts JSON text
      client.setMetadata(File(metadataPath).readAsStringSync());
      final sub = client.subscribe('Status');
      client.send('Refresh'); // Native resolve + Egress + Ingress
      final snapshot = client.resolve('Status');
      client.unsubscribe(sub);
      return snapshot; // update the Flutter UI on its own isolate
    } finally { client.close(); }
  });
}
```

For Flutter assets, use `rootBundle.loadString('assets/GlobalSchema.json')`
on the UI isolate and pass the resulting JSON string to the worker. Use
`client.load(path)` for a normal accessible schema file instead. Neither
approach changes the C ABI.

**Observers and responses.** In a persistent worker, call `drainEvents()` after
each native operation and asynchronously forward the events to the main
isolate with a SendPort. A widget bound to an ID re-resolves that ID when it
receives a changed event, then uses `setState` or its state-management binding.
Maintain a mapping from subscription numbers to presentation components, and
unsubscribe when the component is disposed. A single ID can have multiple
subscriptions; the minimal example uses null context and ID-based updates.
For per-component routing, pass a unique nonzero opaque context token and
include it in the observer event, never dereference it.

For a custom action, call `client.sendCustom(actionId)` in the worker. The
raw response event already contains a copied JSON string. After the native
send returns, parse it and handle the application's success/failure contract.
For example, after a successful authentication with `value.AuthToken`,
call `client.saveToken(token)` in the worker, then signal navigation to the UI
isolate. Do not log or forward the token to presentation unnecessarily. The
built-in token storage is in-memory and client-lifetime scoped.

The native send blocks. Do not execute it on the UI isolate. The callback
pointers above use `NativeCallable.isolateLocal` because the ABI invokes
callbacks synchronously on the calling thread. Create, register, invoke and
close them on the same owning worker isolate. Never substitute an
asynchronously queued listener for a borrowed native string without first
copying that string. Do not mutate the client in a callback. Release
native-owned strings with `msuo_free_string`, not Dart's allocator.

**Reference:** [Dart C interop](https://dart.dev/interop/c-interop),
[Flutter native code/FFI](https://docs.flutter.dev/interop/bind-native-code),
[Dart NativeCallable](https://api.dart.dev/dart-ffi/NativeCallable-class.html),
[ffigen](https://pub.dev/packages/ffigen).

### JavaScript / Node.js (native FFI)

Use this binding in a Node.js process, including a desktop JavaScript application,
the desktop VS Code extension host, or the native owner of an Electron app.
Browser JavaScript cannot directly load an operating-system DLL or SO.

Install the FFI package in the Node project:

```sh
npm install koffi@3.5.1
```

Choose the native library corresponding to the host OS and CPU architecture.
On Windows x64, build `bin/win-x64/msuo_client.dll` with the supplied PowerShell
script; on Linux x64 use the supplied `bin/linux-x64/msuo_client.so`.
Pass an absolute path to the native library.

Save the following reusable CommonJS binding as `msuo-native.cjs`. Its
`load(input)` accepts either schema JSON or a file path; its send method
resolves the selected ID inside the native client. The binding uses Koffi
3.5.1 with the C calling convention and releases owned native strings explicitly.

```js
const koffi = require('koffi');

function openMsuo(libraryPath, endpoint) {
  const lib = koffi.load(libraryPath);
  const fn = prototype => lib.func(prototype);
  const error = fn('void *msuo_last_error()');
  const free = fn('void msuo_free_string(void *ptr)');
  const owned = ptr => {
    if (!ptr) throw new Error('Missing native string');
    try { return koffi.decode(ptr, 'char', -1); }
    finally { free(ptr); }
  };
  const check = status => { if (status !== 0) throw new Error(owned(error())); };
  const create = fn('int32_t msuo_create(const char *endpoint, _Out_ void **out)');
  const destroy = fn('int32_t msuo_destroy(void *client)');
  const load = fn('int32_t msuo_load(void *client, const char *input)');
  const meta = fn('int32_t msuo_set_metadata_dictionary(void *client, const char *json)');
  const set = fn('int32_t msuo_set_value(void *client, const char *id, const char *json)');
  const getValue = fn('int32_t msuo_get_value(void *client, const char *id, _Out_ void **out)');
  const resolve = fn('int32_t msuo_resolve(void *client, const char *id, _Out_ void **out)');
  const send = fn('int32_t msuo_send(void *client, const char *id)');
  const sendCustom = fn('int32_t msuo_send_custom(void *client, const char *id)');
  const save = fn('int32_t msuo_save_token(void *client, const char *token)');
  const get = fn('int32_t msuo_get_token(void *client, _Out_ void **out)');
  const config = fn('int32_t msuo_load_config(void *client, const char *path, _Out_ int32_t *status)');
  const boot = fn('int32_t msuo_boot_cloudflare_tunnel(void *client, _Out_ int32_t *status)');
  // The actual C callback ABI is void(void*, const char*).
  const Notice = koffi.proto('void MsuoNotice(void *context, const char *text)');
  const setDispatcher = fn('int32_t msuo_set_observer_dispatcher(void *client, MsuoNotice *cb)');
  const setCustom = fn('int32_t msuo_set_custom_response_handler(void *client, MsuoNotice *cb, void *ctx)');
  const subscribe = fn('int32_t msuo_subscribe(void *client, const char *id, void *ctx, MsuoNotice *cb, _Out_ uint64_t *sub)');
  const unsubscribe = fn('int32_t msuo_unsubscribe(void *client, uint64_t sub)');
  const out = [null];
  check(create(endpoint, out));
  const handle = out[0];
  const events = [];
  let observer, custom;
  try {
    observer = koffi.register((_ctx, id) => { events.push({ kind: 'changed', id }); }, koffi.pointer(Notice));
    custom = koffi.register((_ctx, json) => { events.push({ kind: 'response', json }); }, koffi.pointer(Notice));
    check(setDispatcher(handle, observer));
    check(setCustom(handle, custom, null));
  } catch (e) {
    check(destroy(handle));
    if (observer) koffi.unregister(observer);
    if (custom) koffi.unregister(custom);
    throw e;
  }
  return {
    load: input => check(load(handle, input)),
    setMetadata: json => check(meta(handle, json)),
    setValue: (id, value) => check(set(handle, id, JSON.stringify(value))),
    getValue(id) {
      const result = [null];
      check(getValue(handle, id, result));
      return JSON.parse(owned(result[0]));
    },
    resolve(id) {
      const result = [null];
      check(resolve(handle, id, result));
      return JSON.parse(owned(result[0]));
    },
    subscribe(id) {
      const sub = [0];
      check(subscribe(handle, id, null, null, sub));
      return sub[0];
    },
    unsubscribe: sub => check(unsubscribe(handle, sub)),
    send: id => check(send(handle, id)),
    sendCustom: id => check(sendCustom(handle, id)),
    saveToken: token => check(save(handle, token)),
    getToken() {
      const result = [null];
      check(get(handle, result));
      return owned(result[0]);
    },
    loadConfig(path) {
      const result = [-1];
      check(config(handle, path, result));
      return result[0];
    },
    bootCloudflareTunnel() {
      const result = [-1];
      check(boot(handle, result));
      return result[0];
    },
    drainEvents: () => events.splice(0),
    close() {
      check(destroy(handle)); // clears subscriptions and handlers
      koffi.unregister(observer);
      koffi.unregister(custom);
      // Do not call lib.unload() for this NativeAOT library.
    }
  };
}
module.exports = { openMsuo };
```

**Standalone JavaScript example.** Save this as `run.cjs` next to
`msuo-native.cjs`. Change the action and observed IDs to ones from your
actual Global Schema. The native client is responsible for sending the request
and applying responses; the JavaScript code only orchestrates the binding.

```js
const { readFileSync } = require('node:fs');
const { openMsuo } = require('./msuo-native.cjs');

const [library, endpoint, schema, metadata, action, observed] = process.argv.slice(2);
if (![library, endpoint, schema, metadata, action, observed].every(Boolean))
  throw new Error('Provide library, endpoint, schema, metadata, action and observed ID');

const client = openMsuo(library, endpoint);
try {
  client.load(schema); // File path forwarded directly to native msuo_load.
  client.setMetadata(readFileSync(metadata, 'utf8'));
  if (process.env.MSUO_AUTH_TOKEN) client.saveToken(process.env.MSUO_AUTH_TOKEN);
  const subscription = client.subscribe(observed);
  client.send(action);
  console.log('Resolved ID:', client.resolve(observed).id);
  console.log('Changed IDs:', client.drainEvents().filter(e => e.kind === 'changed').map(e => e.id));
  client.unsubscribe(subscription);
} finally {
  client.close();
}
```

Run it with your backend endpoint, schema, metadata and IDs:

```sh
node run.cjs /absolute/path/to/msuo_client.so https://your-backend.example/Ingress GlobalSchema.json Metadata.json Refresh Status
```

On Windows use the DLL path instead. The command performs a real native HTTP
request. If authentication is required, provide the token through the
`MSUO_AUTH_TOKEN` environment variable rather than source code. For a GUI
application use a dedicated Node worker/child process to own the handle;
synchronous `send` blocks until the native request completes.

### TypeScript / Node.js

TypeScript uses exactly the same JavaScript FFI implementation at runtime.
Keep `msuo-native.cjs` from the preceding section. Install the compiler and
Node type declarations in addition to Koffi:

```sh
npm install koffi@3.5.1
npm install --save-dev typescript @types/node
```

Save this declaration file as `msuo-native.d.cts` next to the CommonJS
implementation. It provides type checking for native client methods, DUP
nodes, full JSON values, subscription handles, and custom/observer events.

```ts
export type DupScalar = string | number | boolean | null;
export type DupValue = DupScalar | DupValue[] | { [key: string]: DupValue };
export interface Dup {
  id: string;
  type: string;
  value: DupValue;
  children: Dup[];
}
export type Subscription = number | bigint;
export type MsuoEvent =
  | { kind: 'changed'; id: string }
  | { kind: 'response'; json: string };
export interface MsuoClient {
  load(input: string): void;             // JSON text OR file path
  setMetadata(json: string): void;
  setValue(id: string, value: DupValue): void;
  getValue(id: string): DupValue;
  resolve(id: string): Dup;
  subscribe(id: string): Subscription;
  unsubscribe(subscription: Subscription): void;
  send(id: string): void;
  sendCustom(id: string): void;
  saveToken(token: string): void;
  getToken(): string;
  loadConfig(path: string): 0 | 1 | 2;
  bootCloudflareTunnel(): 0 | 1 | 2;
  drainEvents(): MsuoEvent[];
  close(): void;
}
export function openMsuo(libraryPath: string, endpoint: string): MsuoClient;
```

Save this typed usage example as `run-ts.cts`:

```ts
import { readFileSync } from 'node:fs';
import { openMsuo, type Dup, type MsuoClient } from './msuo-native.cjs';

const [library, endpoint, schema, metadata, action, observed] = process.argv.slice(2);
if (![library, endpoint, schema, metadata, action, observed].every(Boolean))
  throw new Error('Provide library, endpoint, schema, metadata, action and observed ID');

const client: MsuoClient = openMsuo(library, endpoint);
try {
  client.load(schema);
  client.setMetadata(readFileSync(metadata, 'utf8'));
  if (process.env.MSUO_AUTH_TOKEN) client.saveToken(process.env.MSUO_AUTH_TOKEN);
  const subscription = client.subscribe(observed);
  client.send(action);
  const resolved: Dup = client.resolve(observed);
  console.log('Resolved ID:', resolved.id);
  console.log('Changed IDs:', client.drainEvents().flatMap(
    e => e.kind === 'changed' ? [e.id] : []
  ));
  client.unsubscribe(subscription);
} finally {
  client.close();
}
```

Compile and run from the project directory:

```sh
npx tsc --strict --target ES2022 --module NodeNext --skipLibCheck --types node run-ts.cts
node run-ts.cjs /absolute/path/to/msuo_client.so https://your-backend.example/Ingress GlobalSchema.json Metadata.json Refresh Status
```

The generated `run-ts.cjs` imports the same native FFI binding. No C# code
or compiler changes are needed for TypeScript specifically. Native library
architecture, callback lifetime, string ownership, and worker/thread
constraints are unchanged from JavaScript.

#### TypeScript in a VS Code extension

In a desktop VS Code extension, use the Node.js extension host to access this
binding (preferably via a dedicated Node child process owning the MSUO handle,
so blocking native requests do not block the extension host). The extension can
load the project's Global Schema and use action IDs from its UI. Bundle the
matching native library and Koffi native module, or use a configured local
library path. For a remote extension host, use the remote host OS/CPU and
filesystem. The webview is a separate browser context: forward a restricted
set of action IDs and component updates through
`webview.postMessage` and `webview.onDidReceiveMessage`; do not expose native
pointers or arbitrary execution. VS Code web-only extensions cannot directly
load an operating-system shared library.

References: [VS Code extension host](https://code.visualstudio.com/api/advanced-topics/extension-host),
[VS Code webview API](https://code.visualstudio.com/api/extension-guides/webview),
[TypeScript modules reference](https://www.typescriptlang.org/docs/handbook/modules/reference.html).

### React desktop (Electron and Node FFI)

React is the presentation layer. The browser renderer cannot directly load
the C ABI; the Electron Node utility process owns the native MSUOClient.
Reuse the JavaScript or TypeScript binding above. From an existing Electron +
React app, install `koffi@3.5.1`, place the native library built for the
target OS/CPU in a real filesystem directory outside ASAR, and package the
matching Koffi native module. Keep `contextIsolation: true`, `nodeIntegration: false`
and do not load untrusted remote content. A restricted IPC bridge forwards
action IDs, updates and snapshots; no new MSUO network client or backend is
needed. The UI never obtains raw native pointers.

**Utility process.** Start one native owner from the Electron main process
using `utilityProcess.fork()`. For illustration, a utility-process entry file
can load fixed, trusted input paths and handle a narrow command set.
The actual component IDs and actions are obtained from the supplied schema
and application configuration:

```js
// msuo-worker.cjs
const fs = require('node:fs');
const { openMsuo } = require('./msuo-native.cjs');
const [libraryPath, endpoint, schemaPath, metadataPath] = process.argv.slice(2);
const client = openMsuo(libraryPath, endpoint);
client.load(schemaPath);
client.setMetadata(fs.readFileSync(metadataPath, 'utf8'));
const subscription = client.subscribe('Status');

process.parentPort.on('message', ({ data }) => {
  try {
    let snapshot;
    if (data.op === 'refresh') {
      client.send('Refresh');
      snapshot = client.resolve('Status');
    } else if (data.op === 'getStatus') {
      snapshot = client.resolve('Status');
    } else if (data.op === 'close') {
      client.unsubscribe(subscription);
      client.close();
      process.parentPort.postMessage({ requestId: data.requestId, ok: true });
      return; // main process stops the worker after receiving the reply
    } else {
      throw new Error('Unsupported frontend operation');
    }
    const changes = client.drainEvents().filter(e => e.kind === 'changed');
    // Application-specific custom responses must be processed here after
    // send returns; do not pass authentication tokens to the renderer.
    process.parentPort.postMessage({
      requestId: data.requestId, ok: true, snapshot, changes
    });
  } catch (e) {
    // Surface a safe error to the renderer; keep internal details private.
    process.parentPort.postMessage({
      requestId: data.requestId, ok: false, error: 'MSUO operation failed'
    });
  }
});
```

If the frontend needs an explicitly custom action, add a whitelisted worker
command that calls `client.sendCustom(id)`, then consumes
`client.drainEvents()` after the call returns. On a successful authentication
response, parse the copied JSON and call `client.saveToken(token)` in this
native owner; send only UI-relevant status/navigation to the renderer.

The Electron main process should keep one worker and implement a
request/reply queue. The following is the IPC wiring for the two sample UI
operations (inside the existing app's ready callback; `win` is its
BrowserWindow and the paths and endpoint are trusted configuration):

```js
const { utilityProcess, ipcMain } = require('electron');
const { randomUUID } = require('node:crypto');

const worker = utilityProcess.fork(workerScriptPath,
  [libraryPath, endpoint, globalSchemaPath, metadataPath]);
const pending = new Map();

function request(op) {
  return new Promise((resolve, reject) => {
    const requestId = randomUUID();
    pending.set(requestId, { resolve, reject });
    worker.postMessage({ op, requestId });
  });
}
worker.on('message', result => {
  const request = pending.get(result.requestId);
  if (!request) return;
  pending.delete(result.requestId);
  if (result.ok) request.resolve(result); else request.reject(new Error(result.error));
});
worker.on('exit', () => {
  for (const { reject } of pending.values())
    reject(new Error('MSUO worker exited'));
  pending.clear();
});

// trustedRendererUrl is the exact local React entry URL loaded in win.
function trusted(e) {
  if (e.sender !== win.webContents || e.senderFrame?.url !== trustedRendererUrl)
    throw new Error('Untrusted renderer');
}
ipcMain.handle('msuo:status', e => { trusted(e); return request('getStatus'); });
ipcMain.handle('msuo:refresh', e => { trusted(e); return request('refresh'); });
```

On graceful application shutdown request `close`, await its reply, then stop
the utility process and remove the IPC handlers. Implement timeouts and worker-exit recovery in the host
application. Do not expose a general-purpose FFI invocation, arbitrary native
paths, arbitrary file loads or credentials to a renderer via IPC.

Expose a narrow interface in the Electron preload script:

```js
const { contextBridge, ipcRenderer } = require('electron');
contextBridge.exposeInMainWorld('msuo', {
  getStatus: () => ipcRenderer.invoke('msuo:status'),
  refresh: () => ipcRenderer.invoke('msuo:refresh')
});
```

Use that interface from a React functional component:

```jsx
import { useEffect, useState } from 'react';

export function StatusComponent() {
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');
  useEffect(() => {
    let mounted = true;
    window.msuo.getStatus().then(r => {
      if (mounted) setStatus(String(r.snapshot.value ?? ''));
    }).catch(() => { if (mounted) setError('Unable to load status'); });
    return () => { mounted = false; };
  }, []);
  async function refresh() {
    try {
      setError('');
      const r = await window.msuo.refresh();
      setStatus(String(r.snapshot.value ?? ''));
    } catch { setError('Unable to refresh'); }
  }
  return <section><p>{status}</p>
    <button onClick={refresh}>Refresh</button>
    {error && <p role="alert">{error}</p>}</section>;
}
```

For multiple independently bound React components, extend the narrow IPC
interface with validated subscribe/unsubscribe commands, and publish
copied ID-change notifications to those components. Keep the subscription
handles in the native owner and remove the React event listener during
component cleanup. Do not run blocking FFI sends on the renderer or the
Electron main process. Do not mutate the client inside a native callback;
the example collects copied events and processes them after the native call.

**Reference:** [Koffi callbacks](https://koffi.dev/callbacks),
[Koffi output parameters](https://koffi.dev/output),
[Electron utility process](https://www.electronjs.org/docs/latest/api/utility-process),
[Electron contextBridge](https://www.electronjs.org/docs/latest/api/context-bridge).

### Any other native frontend language

Map the C types in `include/msuo_client.h` to the host language's native FFI
facility. Specifically:

- `void *` is an opaque handle/context. Treat it as a token, not dereferenceable state.
- `int32_t` is a signed 32-bit status: zero success; nonzero error.
- `uint64_t` is the subscription handle; use the full 64-bit type.
- `const char *` arguments are NUL-terminated UTF-8. Output `char **` and
  `msuo_last_error()` strings belong to the native library and must be released
  exactly once with `msuo_free_string`.
- Use the C calling convention (cdecl on Windows). Keep callback trampolines
  and their contexts valid until unsubscribed/destroyed. Callback strings are
  borrowed only during the call; copy them before deferring to a UI thread.
- Own native handles in one serialized worker/session, call normal
  `send(id)` or explicit custom send, and never reconstruct the HTTP contract in
  the frontend. Dispose subscriptions, then destroy the client. Never unload
  the NativeAOT library while any calls or callbacks may exist.

A Python `ctypes` example already exists in the native tests. Analogous
bindings in Rust, C++, C#, Swift, etc. follow the same header and lifecycle
rules. The browser case requires a separately designed trusted bridge or a
web-compatible MSUO implementation; an operating-system DLL is not a browser
module.

### Binding example verification

The v1.3 versions of the Dart FFI and Node/Koffi code blocks were exercised with
the previous Linux x64 v1.3 native library: schema loading, resolution, mutation, observer
callbacks, local real native HTTP send, and forced custom response handling
passed. Dart network calls ran on a worker isolate. Node used Koffi 3.5.1.
The standalone JavaScript and strict TypeScript examples were also compiled/run
against the local native HTTP fixture; both returned HTTP 200 and observer
notifications. The Electron renderer/main-process wiring, VS Code integration
and Windows deployment instructions are guidance, not tested complete apps.
No live backend account was created for these documentation tests. The
new v1.4 methods were also smoke-tested through the Dart, JavaScript and
strict TypeScript binding examples using disabled configuration and auth-token
read/write/clear. They follow the same ownership/threading rules. For a legacy endpoint-based binding, call
`loadConfig("Config.json")` at native-host startup (e.g. Flutter worker,
Node/Electron main process or VS Code extension host), not in a browser
renderer. `getToken()` stays inside the trusted host; expose only necessary
session status to webviews or browsers.


## Build and verification

The shared library is platform-specific. Linux x64 is the binary built and tested here.
Windows x64 NativeAOT publishing requires a Windows toolchain; there is no verified Windows
DLL in this archive. On Windows x64, open **64-bit PowerShell as Administrator**,
change to the extracted package directory, and run the prerequisite installer once:

```powershell
.\install-prerequisites.ps1
```

It checks for the exact .NET SDK 9.0.321 and a working MSVC x64 toolchain/Windows SDK.
Missing tools are installed from official Microsoft URLs; the SDK SHA-512 is pinned and
both installer signatures are verified. It installs or adds the Visual Studio 2022
Build Tools C++ workload with recommended components, without modifying an existing
full Visual Studio IDE. Internet access, sufficient disk space, and an eligible Windows x64
installation are required. No automatic reboot or global execution-policy change is performed.
If exit code 3010 is reported, restart Windows and rerun the prerequisites installer.
If Windows blocks a downloaded script, review its contents before unblocking that specific file.
The installer was syntax-checked, but actual Windows installation remains untested.

Once prerequisites are verified, run:

```powershell
.\build-windows.ps1
```

It writes bin/win-x64/msuo_client.dll. Alternatively:
```
dotnet publish src/MSUOClient.Native.csproj -c Release -r win-x64 -o bin/win-x64
```

Linux build command used in this environment (GNU C/C++ toolchain):
```sh
dotnet publish src/MSUOClient.Native.csproj -c Release -r linux-x64 -p:CppCompilerAndLinker=gcc -o bin/linux-x64
```

Do not attempt to unload the NativeAOT library after loading it. Platform support and
minimum distribution versions require further testing.

The ABI test covers load/resolve/modify/add/remove, monotonic subscription handles,
multiple subscribers, default update and optional hook, unsubscribe including callback self-removal,
reloading subscriptions, wire headers, metadata, real local HTTP, raw custom routing, case-insensitive
custom types, per-request forced routing (also after errors), and strict rejection of invalid normal DUPs.
The loopback fixture is not the actual MSUO kernel. The v1.2 optional legacy Egress projection passed a direct live OptiSpec SignUp test; v1.3 retained that implementation and reran the local regressions.

## Explicit changes relative to the prior C# port

Added explicit AddSchema(parentId, json) and ModifySchema(id, json) methods to the copy
of MSUOClient.cs in this package. The existing managed file in Library was not overwritten.
ConfigureAwait(false) was added in the native build's managed transport path so a caller
can wait synchronously without trying to resume on a foreign UI synchronization context.
The adapter performs queued foreign dispatch only after state commit; the managed Observer
contract and normal patch semantics remain intact. In v1.1, the ingress custom dispatcher
is evaluated before strict parsing, and the raw callback plus per-send opt-in described above
were the only v1.1 runtime changes. The v1.2 change is an explicit opt-in egress
projection of the resolved strict DUP; it does not change Ingress, normal LiveJSON,
or the current standard wire contract.

The project targets .NET 9 to match the supplied existing stack. .NET 9 has reached its support
end date (2026-11-10); use a supported runtime/toolchain for production distribution in a
separate reviewed upgrade. The package is a development build, not a production security certification.

### Verified native build receipt

- Build host: Debian 13 Linux x64; .NET SDK 9.0.321 / runtime and ILCompiler 9.0.23.
- NativeAOT publish completed successfully. Dependency audit was disabled for the cached offline build; no new dependencies were introduced.
- ELF x86-64 shared library; highest referenced glibc symbol version is GLIBC_2.34. Other
  system dependencies and behavior on older distributions have not been independently tested.
- All 33 exported MSUO symbols match the C header; all 26 v1.4 symbols retained.
- Native test executable linked directly against the shared library and passed on 2026-12-27.
- Shared library SHA-256: 031463adaa3151b5eb3791531b82ebebdb7666e6630b0a4d240c8b161ab87950

To reproduce the native test on Linux, open two terminals in this package directory:

```sh
python3 tests/loopback_fixture.py 8765
```

```sh
gcc -std=c11 -pthread -Iinclude tests/abi_test.c "$PWD/bin/linux-x64/msuo_client.so" -Wl,-rpath,"$PWD/bin/linux-x64" -o abi_test
./abi_test http://127.0.0.1:8765/ingress
```

Additional egress fixture (validates real native HTTP body, headers, raw response,
automatic and forced routing, token save, and unchanged resolved LiveJSON):

```sh
python3 tests/legacy_egress_test.py
```

The optional `--live` flag targets the real OptiSpec endpoint and creates one
synthetic user record if the backend accepts it. It is not a mock backend or
a proxy. It must not be used by routine automated tests.

File-source regression (no backend traffic):

```sh
python3 tests/load_sources_test.py
```

v1.6 retains the existing DUP child structure and egress/ingress routing.
The full JSON value contract is covered by the additional structured-values test. No live OptiSpec account or
Cloudflare connection is created by the tests.

Run the new tunnel integration test on isolated Linux x64 with Python 3 and
gcc (no actual Cloudflare processes should be running):

```sh
python3 tests/network_to_edge_test.py
```

It exercises the actual compiled ABI with a harmless executable named
cloudflared and synthetic tokens, including independently launched processes
and concurrent callers. It does not claim to verify a live Cloudflare
connection. See TEST-RESULTS.txt for current verification and limitations.


Native configuration regression:

```sh
python3 tests/client_config_test.py
```

This checks config-first initialization, actual configured-endpoint HTTP
egress, validation, legacy projection, authentication preservation, fixed
port mismatch rejection, actual OS-assigned listener port reporting and
dynamic tunnel deferral. No external service is contacted.
