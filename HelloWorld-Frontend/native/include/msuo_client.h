#ifndef MSUO_CLIENT_H
#define MSUO_CLIENT_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#ifdef _WIN32
#define MSUO_CALL __cdecl
#else
#define MSUO_CALL
#endif

typedef void *msuo_client_handle;
typedef uint64_t msuo_subscription_id;
enum { MSUO_OK = 0, MSUO_ERROR = -1 };

/* Callback context is opaque; caller owns it. ID/JSON string is borrowed only
   until the callback returns. Never free it. Copy it for deferred UI updates.
   Callbacks execute on the thread performing the ABI operation.
   Reads and unsubscribe are permitted within callbacks; other operations are not.
   Do not wait on another thread that needs this same client while in a callback. */
typedef void (MSUO_CALL *msuo_observer_fn)(void *component, const char *id);
typedef void (MSUO_CALL *msuo_custom_response_fn)(void *context, const char *response_json);

/* Inputs: NUL-terminated UTF-8 strings, valid for duration of call.
   Outputs: native-allocated UTF-8, call msuo_free_string exactly once.
   On error, read msuo_last_error immediately on the same thread.
   Native handles are opaque tokens, never dereference them. */
int32_t MSUO_CALL msuo_abi_version(void);
int32_t MSUO_CALL msuo_create(const char *endpoint, msuo_client_handle *out_client);
/* Initialize from the native Config.json loader; Endpoint is read natively.
   Port is the local hosting preference, not the backend's port. */
int32_t MSUO_CALL msuo_create_from_config(const char *config_path, msuo_client_handle *out_client);
int32_t MSUO_CALL msuo_destroy(msuo_client_handle client);
int32_t MSUO_CALL msuo_get_endpoint(msuo_client_handle client, char **out_endpoint);
int32_t MSUO_CALL msuo_get_port(msuo_client_handle client, int32_t *out_port);
/* The host binds its real listener; port 0 requests OS assignment.
   Report the actual bound port; 0 means no listener is reported.
   Does not bind a socket or alter Config.json. */
int32_t MSUO_CALL msuo_report_bound_port(msuo_client_handle client, int32_t port);
int32_t MSUO_CALL msuo_get_bound_port(msuo_client_handle client, int32_t *out_port);
/* Optional legacy field mapping, returned as JSON array or JSON null. */
int32_t MSUO_CALL msuo_get_legacy_value_fields(msuo_client_handle client, const char *id, char **out_json);

/* LiveJSON operations. Load rebuilds the internal tree/index while retaining
   subscriptions. Modify's explicit ID must equal the patch root ID.
   Add attaches a new, globally unique subtree to the specified existing parent. */
/* global_schema_json_or_path: JSON text (starting with '{' or '[' after
   optional whitespace/BOM), or a relative/absolute path to a schema file.
   Both use the same strict validation and preserve ID subscriptions. */
int32_t MSUO_CALL msuo_load(msuo_client_handle client, const char *global_schema_json_or_path);
int32_t MSUO_CALL msuo_modify(msuo_client_handle client, const char *id, const char *dup_patch_json);
int32_t MSUO_CALL msuo_resolve(msuo_client_handle client, const char *id, char **out_json);
/* Insert a plain DUP or a complete local component:
   {"dup":{"id":"Open","type":"Button","value":"Open","children":[]},
    "metadata":{"README.md":["OpenFile"]}}
   The metadata is the sender entry (not the whole dictionary). The DUP is
   inserted and its metadata registered before observer notification. Only
   the raw DUP is stored in LiveJSON; send keeps the existing wire format.
   Removing a bundled component also removes its owned binding. */
int32_t MSUO_CALL msuo_add(msuo_client_handle client, const char *parent_id, const char *component_or_dup_json);
int32_t MSUO_CALL msuo_remove(msuo_client_handle client, const char *id);
/* Values are complete JSON tokens (null, scalar, object or array).
   Structured values are opaque data; child DUPs remain separately indexed. */
int32_t MSUO_CALL msuo_get_value(msuo_client_handle client, const char *id, char **out_value_json);
int32_t MSUO_CALL msuo_set_value(msuo_client_handle client, const char *id, const char *value_json);

/* Metadata is separate from the schema. Send resolves the sender's binding.
   Legacy: {"Open":{"id":"Open","actions":["OpenFile"]}}
   Declarative: {"Open":{"row-1":["OpenFile"]}} (one target, action string
   or ordered string array). The target DUP and its normal id/actions metadata
   go on the wire, and its App/Page ancestry determines the headers.
   SetMetadata can change the target at runtime; send still takes one sender ID.
   Egress/ingress and observer behavior are unchanged.
   This call blocks (HTTP timeout 30 sec); run off a UI thread if necessary.
   Calls against a single handle are serialized. */
int32_t MSUO_CALL msuo_set_metadata_dictionary(msuo_client_handle client, const char *dictionary_json);
int32_t MSUO_CALL msuo_set_metadata(msuo_client_handle client, const char *id, const char *metadata_json);
int32_t MSUO_CALL msuo_remove_metadata(msuo_client_handle client, const char *id);
/* The authentication token is client-local and in-memory. Save "" to clear.
   Get returns an allocated UTF-8 copy; free with msuo_free_string.
   These functions never read or write the Cloudflare tunnel token. */
int32_t MSUO_CALL msuo_save_token(msuo_client_handle client, const char *token);
int32_t MSUO_CALL msuo_get_token(msuo_client_handle client, char **out_token);

/* Load the existing frontend Config.json (path, not GlobalSchema JSON).
   If App.Network-to-Edge.Enabled is true, automatically start or reuse its
   configured Cloudflare tunnel. Otherwise no OS process is launched.
   Retry uses the last successfully loaded config. Status is -1 on error.
   Neither operation kills existing processes. Destroy does not stop tunnels.
   STARTED means a local process launched, not a confirmed edge connection. */
enum {
    MSUO_TUNNEL_DISABLED = 0,
    MSUO_TUNNEL_ALREADY_RUNNING = 1,
    MSUO_TUNNEL_STARTED = 2,
    MSUO_TUNNEL_DEFERRED = 3
};
/* Dynamic port + enabled tunnel defers until a host reports its bound
   port and calls boot. Reload cannot change an existing session endpoint. */
int32_t MSUO_CALL msuo_get_tunnel_status(msuo_client_handle client, int32_t *out_tunnel_status);
int32_t MSUO_CALL msuo_load_config(msuo_client_handle client, const char *config_path,
                                  int32_t *out_tunnel_status);
int32_t MSUO_CALL msuo_boot_cloudflare_tunnel(msuo_client_handle client,
                                             int32_t *out_tunnel_status);
int32_t MSUO_CALL msuo_send(msuo_client_handle client, const char *id);
/* Force only this request's response to the registered custom response handler.
   No LiveJSON patch or observer update occurs for that response. */
int32_t MSUO_CALL msuo_send_custom(msuo_client_handle client, const char *id);
/* Explicit legacy wire projection for this send only. value_fields_json is a
   JSON array of direct leaf IDs to project into the root value object
   (root value must be null when projecting). Remaining children become ID-keyed
   objects for transport. Empty [] projects no fields. Canonical LiveJSON is
   unchanged. force_custom_response is 0 for automatic routing, 1 to force it. */
int32_t MSUO_CALL msuo_send_legacy(msuo_client_handle client, const char *id,
                                   const char *value_fields_json, int32_t force_custom_response);

/* Register the standard update function once per client. Keep dispatcher,
   component and optional custom callback valid until unregistered.
   A NULL optional_callback still calls the standard dispatcher.
   Non-NULL optional_callback runs AFTER the standard update if still subscribed.
   Subscriptions can target IDs not yet present; each call returns an independent ID. */
int32_t MSUO_CALL msuo_set_observer_dispatcher(msuo_client_handle client, msuo_observer_fn dispatcher);
int32_t MSUO_CALL msuo_subscribe(msuo_client_handle client, const char *id, void *component,
                                msuo_observer_fn optional_callback, msuo_subscription_id *out_subscription);
int32_t MSUO_CALL msuo_unsubscribe(msuo_client_handle client, msuo_subscription_id subscription);

/* Optional raw JSON response hook. Called before strict DUP deserialization when
   type is custom (case-insensitive), ID is absent/unknown, or the send was forced.
   Receives the canonical envelope's data payload or the bare response. */
int32_t MSUO_CALL msuo_set_custom_response_handler(msuo_client_handle client,
                                                   msuo_custom_response_fn callback, void *context);

char *MSUO_CALL msuo_last_error(void);
void MSUO_CALL msuo_free_string(char *output);

#ifdef __cplusplus
}
#endif

#endif
