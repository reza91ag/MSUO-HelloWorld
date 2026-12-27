#include "msuo_client.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <pthread.h>

static msuo_client_handle client;
static int standard_count, custom_count, parent_count, extra_count, route_count;
static const char *route_expected;
static const char *route_expected_second;
static int check_response, self_count, read_in_callback = 1;
static msuo_subscription_id self_sub;
static pthread_t call_thread;

static const char *schema =
    "{\"id\":\"root\",\"type\":\"object\",\"value\":null,\"children\":["
      "{\"id\":\"page1\",\"type\":\"page\",\"value\":null,\"children\":["
        "{\"id\":\"balance\",\"type\":\"number\",\"value\":10,\"children\":[]},"
        "{\"id\":\"refresh\",\"type\":\"component\",\"value\":null,\"children\":[]},"
        "{\"id\":\"customTrigger\",\"type\":\"component\",\"value\":null,\"children\":[]}"
      "]}]}";

static void ok(int status) {
    if (status != MSUO_OK) {
        char *error = msuo_last_error();
        fprintf(stderr, "ABI error: %s\n", error ? error : "(unavailable)");
        msuo_free_string(error);
        exit(1);
    }
}
static void rejected(int status, const char* expected) {
    assert(status == MSUO_ERROR);
    char *message = msuo_last_error();
    assert(message && strstr(message, expected));
    msuo_free_string(message);
}
static char *resolve(const char *id) {
    char *json = NULL; ok(msuo_resolve(client, id, &json)); assert(json != NULL); return json;
}
static void value_equals(const char *id, const char *expected) {
    char *json = NULL;
    ok(msuo_get_value(client, id, &json));
    assert(strcmp(json, expected) == 0);
    msuo_free_string(json);
}
static void MSUO_CALL standard(void *component, const char *id) {
    assert(pthread_equal(call_thread, pthread_self()));
    assert(component != NULL);
    int *counter = component;
    (*counter)++;
    if (counter == &standard_count) {
        assert(strcmp(id, "balance") == 0);
        if (check_response) value_equals(id, "42");
        // Resolve further proves callback reads committed state and is reentrant.
        if (read_in_callback) {
            char *json = resolve(id);
            assert(strstr(json, "\"id\":\"balance\""));
            msuo_free_string(json);
        }
    } else if (counter == &self_count) {
        ok(msuo_unsubscribe(client, self_sub));
    }
}
static void MSUO_CALL custom(void *component, const char *id) {
    assert(component == &standard_count);
    assert(strcmp(id, "balance") == 0);
    custom_count++;
}
static void MSUO_CALL route(void *context, const char *json) {
    assert(pthread_equal(call_thread, pthread_self()));
    assert(context == &route_count);
    assert(route_expected && strstr(json, route_expected));
    if (route_expected_second) assert(strstr(json, route_expected_second));
    route_count++;
}

int main(int argc, char **argv) {
    assert(argc == 2);
    call_thread = pthread_self();
    assert(msuo_abi_version() == 1);
    ok(msuo_create(argv[1], &client));
    ok(msuo_load(client, schema));
    value_equals("balance", "10");
    msuo_subscription_id balance, parent, extra, second;
    rejected(msuo_subscribe(client, "balance", &standard_count, NULL, &balance), "dispatcher");
    ok(msuo_set_observer_dispatcher(client, standard));
    ok(msuo_subscribe(client, "balance", &standard_count, NULL, &balance));
    ok(msuo_subscribe(client, "page1", &parent_count, NULL, &parent));
    ok(msuo_subscribe(client, "extra", &extra_count, NULL, &extra));
    ok(msuo_set_value(client, "balance", "11"));
    assert(standard_count == 1 && parent_count == 1 && custom_count == 0);
    ok(msuo_set_value(client, "balance", "11.0"));
    assert(standard_count == 1 && parent_count == 1);

    // Independent subscriptions on the same DUP.
    ok(msuo_subscribe(client, "balance", &standard_count, custom, &second));
    ok(msuo_modify(client, "balance", "{\"id\":\"balance\",\"type\":\"number\",\"value\":12}"));
    assert(standard_count == 3 && parent_count == 2 && custom_count == 1);
    rejected(msuo_modify(client, "balance", "{\"id\":\"incorrect\",\"type\":\"number\",\"value\":13}"), "root ID");
    rejected(msuo_modify(client, "balance", "{\"id\":\"balance\",\"type\":\"wrong\",\"value\":13}"), "type mismatch");
    value_equals("balance", "12");

    ok(msuo_add(client, "page1", "{\"id\":\"extra\",\"type\":\"string\",\"value\":\"hello\"}"));
    assert(extra_count == 1 && parent_count == 3);
    value_equals("extra", "\"hello\"");
    rejected(msuo_add(client, "page1", "{\"id\":\"extra\",\"type\":\"string\",\"value\":null}"), "already exists");
    ok(msuo_remove(client, "extra"));
    assert(extra_count == 2 && parent_count == 4);
    char *missing = (char*)1;
    rejected(msuo_resolve(client, "extra", &missing), "Unknown DUP ID");
    assert(missing == NULL);
    rejected(msuo_remove(client, "root"), "global schema root");

    // Reload rebuilds native index without dropping existing subscriptions.
    ok(msuo_load(client, schema));
    value_equals("balance", "10");
    assert(standard_count == 5 && custom_count == 2);
    ok(msuo_unsubscribe(client, second));

    // Self-unsubscribe from within the default dispatcher must not deadlock.
    ok(msuo_subscribe(client, "balance", &self_count, NULL, &self_sub));
    ok(msuo_set_value(client, "balance", "15"));
    assert(self_count == 1);
    ok(msuo_set_value(client, "balance", "16"));
    assert(self_count == 1);
    value_equals("balance", "16");
    // A caller must register the handler before forcing custom routing.
    rejected(msuo_send_custom(client, "refresh"), "Register a custom response handler");
    ok(msuo_set_custom_response_handler(client, route, &route_count));

    // Real loopback HTTP round-trip, response/ingress patch and observer callbacks.
    ok(msuo_set_metadata_dictionary(client,
        "{\"refresh\":{\"id\":\"refresh\",\"actions\":[\"Fixture.Refresh\"]},"
        "\"customTrigger\":{\"id\":\"customTrigger\",\"actions\":[\"Fixture.Custom\"]}}"));
    ok(msuo_save_token(client, "fixture-token"));
    int previous = standard_count;
    int previous_parent = parent_count;
    int routes = route_count;

    // Force exactly one ordinary, matching response into the raw handler.
    route_expected = "\"id\"";
    route_expected_second = "balance";
    ok(msuo_send_custom(client, "refresh"));
    assert(route_count == ++routes);
    assert(standard_count == previous && parent_count == previous_parent);
    value_equals("balance", "16");

    // The following regular send patches and notifies (no sticky force flag).
    check_response = 1;
    ok(msuo_send(client, "refresh"));
    assert(route_count == routes);
    assert(standard_count == ++previous && parent_count == ++previous_parent);
    value_equals("balance", "42");
    check_response = 0;

    // Legacy custom response still works.
    route_expected = "unmapped";
    route_expected_second = "hello";
    ok(msuo_send(client, "customTrigger"));
    assert(route_count == ++routes);

    // All casings explicitly route before strict deserialization, even for
    // a known ID with structured value and dictionary children.
    const char *cases[] = {"custom", "Custom", "CUSTOM"};
    for (size_t i = 0; i < sizeof(cases) / sizeof(cases[0]); ++i) {
        char meta[256];
        snprintf(meta, sizeof(meta), "{\"id\":\"customTrigger\",\"actions\":[\"%s\"]}", cases[i]);
        ok(msuo_set_metadata(client, "customTrigger", meta));
        route_expected = cases[i];
        route_expected_second = "fixture-only";
        ok(msuo_send(client, "customTrigger"));
        assert(route_count == ++routes);
    }

    // Unknown ID is routed raw, even with no custom marker.
    ok(msuo_set_metadata(client, "customTrigger", "{\"id\":\"customTrigger\",\"actions\":[\"Fixture.Unknown\"]}"));
    route_expected = "unmapped";
    route_expected_second = "fixture-only";
    ok(msuo_send(client, "customTrigger"));
    assert(route_count == ++routes);

    // No identifiable component: raw bare JSON goes to the handler.
    ok(msuo_set_metadata(client, "customTrigger", "{\"id\":\"customTrigger\",\"actions\":[\"Fixture.NoId\"]}"));
    route_expected = "arbitrary payload";
    route_expected_second = "nested";
    ok(msuo_send(client, "customTrigger"));
    assert(route_count == ++routes);

    // Known malformed normal response remains an error; no implicit relaxation.
    ok(msuo_set_metadata(client, "customTrigger", "{\"id\":\"customTrigger\",\"actions\":[\"Fixture.InvalidKnown\"]}"));
    rejected(msuo_send(client, "customTrigger"), "Children must be an array");
    assert(route_count == routes);
    // Explicitly forcing the same payload works without a strict parse.
    route_expected = "balance";
    route_expected_second = "invalid";
    ok(msuo_send_custom(client, "customTrigger"));
    assert(route_count == ++routes);
    assert(standard_count == previous && parent_count == previous_parent);
    value_equals("balance", "42");

    // Forced failure does not leak routing into the next call.
    ok(msuo_set_metadata(client, "customTrigger", "{\"id\":\"customTrigger\",\"actions\":[\"Fixture.Failed\"]}"));
    rejected(msuo_send_custom(client, "customTrigger"), "MSUO HTTP error: 500");
    ok(msuo_set_value(client, "balance", "41"));
    previous = standard_count;
    check_response = 1;
    ok(msuo_send(client, "refresh"));
    assert(standard_count == previous + 1 && route_count == routes);
    check_response = 0;

    // Malformed DUP children remain invalid independently of the value kind.
    rejected(msuo_modify(client, "balance", "{\"id\":\"balance\",\"type\":\"number\",\"value\":42,\"children\":{}}"), "Children must be an array");

    // Unsubscribe, then mutate: no notification for removed observer.
    ok(msuo_unsubscribe(client, balance));
    previous = standard_count;
    ok(msuo_set_value(client, "balance", "50"));
    assert(standard_count == previous);
    ok(msuo_unsubscribe(client, extra));
    ok(msuo_unsubscribe(client, parent));
    ok(msuo_set_observer_dispatcher(client, NULL));
    ok(msuo_destroy(client));
    rejected(msuo_resolve(client, "balance", &missing), "Unknown MSUO client handle");
    puts("PASS: native ABI lifecycle, strict schema CRUD, errors, observers, reload, real HTTP, raw custom routing, case-insensitive custom types, and per-request forced routing.");
    return 0;
}
