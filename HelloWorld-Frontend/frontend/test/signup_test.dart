import 'dart:io';
import 'dart:convert';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:hello_world/main.dart';

void main() {
  testWidgets('Native v1.5 signup, response token and repeatable sign-out',
      (tester) async {
    final library =
        Platform.environment['MSUO_TEST_LIBRARY'] ?? defaultNativeLibrary();
    final endpoint = Platform.environment['MSUO_TEST_ENDPOINT'];
    if (endpoint == null) {
      fail('Set MSUO_TEST_ENDPOINT to the local fixture or test backend.');
    }
    // Test-only override is written to a real file. Production Dart never
    // reads or overrides the native configuration endpoint.
    final source = Directory.current.parent;
    final temp = Directory.systemTemp.createTempSync('msuo-config-test-');
    addTearDown(() => temp.deleteSync(recursive: true));
    for (final name in ['GlobalSchema.json', 'Metadata.json']) {
      File('${source.path}/$name').copySync('${temp.path}/$name');
    }
    final config =
        jsonDecode(File('${source.path}/Config.json').readAsStringSync())
            as Map<String, dynamic>;
    (config['MSUO-Client'] as Map<String, dynamic>)['Endpoint'] = endpoint;
    File('${temp.path}/Config.json').writeAsStringSync(jsonEncode(config));
    await tester.pumpWidget(HelloWorldApp(
      libraryPath: library,
      configDirectory: temp.path,
    ));

    final submit = find.byKey(const Key('signup_submit'));
    final password = find.byKey(const Key('signup_password'));
    final success = find.byKey(const Key('signup_success'));
    final error = find.byKey(const Key('signup_error'));
    final profile = find.byKey(const Key('profile_email'));

    Future<void> waitFor(Finder target) async {
      final deadline = DateTime.now().add(const Duration(seconds: 40));
      while (DateTime.now().isBefore(deadline)) {
        await Future<void>.delayed(const Duration(milliseconds: 60));
        await tester.pump(const Duration(milliseconds: 200));
        if (target.evaluate().isNotEmpty) return;
        if (find
            .byKey(const Key('configuration_error'))
            .evaluate()
            .isNotEmpty) {
          fail(
              'MSUO initialization failed: ${tester.widget<Text>(find.byKey(const Key('configuration_error'))).data}');
        }
      }
      fail('Timed out waiting for expected UI state: $target');
    }

    await tester.runAsync(() async {
      await waitFor(submit);
    });
    await tester.pumpAndSettle();
    expect(
        tester
            .widget<TextField>(find.byKey(const Key('signup_email')))
            .controller!
            .text,
        'hello@world');
    expect(tester.widget<TextField>(password).controller!.text, 'HelloWorld!');

    await tester.enterText(password, 'wrong');
    await tester.runAsync(() async {
      await tester.tap(submit);
      await waitFor(error);
    });
    await tester.pumpAndSettle();
    expect(success, findsNothing);
    expect(error, findsOneWidget);

    await tester.enterText(password, 'HelloWorld!');
    await tester.runAsync(() async {
      await tester.tap(submit);
      await waitFor(success);
    });
    await tester.pumpAndSettle();
    expect(tester.widget<Text>(profile).data, 'hello@world');
    expect(find.text('Hello, World!'), findsOneWidget);

    await tester.tap(find.byKey(const Key('signout_button')));
    await tester.pumpAndSettle();
    expect(submit, findsOneWidget);
    expect(tester.widget<TextField>(password).controller!.text, '');
    expect(profile, findsNothing);

    await tester.enterText(password, 'HelloWorld!');
    await tester.runAsync(() async {
      await tester.tap(submit);
      await waitFor(success);
    });
    await tester.pumpAndSettle();
    expect(tester.widget<Text>(profile).data, 'hello@world');
    await tester.tap(find.byKey(const Key('signout_button')));
    await tester.pumpAndSettle();
    expect(submit, findsOneWidget);
    await tester.pumpWidget(const SizedBox.shrink());
  }, timeout: const Timeout(Duration(seconds: 100)));
}
