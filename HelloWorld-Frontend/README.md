# HelloWorld frontend

The Flutter presentation layer binds the **MSUOClient C ABI v1.6** included in native/. It does not reproduce the MSUO networking logic or authentication storage in Dart.

## Configuration and schema

- Config.json: App/Network-to-Edge retains Enabled beside Provider. The new top-level MSUO-Client contains Port (5002, local hosting preference) and Endpoint (http://127.0.0.1:5001/Ingress, backend). LegacyValueFields remains the existing optional wire projection. The frontend passes the file path to native msuo_create_from_config; the C# client reads and validates all of these fields and runs optional tunnel startup. Dart never parses Config.json in production.
- Port policy: this desktop UI does not host HTTP, so no listener is bound. Executable HTTP hosts may configure 0, bind to 0 and report the assigned port through msuo_report_bound_port. For a separate web build hosted via npx, explicitly match the fixed port (e.g. npx serve -s build/web -l 5002). This native Flutter template has not been converted to Flutter Web.
- GlobalSchema.json: the single app-level input schema. The ABI's `msuo_load` receives the file path. Authenticate contains SignUp, E-Mail and Password. Welcome contains UserEmail, WelcomeMessage and SignOut.
- Metadata.json: SignUp maps to the backend SignUp logic action. The existing deployed-format value projection is declared in Config.json; send resolves the schema and metadata inside MSUOClient.

Flutter's native FFI wrapper uses native config-first initialization, port getters, config reload, optional explicit boot retry, and the authentication token getter. Native callbacks execute synchronously within the worker's native send call; the wrapper copies the payload and forwards it to the application handler on the UI isolate afterwards. The custom handler stores the actual response token and navigates to the welcome page.

## Build and run

From the full project root, follow README.md. On Windows run native/build-windows.ps1 once after installing its prerequisites; select the frontend launch configuration or run `flutter run -d windows` from frontend/. On Linux x64 the matching prebuilt .so is provided; use `flutter run -d linux` with a reachable MSUO backend. The default local backend URL is http://127.0.0.1:5001/Ingress.

No Windows native DLL is included. This is a desktop native example, not a Flutter Web build.

## Optional local integration test

A local HTTP shape fixture is retained for isolated frontend checks. It is not the MSUO backend. Launch it in this directory:

```sh
python3 hello_world_fixture.py 37067
```

In another terminal on Linux, from this frontend project's frontend/ subfolder:

```sh
flutter pub get
MSUO_TEST_ENDPOINT=http://127.0.0.1:37067/Ingress flutter test
```

The test uses the real C ABI. It checks initial schema demo credentials, rejects invalid credentials, handles a successful response, displays the email, signs out (clearing native token and live password), and signs up again. The test creates a temporary configuration file containing the test-only endpoint (no runtime production override). Alternatively point MSUO_TEST_ENDPOINT at your running HelloWorld kernel backend. Set MSUO_TEST_LIBRARY to an absolute platform-specific native library path if needed.

A standalone Dart FFI smoke test also uses an in-process loopback HTTP fixture:
```sh
dart test/native_config_smoke.dart "$(realpath ../native/bin/linux-x64/msuo_client.so)"
```
See TEST-RESULTS.txt for the verification status and limitations of each test.

## Binding compact table rows

The Dart binding's Object? accepts JSON scalars, null, maps and lists.
getValue, setValue, add, modify, remove and resolve call the native ABI.
subscribe and unsubscribe bind a row or ancestor to a native observer, with
notifications copied before the native callback returns. During a send the
worker isolate uses a temporary dispatcher and restores the original UI
dispatcher when the native call completes. Application callbacks run on
the UI isolate after committing the changes.

```dart
final binding = client.subscribe('row-1', (id) {
  final value = client.getValue(id);
  // Refresh the bound row with the committed value.
});
client.setValue('row-1', {'Name': 'Sample A', 'Cells': [1, 2]});
client.unsubscribe(binding);
```

The HelloWorld signup presentation and schema are unchanged. An additional
standalone smoke test, from the frontend/ subfolder, verifies object/array
CRUD and local and remote observer notifications:

```sh
dart test/structured_values_smoke.dart "$(realpath ../native/bin/linux-x64/msuo_client.so)"
```
