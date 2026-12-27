// Thin Dart FFI binding. No networking, LiveJSON implementation, metadata
// processing, simulated database or token storage is implemented in Dart.
import 'dart:convert';
import 'dart:ffi';
import 'dart:isolate';
import 'package:ffi/ffi.dart';

typedef _Handle = Pointer<Void>;
typedef _Text = Pointer<Utf8>;
typedef _ResponseCallback = Void Function(Pointer<Void>, Pointer<Utf8>);
typedef _ResponsePointer = Pointer<NativeFunction<_ResponseCallback>>;
typedef _CreateNative = Int32 Function(_Text, Pointer<_Handle>);
typedef _CreateDart = int Function(_Text, Pointer<_Handle>);
typedef _UnaryNative = Int32 Function(_Handle, _Text);
typedef _UnaryDart = int Function(_Handle, _Text);
typedef _BinaryNative = Int32 Function(_Handle, _Text, _Text);
typedef _BinaryDart = int Function(_Handle, _Text, _Text);
typedef _RegisterNative = Int32 Function(
    _Handle, _ResponsePointer, Pointer<Void>);
typedef _RegisterDart = int Function(_Handle, _ResponsePointer, Pointer<Void>);
typedef _QueryNative = Int32 Function(_Handle, _Text, Pointer<_Text>);
typedef _QueryDart = int Function(_Handle, _Text, Pointer<_Text>);
typedef _DestroyNative = Int32 Function(_Handle);
typedef _DestroyDart = int Function(_Handle);
typedef _LastErrorNative = _Text Function();
typedef _LastErrorDart = _Text Function();
typedef _FreeNative = Void Function(_Text);
typedef _FreeDart = void Function(_Text);

class _Abi {
  final DynamicLibrary library;
  _Abi(String libraryPath) : library = DynamicLibrary.open(libraryPath) {
    final version = library.lookupFunction<Int32 Function(), int Function()>(
      'msuo_abi_version',
    )();
    if (version != 1) throw StateError('Expected C ABI version 1.');
  }

  void check(int status) {
    if (status == 0) return;
    final ptr = library.lookupFunction<_LastErrorNative, _LastErrorDart>(
      'msuo_last_error',
    )();
    String message = 'MSUO error $status';
    if (ptr != nullptr) {
      try {
        message = ptr.toDartString();
      } finally {
        free(ptr);
      }
    }
    throw StateError(message);
  }

  void free(_Text ptr) =>
      library.lookupFunction<_FreeNative, _FreeDart>('msuo_free_string')(ptr);

  _Text text(String value) {
    if (value.contains('\u0000'))
      throw ArgumentError('Embedded NUL in C string');
    return value.toNativeUtf8();
  }

  _Handle createFromConfig(String configPath) {
    final input = text(configPath);
    final output = calloc<_Handle>();
    try {
      check(library.lookupFunction<_CreateNative, _CreateDart>(
        'msuo_create_from_config',
      )(input, output));
      return output.value;
    } finally {
      malloc.free(input);
      calloc.free(output);
    }
  }

  void unary(String name, _Handle handle, String arg) {
    final input = text(arg);
    try {
      check(library.lookupFunction<_UnaryNative, _UnaryDart>(name)(
        handle,
        input,
      ));
    } finally {
      malloc.free(input);
    }
  }

  void binary(String name, _Handle handle, String first, String second) {
    final a = text(first);
    try {
      final b = text(second);
      try {
        check(library.lookupFunction<_BinaryNative, _BinaryDart>(name)(
          handle,
          a,
          b,
        ));
      } finally {
        malloc.free(b);
      }
    } finally {
      malloc.free(a);
    }
  }

  String query(String name, _Handle handle, String id) {
    final input = text(id);
    final output = calloc<_Text>();
    try {
      check(library.lookupFunction<_QueryNative, _QueryDart>(name)(
        handle,
        input,
        output,
      ));
      try {
        return output.value.toDartString();
      } finally {
        free(output.value);
      }
    } finally {
      malloc.free(input);
      calloc.free(output);
    }
  }

  String getText(String name, _Handle handle) {
    final out = calloc<_Text>();
    try {
      check(library.lookupFunction<Int32 Function(_Handle, Pointer<_Text>),
          int Function(_Handle, Pointer<_Text>)>(name)(handle, out));
      try {
        return out.value.toDartString();
      } finally {
        free(out.value);
      }
    } finally {
      calloc.free(out);
    }
  }

  int getInt(String name, _Handle handle) {
    final out = calloc<Int32>();
    try {
      check(library.lookupFunction<Int32 Function(_Handle, Pointer<Int32>),
          int Function(_Handle, Pointer<Int32>)>(name)(handle, out));
      return out.value;
    } finally {
      calloc.free(out);
    }
  }

  void reportBoundPort(_Handle handle, int port) =>
      check(library.lookupFunction<Int32 Function(_Handle, Int32),
          int Function(_Handle, int)>('msuo_report_bound_port')(handle, port));

  int loadConfig(_Handle handle, String path) {
    final input = text(path);
    final out = calloc<Int32>();
    try {
      check(library.lookupFunction<
          Int32 Function(_Handle, _Text, Pointer<Int32>),
          int Function(_Handle, _Text, Pointer<Int32>)>('msuo_load_config')(
        handle,
        input,
        out,
      ));
      return out.value;
    } finally {
      malloc.free(input);
      calloc.free(out);
    }
  }

  int bootCloudflareTunnel(_Handle handle) {
    final out = calloc<Int32>();
    try {
      check(library.lookupFunction<Int32 Function(_Handle, Pointer<Int32>),
          int Function(_Handle, Pointer<Int32>)>('msuo_boot_cloudflare_tunnel')(
        handle,
        out,
      ));
      return out.value;
    } finally {
      calloc.free(out);
    }
  }

  void sendLegacy(
      _Handle handle, String id, String fieldsJson, bool forceCustomResponse) {
    final a = text(id);
    try {
      final b = text(fieldsJson);
      try {
        check(library.lookupFunction<
            Int32 Function(_Handle, _Text, _Text, Int32),
            int Function(_Handle, _Text, _Text, int)>('msuo_send_legacy')(
          handle,
          a,
          b,
          forceCustomResponse ? 1 : 0,
        ));
      } finally {
        malloc.free(b);
      }
    } finally {
      malloc.free(a);
    }
  }

  void setCustomHandler(_Handle handle, _ResponsePointer callback) =>
      check(library.lookupFunction<_RegisterNative, _RegisterDart>(
        'msuo_set_custom_response_handler',
      )(handle, callback, nullptr));

  void setObserverDispatcher(_Handle handle, _ResponsePointer callback) =>
      check(library.lookupFunction<Int32 Function(_Handle, _ResponsePointer),
          int Function(_Handle, _ResponsePointer)>(
        'msuo_set_observer_dispatcher',
      )(handle, callback));

  int subscribe(_Handle handle, String id, int context) {
    final input = text(id);
    final output = calloc<Uint64>();
    try {
      check(library.lookupFunction<
          Int32 Function(_Handle, _Text, Pointer<Void>, _ResponsePointer,
              Pointer<Uint64>),
          int Function(_Handle, _Text, Pointer<Void>, _ResponsePointer,
              Pointer<Uint64>)>('msuo_subscribe')(
        handle, input, Pointer<Void>.fromAddress(context), nullptr, output,
      ));
      return output.value;
    } finally {
      malloc.free(input);
      calloc.free(output);
    }
  }

  void unsubscribe(_Handle handle, int subscription) =>
      check(library.lookupFunction<Int32 Function(_Handle, Uint64),
          int Function(_Handle, int)>('msuo_unsubscribe')(handle, subscription));

  void destroy(_Handle handle) => check(
          library.lookupFunction<_DestroyNative, _DestroyDart>('msuo_destroy')(
        handle,
      ));
}

// The same native session token is used in the worker isolate. Native callbacks
// execute on the thread calling msuo_send. Copy response JSON before return.
typedef _Change = (int, String);
typedef _SendResult = ({List<String> responses, List<_Change> changes});

_SendResult _sendWorker(String libraryPath, int address, String id,
    String? legacyFieldsJson, bool forceCustomResponse,
    int? uiDispatcherAddress) {
  final abi = _Abi(libraryPath);
  final handle = Pointer<Void>.fromAddress(address);
  final messages = <String>[];
  final changes = <_Change>[];
  Object? callbackError;
  void receive(Pointer<Void> context, Pointer<Utf8> json) {
    try {
      messages.add(json.toDartString());
    } catch (error) {
      callbackError = error;
    }
  }

  final callback = NativeCallable<_ResponseCallback>.isolateLocal(receive);

  // Native notices are delivered on the synchronous ABI calling thread.
  // Route them through this isolate for the duration of a send. Copy the
  // borrowed UTF-8 bytes before returning; restore the UI dispatcher after.
  final observer = uiDispatcherAddress == null
      ? null
      : NativeCallable<_ResponseCallback>.isolateLocal((Pointer<Void> context, Pointer<Utf8> id) {
          try {
            changes.add((context.address, id.toDartString()));
          } catch (error) {
            callbackError = error;
          }
        });
  var observerRegistered = false;
  var registered = false;
  try {
    if (observer != null) {
      abi.setObserverDispatcher(handle, observer.nativeFunction);
      observerRegistered = true;
    }
    abi.setCustomHandler(handle, callback.nativeFunction);
    registered = true;
    if (legacyFieldsJson != null) {
      abi.sendLegacy(handle, id, legacyFieldsJson, forceCustomResponse);
    } else {
      abi.unary(
          forceCustomResponse ? 'msuo_send_custom' : 'msuo_send', handle, id);
    }
    if (callbackError != null) throw StateError('Native callback copy failed.');
    return (responses: messages, changes: changes);
  } finally {
    try {
      if (registered) abi.setCustomHandler(handle, nullptr);
    } finally {
      try {
        if (observerRegistered) {
          abi.setObserverDispatcher(handle,
              _ResponsePointer.fromAddress(uiDispatcherAddress!));
        }
      } finally {
        observer?.close();
        callback.close();
      }
    }
  }
}

Future<_SendResult> _sendWithoutBlockingUi(
  String path,
  int address,
  String id,
  String? legacyFieldsJson,
  bool forceCustomResponse,
  int? uiDispatcherAddress,
) =>
    Isolate.run(() => _sendWorker(
        path, address, id, legacyFieldsJson, forceCustomResponse,
        uiDispatcherAddress));

class MsuoClient {
  final String libraryPath;
  final _Abi _abi;
  late final _Handle _handle;
  bool _sending = false;
  bool _disposed = false;
  bool _disposePending = false;
  NativeCallable<_ResponseCallback>? _observerDispatcher;
  final _pendingChanges = <_Change>[];
  final _observerCallbacks = <int, void Function(String)>{};
  final _subscriptionContexts = <int, int>{};
  int _nextContext = 0;

  MsuoClient._fromHandle(this.libraryPath, int address)
      : _abi = _Abi(libraryPath) {
    _handle = Pointer<Void>.fromAddress(address);
  }

  static Future<MsuoClient> fromConfig(String libraryPath, String path) async {
    // All config parsing, validation and optional tunnel startup is native.
    final address = await Isolate.run(
        () => _Abi(libraryPath).createFromConfig(path).address);
    return MsuoClient._fromHandle(libraryPath, address);
  }

  void _requireIdle() {
    if (_disposed || _disposePending) throw StateError('Client disposed.');
    if (_sending) throw StateError('Client is sending.');
  }

  // v1.3 accepts either the file path or JSON text unchanged.
  void load(String input) {
    _requireIdle();
    _abi.unary('msuo_load', _handle, input);
    _deliverChanges();
  }

  // Reload the actual Config.json through the native loader.
  // Run startup off the UI isolate just as for send, and serialize access
  // to the same native handle until initialization completes.
  Future<int> loadConfig(String path) async {
    _requireIdle();
    _sending = true;
    final libraryPath = this.libraryPath;
    final address = _handle.address;
    try {
      return await Isolate.run(() => _Abi(libraryPath)
          .loadConfig(Pointer<Void>.fromAddress(address), path));
    } finally {
      _sending = false;
      if (_disposePending) _destroy();
    }
  }

  Future<int> bootCloudflareTunnel() async {
    _requireIdle();
    _sending = true;
    final libraryPath = this.libraryPath;
    final address = _handle.address;
    try {
      return await Isolate.run(() => _Abi(libraryPath)
          .bootCloudflareTunnel(Pointer<Void>.fromAddress(address)));
    } finally {
      _sending = false;
      if (_disposePending) _destroy();
    }
  }

  String getToken() {
    _requireIdle();
    return _abi.getText('msuo_get_token', _handle);
  }

  String get endpoint {
    _requireIdle();
    return _abi.getText('msuo_get_endpoint', _handle);
  }

  int get port {
    _requireIdle();
    return _abi.getInt('msuo_get_port', _handle);
  }

  int get boundPort {
    _requireIdle();
    return _abi.getInt('msuo_get_bound_port', _handle);
  }

  int get tunnelStatus {
    _requireIdle();
    return _abi.getInt('msuo_get_tunnel_status', _handle);
  }

  void reportBoundPort(int port) {
    _requireIdle();
    _abi.reportBoundPort(_handle, port);
  }

  void setMetadataDictionary(String metadataJson) {
    _requireIdle();
    _abi.unary('msuo_set_metadata_dictionary', _handle, metadataJson);
  }

  /// A complete JSON value: scalar, null, Map<String, dynamic> or List.
  void setValue(String id, Object? value) {
    _requireIdle();
    _abi.binary('msuo_set_value', _handle, id, jsonEncode(value));
    _deliverChanges();
  }

  Object? getValue(String id) {
    _requireIdle();
    return jsonDecode(_abi.query('msuo_get_value', _handle, id));
  }

  void modify(String id, Map<String, dynamic> dup) {
    _requireIdle();
    _abi.binary('msuo_modify', _handle, id, jsonEncode(dup));
    _deliverChanges();
  }

  void add(String parentId, Map<String, dynamic> dup) {
    _requireIdle();
    _abi.binary('msuo_add', _handle, parentId, jsonEncode(dup));
    _deliverChanges();
  }

  void remove(String id) {
    _requireIdle();
    _abi.unary('msuo_remove', _handle, id);
    _deliverChanges();
  }

  /// Receive native change notifications after the operation has returned.
  /// The ID identifies the row or subscribed ancestor, not a nested value key.
  int subscribe(String id, void Function(String) onChange) {
    _requireIdle();
    if (_observerDispatcher == null) {
      final dispatcher = NativeCallable<_ResponseCallback>.isolateLocal(
          (Pointer<Void> context, Pointer<Utf8> changedId) {
        _pendingChanges.add((context.address, changedId.toDartString()));
      });
      try {
        _abi.setObserverDispatcher(_handle, dispatcher.nativeFunction);
        _observerDispatcher = dispatcher;
      } catch (_) {
        dispatcher.close();
        rethrow;
      }
    }
    final context = ++_nextContext;
    final subscription = _abi.subscribe(_handle, id, context);
    _observerCallbacks[context] = onChange;
    _subscriptionContexts[subscription] = context;
    return subscription;
  }

  void unsubscribe(int subscription) {
    _requireIdle();
    _abi.unsubscribe(_handle, subscription);
    _observerCallbacks.remove(_subscriptionContexts.remove(subscription));
  }

  void _deliverChanges([List<_Change> remote = const []]) {
    final changes = [..._pendingChanges, ...remote];
    _pendingChanges.clear();
    for (final (context, id) in changes) {
      if (_disposed) break;
      _observerCallbacks[context]?.call(id);
    }
  }

  Map<String, dynamic> resolve(String id) {
    _requireIdle();
    return jsonDecode(_abi.query('msuo_resolve', _handle, id))
        as Map<String, dynamic>;
  }

  void saveToken(String token) {
    _requireIdle();
    _abi.unary('msuo_save_token', _handle, token);
  }

  Future<void> send(
    String id, {
    required void Function(Map<String, dynamic>) onCustomResponse,
  }) =>
      _send(id, onCustomResponse, false);

  Future<void> sendCustom(
    String id, {
    required void Function(Map<String, dynamic>) onCustomResponse,
  }) =>
      _send(id, onCustomResponse, true);

  Future<void> _send(
      String id,
      void Function(Map<String, dynamic>) onCustomResponse,
      bool forceCustomResponse) async {
    _requireIdle();
    _sending = true;
    late _SendResult result;
    try {
      final fields = _abi.query('msuo_get_legacy_value_fields', _handle, id);
      result = await _sendWithoutBlockingUi(libraryPath, _handle.address, id,
          fields == 'null' ? null : fields, forceCustomResponse,
          _observerDispatcher?.nativeFunction.address);
    } finally {
      _sending = false;
      if (_disposePending) _destroy();
    }
    if (_disposed) return;
    // Forward native callback data on the UI isolate AFTER msuo_send returns.
    // The ABI deliberately prohibits mutating calls inside a native callback,
    // so the caller can now safely invoke msuo_save_token from its UI callback.
    _deliverChanges(result.changes);
    for (final json in result.responses) {
      if (_disposed) break;
      onCustomResponse(jsonDecode(json) as Map<String, dynamic>);
    }
  }

  void _destroy() {
    if (_disposed) return;
    _abi.destroy(_handle);
    _disposed = true;
    _observerDispatcher?.close();
    _observerDispatcher = null;
    _observerCallbacks.clear();
    _subscriptionContexts.clear();
    _pendingChanges.clear();
  }

  void dispose() {
    if (_disposed) return;
    if (_sending) {
      _disposePending = true;
      return;
    }
    _destroy();
  }
}
