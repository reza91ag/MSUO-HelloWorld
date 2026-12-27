// Standalone Dart FFI smoke test; no Flutter engine, cloud service or network
// requests outside the in-process loopback HTTP server.
import 'dart:convert';
import 'dart:io';
import '../lib/msuo_native.dart';

Future<void> main(List<String> args) async {
  if (args.length != 1)
    throw ArgumentError('Pass the absolute native library path.');
  final source = Directory.current.parent;
  final dir = Directory.systemTemp.createTempSync('msuo-ffi-config-');
  final server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
  final endpoint = 'http://127.0.0.1:${server.port}/Ingress';
  final config =
      jsonDecode(File('${source.path}/Config.json').readAsStringSync())
          as Map<String, dynamic>;
  (config['MSUO-Client'] as Map<String, dynamic>)['Endpoint'] = endpoint;
  final path = File('${dir.path}/Config.json');
  path.writeAsStringSync(jsonEncode(config));
  var requests = 0;
  Object? error;
  server.listen((request) async {
    try {
      final json = jsonDecode(await utf8.decoder.bind(request).join()) as Map;
      if (request.uri.path != '/Ingress' ||
          request.headers.value('Page') != 'Authenticate' ||
          request.headers.value('Authorization') != null ||
          json['Data']['value']['E-Mail'] != 'hello@world' ||
          json['Data']['value']['Password'] != 'HelloWorld!') {
        throw StateError('Unexpected native egress');
      }
      requests++;
      request.response.headers.contentType = ContentType.json;
      request.response.write(jsonEncode({
        'id': 'MSUO-Response',
        'type': 'CUSTOM',
        'value': {'AuthToken': 'local-fixture-auth', 'E-Mail': 'hello@world'}
      }));
    } catch (e) {
      error = e;
      request.response.statusCode = 400;
    } finally {
      await request.response.close();
    }
  });
  MsuoClient? client;
  try {
    client = await MsuoClient.fromConfig(args.single, path.path);
    if (client.endpoint != endpoint ||
        client.port != 5002 ||
        client.boundPort != 0 ||
        client.tunnelStatus != 0) throw StateError('Native config mismatch');
    client.load('${source.path}/GlobalSchema.json');
    client.setMetadataDictionary(
        File('${source.path}/Metadata.json').readAsStringSync());
    Map<String, dynamic>? response;
    await client.sendCustom('SignUp',
        onCustomResponse: (json) => response = json);
    if (error != null) throw StateError('Fixture error: $error');
    if (requests != 1 ||
        response?['value']['AuthToken'] != 'local-fixture-auth') {
      throw StateError('Native send/callback mismatch');
    }
    client.saveToken(response!['value']['AuthToken'] as String);
    if (client.getToken() != 'local-fixture-auth')
      throw StateError('Auth save failed');
    client.saveToken('');
    if (client.getToken().isNotEmpty) throw StateError('Auth clear failed');
    print(
        'PASS Dart FFI native config, schema, native send and callback, auth save and clear');
  } finally {
    client?.dispose();
    await server.close(force: true);
    dir.deleteSync(recursive: true);
  }
}
