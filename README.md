# HelloWorld — MSUO full-stack template

A minimal repeatable signup app using the real MSUO.Kernel 0.1.2 backend and the MSUOClient C ABI v1.6 frontend. Derived from the supplied SignUp project.

## Project structure

```text
HelloWorld-MSUOProject/
  HelloWorld.code-workspace
  .vscode/
  HelloWorld-MSUOBackend/
    HelloWorld.code-workspace
    .vscode/                 # preserved MSUO build/debug/cleanup tasks
    HelloWorld.csproj        # MSUO.Kernel 0.1.2
    HelloWorldApp.cs         # mounts only SignUp
    src/SignUp.cs
    config.json
    Scripts/
    setup/
  HelloWorld-Frontend/
    HelloWorld.code-workspace
    .vscode/launch.json      # Flutter desktop launcher
    Config.json
    GlobalSchema.json
    Metadata.json
    frontend/                # Flutter presentation (Windows/Linux scaffold)
    native/                  # exact MSUOClient C ABI v1.6 release
```

Open the root `HelloWorld.code-workspace` to see the whole project and both independent workspace roots. Open either child workspace for standalone engineering. VS Code's launcher selector currently switches backend/frontend manually, as planned; no extension has been implemented.

## Run on Windows x64

The supplied MSUO.Kernel package supports the Windows development/publishing workflow. Install the .NET 9 SDK, Flutter SDK, VS Code C# and Dart/Flutter extensions, and the Windows C++ desktop toolchain. The existing backend setup script installs/repairs the kernel prerequisites:

```powershell
cd HelloWorld-MSUOBackend
.\setup\Install-Prerequisites.ps1
cd ..
```

Build the native Windows DLL once (the archive contains a prebuilt Linux x64 shared library, not a Windows native DLL). The installer is only necessary if the native build prerequisites are missing:

```powershell
cd HelloWorld-Frontend\native
.\install-prerequisites.ps1
.\build-windows.ps1
cd ..\frontend
flutter pub get
```

Open the top-level workspace. Select **MSUO: Debug Build** in Run and Debug and start the backend. The existing developer build target restores MSUO.Kernel 0.1.2 and places the app DLL at the configured App/HelloWorld.dll destination. The backend uses port 5001. Select **HelloWorld: Flutter desktop** and start the frontend as a second debug session, or run `flutter run -d windows` from HelloWorld-Frontend/frontend.

The frontend uses the project Config.json and automatically loads the native library from native/bin/win-x64/msuo_client.dll (Windows) or native/bin/linux-x64/msuo_client.so (Linux). Override the configuration directory/library with `--dart-define=MSUO_CONFIG_DIR=...` and `--dart-define=MSUO_LIBRARY=...` when needed. The C ABI receives the Config.json path through `msuo_create_from_config` and reads `MSUO-Client.Endpoint` and `MSUO-Client.Port` natively. The backend retains port 5001; the frontend configuration uses fixed hosting preference 5002. The current native desktop app does not bind an HTTP listener. For an executable HTTP host, 0 requests dynamic OS port selection; report the actual listener to the C ABI. For a separately implemented web build served with npx, use an explicit fixed port matching Config.json (e.g. `npx serve -s build/web -l 5002`). No web target or additional server is implemented here.

## Demonstration

1. Email: **hello@world**. Password: **HelloWorld!**. The first page prefills both from GlobalSchema.json.
2. Select Sign up. The frontend modifies the native LiveJSON component values, resolves SignUp plus its metadata, and sends through the native client.
3. The actual C# SignUp LogicNode checks the demo credentials, creates/replaces the in-memory demo record and responds with its generated session token and email.
4. The custom response callback saves the returned token through `msuo_save_token`, checks it through `msuo_get_token`, and updates the UserEmail live-schema component. The frontend navigates only on successful response.
5. The welcome page shows the email, a short waving-hand animation, and Sign out. Sign-out clears native token storage and the live profile/password values, then navigates back. Enter the demo password again to repeat.

The only application-level mounted node is SignUp. Sign-out is a local presentation action, not an additional backend node. The fixed public credentials and in-memory demo token/record are demonstration-only, not production authentication; there is no server-side token-validation or revocation route. The kernel's existing dependencies and configuration are retained, even though the app itself does not use a database.

## Network-to-Edge

The frontend calls native `msuo_create_from_config` with the actual Config.json path on startup. The frontend configuration puts Enabled directly under App.Network-to-Edge (beside Provider), as required by the released v1.5 ABI. The supplied frontend originally placed Enabled inside Provider; that placement has been corrected only in the frontend. The backend retains the nested Provider.Enabled layout used by SDK 0.1.2. Both frontend and backend tunneling are disabled with empty tokens by default. To enable the frontend tunnel, set App.Network-to-Edge.Enabled to true and supply the Cloudflare token in App.Network-to-Edge.Provider.Cloudflare.Token. Install cloudflared separately on the host PATH. The native safeguard does the process check and optional launch; the Flutter code does not manage Cloudflared itself.

The tunnel token is distinct from the authentication token. The C ABI v1.6's safeguard serializes cooperating local clients, reuses matching existing processes/services when identifiable, allows known different tokens, and fails closed if identity cannot be verified. See native/README.md for scope and limitations. Do not commit real tunnel credentials to source control.

## Verification

See HelloWorld-Frontend/TEST-RESULTS.txt. The app DLL compiled against the exact published SDK. The backend source is byte-identical to the previous verified template. See verification notes for the v1.6 native ABI and frontend checks. The published Windows kernel host and Windows native DLL were not executed/built in this Linux verification environment.

## Structured values (v1.6)

The native client and language binding accept JSON objects and arrays as DUP values, including compact MSUOTable rows. The HelloWorld signup UI and backend are unchanged. See the frontend README for the table binding and test.
