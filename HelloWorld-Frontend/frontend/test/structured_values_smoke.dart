// Real native ABI test; requires no Flutter engine or external backend.
import 'dart:convert';
import 'dart:io';
import '../lib/msuo_native.dart';

Map<String, dynamic> dup(String id, String type, Object? value,
        [List<Map<String, dynamic>> children = const []]) =>
    {'id': id, 'type': type, 'value': value, 'children': children};

void check(bool condition, String reason) {
  if (!condition) throw StateError(reason);
}

Future<void> main(List<String> args) async {
  final temp = Directory.systemTemp.createTempSync('msuo-table-dart-');
  final server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
  final endpoint = 'http://127.0.0.1:${server.port}/Ingress';
  final config = File('${temp.path}/Config.json')
    ..writeAsStringSync(jsonEncode({
      'App': {'Network-to-Edge': {'Enabled': false}},
      'MSUO-Client': {'Endpoint': endpoint, 'Port': 5002}
    }));
  final response = {'label': 'from backend', 'cells': [2, null]};
  Object? fixtureError;
  server.listen((request) async {
    try {
      final body = jsonDecode(await utf8.decoder.bind(request).join()) as Map;
      check(body['data']['children'][0]['value']['label'] == 'changed',
          'Native egress did not send the structured row.');
      request.response.headers.contentType = ContentType.json;
      request.response.write(jsonEncode(dup('table', 'MSUOTable', null,
          [dup('row', 'Row', response)])));
    } catch (e) {
      fixtureError = e;
      request.response.statusCode = 400;
    } finally {
      await request.response.close();
    }
  });
  MsuoClient? client;
  try {
    final c = client = await MsuoClient.fromConfig(args.single, config.path);
    final original = {'label': 'initial', 'cells': [1, {'ok': true}]};
    c.load(jsonEncode(dup('app', 'App', null, [
      dup('page', 'Page', null, [
        dup('table', 'MSUOTable', null, [dup('row', 'Row', original)])
      ])
    ])));
    c.setMetadataDictionary('{"table":{"id":"table","actions":["Update"]}}');
    final events = <String>[];
    final row = c.subscribe('row', (id) {
      check(c.getValue(id) is Map || c.getValue(id) is List, 'Observer saw invalid data.');
      events.add(id);
    });
    final table = c.subscribe('table', events.add);
    c.setValue('row', {'cells': [1.0, {'ok': true}], 'label': 'initial'});
    check(events.isEmpty, 'Equivalent object notified.');
    c.modify('row', dup('row', 'Row', {'label': 'changed', 'cells': [1]}));
    check(events.join(',') == 'row,table', 'Local row/table observers failed: $events');
    check((c.resolve('row')['value'] as Map)['label'] == 'changed', 'Resolve failed.');
    events.clear();
    c.add('table', dup('newRow', 'Row', [1, {'value': 'opaque'}]));
    check(c.getValue('newRow') is List && events.join(',') == 'table', 'Add failed.');
    c.remove('newRow');
    check(events.join(',') == 'table,table', 'Remove failed.');
    events.clear();

    // Normal ingress applies the row patch on the native send worker.
    await c.send('table', onCustomResponse: (_) => throw StateError('Unexpected custom route.'));
    if (fixtureError != null) throw StateError('Fixture error: $fixtureError');
    check((c.getValue('row') as Map)['label'] == 'from backend', 'Ingress did not update row.');
    check(events.join(',') == 'row,table', 'Remote observers not delivered on UI isolate.');
    events.clear();
    c.setValue('row', ['array', 1]);
    check(events.join(',') == 'row,table', 'UI dispatcher not restored.');
    c.unsubscribe(row);
    c.unsubscribe(table);
    events.clear();
    c.setValue('row', []);
    check(events.isEmpty, 'Unsubscribed observer notified.');
    print('PASS Dart native table values, CRUD, local + remote observers and unsubscribe.');
  } finally {
    client?.dispose();
    await server.close(force: true);
    temp.deleteSync(recursive: true);
  }
}
