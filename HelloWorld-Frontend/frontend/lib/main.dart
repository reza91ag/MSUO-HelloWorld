// HelloWorld presentation layer. All DUP operations, sends, callbacks,
// authentication storage and Cloudflare startup use the native MSUO client.
import 'dart:io';
import 'package:flutter/material.dart';
import 'msuo_native.dart';

const _ink = Color(0xff24354a);
const _accent = Color(0xff246d65);
const _cream = Color(0xfff8f6f0);

String _join(String directory, String file) =>
    File('$directory${Platform.pathSeparator}$file').absolute.path;

String defaultConfigDirectory() {
  const configured = String.fromEnvironment('MSUO_CONFIG_DIR');
  if (configured.isNotEmpty) return Directory(configured).absolute.path;
  // Works when launched from the frontend folder, its enclosing MSUO
  // frontend, or a built desktop executable nested under frontend/build.
  for (final start in [
    Directory.current,
    File(Platform.resolvedExecutable).parent,
  ]) {
    var dir = start.absolute;
    for (var i = 0; i < 12; i++) {
      if (File(_join(dir.path, 'Config.json')).existsSync() &&
          File(_join(dir.path, 'GlobalSchema.json')).existsSync()) {
        return dir.path;
      }
      final parent = dir.parent;
      if (parent.path == dir.path) break;
      dir = parent;
    }
  }
  return Directory.current.parent.absolute.path;
}

String defaultNativeLibrary([String? configDirectory]) {
  const configured = String.fromEnvironment('MSUO_LIBRARY');
  if (configured.isNotEmpty) return File(configured).absolute.path;
  final dir = configDirectory ?? defaultConfigDirectory();
  if (Platform.isWindows) {
    return _join(dir, 'native/bin/win-x64/msuo_client.dll');
  }
  if (Platform.isLinux) {
    return _join(dir, 'native/bin/linux-x64/msuo_client.so');
  }
  throw UnsupportedError(
      'This template packages Windows/Linux desktop bindings.');
}

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  final directory = defaultConfigDirectory();
  runApp(HelloWorldApp(
    libraryPath: defaultNativeLibrary(directory),
    configDirectory: directory,
  ));
}

class HelloWorldApp extends StatefulWidget {
  final String libraryPath;
  final String configDirectory;

  const HelloWorldApp({
    required this.libraryPath,
    required this.configDirectory,
    super.key,
  });

  @override
  State<HelloWorldApp> createState() => _HelloWorldAppState();
}

class _HelloWorldAppState extends State<HelloWorldApp> {
  MsuoClient? _client;
  bool _ready = false;
  String? _configurationError;

  @override
  void initState() {
    super.initState();
    _initialize();
  }

  Future<void> _initialize() async {
    MsuoClient? client;
    try {
      String inputPath(String name) => _join(widget.configDirectory, name);
      final configPath = inputPath('Config.json');
      // The C ABI reads Endpoint, Port, legacy fields and optional tunnel
      // configuration. The presentation layer passes only the file path.
      client = await MsuoClient.fromConfig(widget.libraryPath, configPath);
      if (!mounted) {
        client.dispose();
        return;
      }

      _client = client;
      // No inline schema or frontend-generated HTTP request.
      client.load(inputPath('GlobalSchema.json'));
      client.setMetadataDictionary(
          File(inputPath('Metadata.json')).readAsStringSync());
      setState(() => _ready = true);
    } catch (error) {
      client?.dispose();
      _client = null;
      if (mounted) {
        setState(() => _configurationError = error.toString());
      }
    }
  }

  @override
  void dispose() {
    _client?.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => MaterialApp(
        title: 'HelloWorld',
        debugShowCheckedModeBanner: false,
        theme: ThemeData(
          useMaterial3: true,
          scaffoldBackgroundColor: _cream,
          colorScheme: ColorScheme.fromSeed(seedColor: _accent),
          fontFamily: null,
          inputDecorationTheme: InputDecorationTheme(
            filled: true,
            fillColor: const Color(0xfff7f9f8),
            border: OutlineInputBorder(
              borderRadius: BorderRadius.circular(14),
              borderSide: const BorderSide(color: Color(0xffd9e3df)),
            ),
            enabledBorder: OutlineInputBorder(
              borderRadius: BorderRadius.circular(14),
              borderSide: const BorderSide(color: Color(0xffd9e3df)),
            ),
          ),
          filledButtonTheme: FilledButtonThemeData(
              style: FilledButton.styleFrom(
            backgroundColor: _accent,
            foregroundColor: Colors.white,
            minimumSize: const Size.fromHeight(52),
            shape:
                RoundedRectangleBorder(borderRadius: BorderRadius.circular(14)),
            textStyle:
                const TextStyle(fontWeight: FontWeight.w600, fontSize: 15),
          )),
        ),
        home: _ready
            ? SignUpPage(client: _client!)
            : Scaffold(
                body: Center(
                  child: _configurationError == null
                      ? const CircularProgressIndicator()
                      : Padding(
                          padding: const EdgeInsets.all(32),
                          child: Text(
                            'Could not initialize the MSUO client.\n\n$_configurationError',
                            key: const Key('configuration_error'),
                            textAlign: TextAlign.center,
                          ),
                        ),
                ),
              ),
      );
}

String _value(MsuoClient client, String id) =>
    client.resolve(id)['value']?.toString() ?? '';

class _Frame extends StatelessWidget {
  final Widget child;
  final double width;
  const _Frame({required this.child, this.width = 460});

  @override
  Widget build(BuildContext context) => Scaffold(
        body: SafeArea(
          child: Center(
            child: SingleChildScrollView(
              padding: const EdgeInsets.symmetric(horizontal: 24, vertical: 32),
              child: ConstrainedBox(
                constraints: BoxConstraints(maxWidth: width),
                child: Container(
                  decoration: BoxDecoration(
                    color: Colors.white,
                    borderRadius: BorderRadius.circular(28),
                    border: Border.all(color: const Color(0xffe6e9e3)),
                    boxShadow: const [
                      BoxShadow(
                        blurRadius: 42,
                        offset: Offset(0, 14),
                        color: Color(0x0f24354a),
                      )
                    ],
                  ),
                  padding: const EdgeInsets.all(32),
                  child: child,
                ),
              ),
            ),
          ),
        ),
      );
}

class _Brand extends StatelessWidget {
  const _Brand();
  @override
  Widget build(BuildContext context) => const Row(
        children: [
          Icon(Icons.hub_rounded, color: _accent, size: 25),
          SizedBox(width: 8),
          Text('HelloWorld',
              style: TextStyle(
                  color: _ink, fontWeight: FontWeight.w700, fontSize: 17)),
        ],
      );
}

class SignUpPage extends StatefulWidget {
  final MsuoClient client;
  const SignUpPage({required this.client, super.key});

  @override
  State<SignUpPage> createState() => _SignUpPageState();
}

class _SignUpPageState extends State<SignUpPage> {
  late final TextEditingController _email;
  late final TextEditingController _password;
  bool _busy = false;
  bool _navigated = false;
  bool _hidePassword = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _email = TextEditingController(text: _value(widget.client, 'E-Mail'));
    _password = TextEditingController(text: _value(widget.client, 'Password'));
  }

  Future<void> _signUp() async {
    if (_busy || _navigated) return;
    if (_email.text.trim().isEmpty || _password.text.isEmpty) {
      setState(() => _error = 'Enter the demo email and password.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      // The client resolves SignUp via the loaded Global Schema + metadata.
      // Legacy value projection is configured by ID in Config.json, not here.
      widget.client.setValue('E-Mail', _email.text.trim());
      widget.client.setValue('Password', _password.text);
      await widget.client
          .sendCustom('SignUp', onCustomResponse: _handleResponse);
      if (mounted && !_navigated && _error == null) {
        setState(() => _error = 'No authentication response was received.');
      }
    } catch (_) {
      if (mounted && !_navigated) {
        setState(() => _error =
            'Could not complete signup. Check that the backend is running.');
      }
    } finally {
      if (mounted && !_navigated) setState(() => _busy = false);
    }
  }

  // Application-specific response callback. This is intentionally outside the
  // kernel and C ABI. It runs after the native send returns on the UI isolate.
  void _handleResponse(Map<String, dynamic> response) {
    if (!mounted || _navigated) return;
    final raw = response['value'];
    final values = raw is Map ? raw : const {};
    final token = values['AuthToken'];
    final email = values['E-Mail'];
    final success = response['type']?.toString().toLowerCase() == 'success';
    if (!success ||
        token is! String ||
        token.isEmpty ||
        email is! String ||
        email.isEmpty) {
      setState(() => _error = success
          ? 'The response did not contain the expected session details.'
          : values['Message']?.toString() ?? 'Registration failed.');
      return;
    }

    // Save the real backend-generated token, verify via the new ABI getter,
    // and update the welcome component's live JSON, not a local token cache.
    widget.client.saveToken(token);
    if (widget.client.getToken() != token) {
      widget.client.saveToken('');
      setState(() => _error = 'Could not save the authentication session.');
      return;
    }
    widget.client.setValue('UserEmail', email);
    widget.client.setValue('Password', '');
    _password.clear();
    _navigated = true;

    Navigator.of(context).pushReplacement(MaterialPageRoute<void>(
      builder: (_) => WelcomePage(client: widget.client),
    ));
  }

  @override
  void dispose() {
    _email.dispose();
    _password.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => _Frame(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            const _Brand(),
            const SizedBox(height: 32),
            const Text('Hello, world.',
                style: TextStyle(
                    color: _ink,
                    fontWeight: FontWeight.w800,
                    fontSize: 33,
                    letterSpacing: -1.2)),
            const SizedBox(height: 8),
            const Text('Create your demo account to explore MSUO.',
                style: TextStyle(color: Color(0xff62746e), fontSize: 15)),
            const SizedBox(height: 28),
            TextField(
              key: const Key('signup_email'),
              controller: _email,
              onChanged: (value) =>
                  widget.client.setValue('E-Mail', value.trim()),
              keyboardType: TextInputType.emailAddress,
              textInputAction: TextInputAction.next,
              decoration: const InputDecoration(
                labelText: 'Email',
                prefixIcon: Icon(Icons.alternate_email_rounded),
              ),
              enabled: !_busy,
            ),
            const SizedBox(height: 14),
            TextField(
              key: const Key('signup_password'),
              controller: _password,
              onChanged: (value) => widget.client.setValue('Password', value),
              obscureText: _hidePassword,
              decoration: InputDecoration(
                labelText: 'Password',
                prefixIcon: const Icon(Icons.lock_outline_rounded),
                suffixIcon: IconButton(
                    tooltip: _hidePassword ? 'Show password' : 'Hide password',
                    onPressed: () =>
                        setState(() => _hidePassword = !_hidePassword),
                    icon: Icon(_hidePassword
                        ? Icons.visibility_outlined
                        : Icons.visibility_off_outlined)),
              ),
              enabled: !_busy,
              onSubmitted: (_) => _signUp(),
            ),
            const SizedBox(height: 10),
            const Text('Demo password: HelloWorld!',
                style: TextStyle(color: Color(0xff72837d), fontSize: 12)),
            const SizedBox(height: 24),
            FilledButton(
              key: const Key('signup_submit'),
              onPressed: _busy ? null : _signUp,
              child: _busy
                  ? const SizedBox.square(
                      dimension: 20,
                      child: CircularProgressIndicator(strokeWidth: 2),
                    )
                  : const Text('Sign up'),
            ),
            if (_error != null)
              Padding(
                padding: const EdgeInsets.only(top: 14),
                child: Text(_error!,
                    key: const Key('signup_error'),
                    style:
                        TextStyle(color: Theme.of(context).colorScheme.error)),
              ),
          ],
        ),
      );
}

class WelcomePage extends StatefulWidget {
  final MsuoClient client;
  const WelcomePage({required this.client, super.key});

  @override
  State<WelcomePage> createState() => _WelcomePageState();
}

class _WelcomePageState extends State<WelcomePage> {
  String? _error;

  void _signOut() {
    try {
      // Empty string is the native auth-token-clear operation. SignOut is a
      // presentation action, not an additional backend LogicNode.
      widget.client.saveToken('');
      if (widget.client.getToken().isNotEmpty) {
        throw StateError('Token was not cleared.');
      }
      widget.client.setValue('UserEmail', '');
      widget.client.setValue('Password', '');
      Navigator.of(context).pushReplacement(MaterialPageRoute<void>(
        builder: (_) => SignUpPage(client: widget.client),
      ));
    } catch (_) {
      setState(() => _error = 'Could not clear the session. Please try again.');
    }
  }

  @override
  Widget build(BuildContext context) => _Frame(
        width: 540,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            const _Brand(),
            const SizedBox(height: 26),
            Container(
              padding: const EdgeInsets.all(14),
              decoration: BoxDecoration(
                  color: const Color(0xffedf5f2),
                  borderRadius: BorderRadius.circular(18)),
              child: Row(
                children: [
                  const CircleAvatar(
                      backgroundColor: _accent,
                      foregroundColor: Colors.white,
                      child: Icon(Icons.person_rounded)),
                  const SizedBox(width: 12),
                  Expanded(
                    child: Text(_value(widget.client, 'UserEmail'),
                        key: const Key('profile_email'),
                        style: const TextStyle(
                            color: _ink, fontWeight: FontWeight.w600)),
                  ),
                ],
              ),
            ),
            const SizedBox(height: 33),
            Center(
              child: TweenAnimationBuilder<double>(
                tween: Tween(begin: 0.0, end: 1.0),
                duration: const Duration(milliseconds: 950),
                curve: Curves.elasticOut,
                builder: (context, amount, child) => Transform.scale(
                    scale: amount.clamp(0.0, 1.2).toDouble(),
                    child: Transform.rotate(
                        angle: (1 - amount) * -0.5, child: child)),
                child: Container(
                  width: 110,
                  height: 110,
                  decoration: const BoxDecoration(
                      color: Color(0xffffe6af), shape: BoxShape.circle),
                  child: const Icon(Icons.waving_hand_rounded,
                      color: Color(0xffb7791e), size: 58),
                ),
              ),
            ),
            const SizedBox(height: 18),
            Text(
              _value(widget.client, 'WelcomeMessage'),
              key: const Key('signup_success'),
              textAlign: TextAlign.center,
              style: const TextStyle(
                  fontSize: 36,
                  fontWeight: FontWeight.w800,
                  color: _ink,
                  letterSpacing: -1.2),
            ),
            const SizedBox(height: 8),
            const Text('You successfully signed up.',
                textAlign: TextAlign.center,
                style: TextStyle(color: Color(0xff62746e), fontSize: 15)),
            const SizedBox(height: 30),
            OutlinedButton.icon(
              key: const Key('signout_button'),
              onPressed: _signOut,
              icon: const Icon(Icons.logout_rounded),
              label: Text(_value(widget.client, 'SignOut')),
              style: OutlinedButton.styleFrom(
                minimumSize: const Size.fromHeight(50),
                foregroundColor: _accent,
                shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(14)),
              ),
            ),
            if (_error != null)
              Padding(
                padding: const EdgeInsets.only(top: 12),
                child: Text(_error!,
                    style:
                        TextStyle(color: Theme.of(context).colorScheme.error)),
              ),
          ],
        ),
      );
}
