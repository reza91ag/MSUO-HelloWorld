"""Linux NativeAOT integration test; uses a harmless fake cloudflared executable.

No Cloudflare network requests or real credentials. Requires Python 3 and gcc.
Run in an isolated machine/container without real Cloudflared processes.
"""
import ctypes as C
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
lib = C.CDLL(str(ROOT / "bin/linux-x64/msuo_client.so"))
P, S, I = C.c_void_p, C.c_char_p, C.c_int32

def bind(symbol, params, result=I):
    fn = getattr(lib, symbol)
    fn.argtypes = params
    fn.restype = result
    return fn

create = bind("msuo_create", [S, C.POINTER(P)])
destroy = bind("msuo_destroy", [P])
save = bind("msuo_save_token", [P, S])
get = bind("msuo_get_token", [P, C.POINTER(P)])
load_config = bind("msuo_load_config", [P, S, C.POINTER(I)])
boot = bind("msuo_boot_cloudflare_tunnel", [P, C.POINTER(I)])
last = bind("msuo_last_error", [], P)
free = bind("msuo_free_string", [P], None)

def read_owned(ptr):
    assert ptr
    try:
        return C.string_at(ptr).decode()
    finally:
        free(ptr)

def check(status):
    if status:
        raise RuntimeError(read_owned(last()))

def client():
    h = P()
    check(create(b"http://127.0.0.1:5001/Ingress", C.byref(h)))
    return h

def auth(h):
    value = P()
    check(get(h, C.byref(value)))
    return read_owned(value.value)

def load(h, path):
    status = I(-99)
    check(load_config(h, os.fsencode(path), C.byref(status)))
    return status.value

def retry(h):
    status = I(-99)
    check(boot(h, C.byref(status)))
    return status.value

def fail(h, path, expected):
    status = I(-99)
    assert load_config(h, os.fsencode(path), C.byref(status)) == -1
    assert status.value == -1
    reason = read_owned(last())
    assert expected in reason, reason
    assert "fixture-secret" not in reason
    return reason

if len(sys.argv) > 1 and sys.argv[1] == "--worker":
    h = client()
    try:
        while time.time() < float(sys.argv[3]):
            time.sleep(.005)
        print(load(h, sys.argv[2]), flush=True)
    finally:
        check(destroy(h))
    sys.exit(0)

assert sys.platform.startswith("linux")

# Test must not accidentally interact with a real installation.
for proc in Path("/proc").iterdir():
    if proc.name.isdigit():
        try:
            if (proc / "comm").read_text().strip() == "cloudflared":
                raise RuntimeError("Run this test in an isolated environment without existing Cloudflared processes.")
        except (FileNotFoundError, ProcessLookupError, PermissionError):
            pass

with tempfile.TemporaryDirectory(prefix="msuo-edge-test-") as tmp:
    temp = Path(tmp)
    exe = temp / "cloudflared"
    source = temp / "fake.c"
    source.write_text(r'''
#include <unistd.h>
#include <stdlib.h>
#include <signal.h>
#include <string.h>
int main(int argc, char **argv) {
    close(0); close(1); close(2);
    for (int i = 1; i < argc; ++i) if (!strcmp(argv[i], "fixture-secret-exit")) return 5;
    for (;;) pause();
}
''')
    subprocess.run(["gcc", str(source), "-o", str(exe)], check=True)
    os.environ["PATH"] = str(temp) + os.pathsep + os.environ["PATH"]

    def write_config(name, enabled=True, token="fixture-secret-A", bom=False):
        path = temp / name
        path.write_text(json.dumps({"App": {
            "Name": "Test", "Package": "", "Version": "1.0.0", "LicenseKey": "", "Port": 5001,
            "Network-to-Edge": {"Provider": {"Cloudflare": {"Token": token}}, "Enabled": enabled}
        }}), encoding="utf-8-sig" if bom else "utf-8")
        return path

    def processes():
        result = {}
        for proc in Path("/proc").iterdir():
            if not proc.name.isdigit():
                continue
            try:
                if os.readlink(proc / "exe") == str(exe):
                    result[int(proc.name)] = (proc / "cmdline").read_bytes().split(b"\0")
            except (OSError, PermissionError):
                pass
        return result

    external = []
    def launch(*args, env=None):
        proc = subprocess.Popen([str(exe), *args], env=env)
        external.append(proc)
        time.sleep(.05)  # allow the mock executable to settle after exec
        return proc

    def wait_count(n):
        for _ in range(100):
            found = processes()
            if len(found) == n:
                return found
            time.sleep(.025)
        raise AssertionError(f"Expected {n} live mock processes, saw {len(processes())}")

    def token_count(token):
        return sum(token.encode() in args or ("--token=" + token).encode() in args
                   for args in processes().values())

    a, b = client(), client()
    try:
        disabled = write_config("Config disabled.json", False, "")
        assert auth(a) == auth(b) == ""
        check(save(a, b"auth-fixture-private"))
        assert auth(a) == "auth-fixture-private" and auth(b) == ""
        assert retry(a) == 0
        assert load(a, disabled) == 0 and not processes()
        missing = temp / "minimal.json"
        missing.write_text('{"App":{"Name":"Test"}}')
        assert load(a, missing) == 0
        assert retry(a) == 0
        fail(a, temp / "missing.json", "configuration")
        bad = temp / "bad.json"
        bad.write_text("{bad fixture-secret")
        fail(a, bad, "configuration")
        fail(a, write_config("no-token.json", True, ""), "requires")
        fail(a, write_config("bad-enabled.json", "true"), "boolean")
        assert retry(a) == 0
        print("PASS config disabled/default/malformed/BOM and separate auth storage")

        path_a = write_config("Tünnel Config.json", bom=True)
        old_cwd = os.getcwd()
        try:
            os.chdir(temp)
            assert load(a, path_a.name) == 2
        finally:
            os.chdir(old_cwd)
        assert token_count("fixture-secret-A") == 1
        assert retry(a) == 1
        assert load(b, path_a) == 1
        wait_count(1)
        assert auth(a) == "auth-fixture-private" and auth(b) == ""
        print("PASS startup, same-handle retry, second-handle reuse, auth separation")

        path_b = write_config("B.json", token="fixture-secret-A-longer")
        assert load(b, path_b) == 2
        existing = wait_count(2)
        assert token_count("fixture-secret-A") == 1
        assert token_count("fixture-secret-A-longer") == 1
        check(save(a, b""))
        assert auth(a) == ""
        print("PASS exact token equality, different tokens, auth clear")

        external_c = launch("tunnel", "run", "--token=fixture-secret-C")
        wait_count(3)
        path_c = write_config("C.json", token="fixture-secret-C")
        assert load(a, path_c) == 1
        assert external_c.poll() is None
        print("PASS pre-existing externally started process with --token= form")

        env = os.environ.copy()
        env["TUNNEL_TOKEN"] = "fixture-secret-D"
        external_d = launch("tunnel", "run", env=env)
        wait_count(4)
        assert load(a, write_config("D.json", token="fixture-secret-D")) == 1
        external_d.terminate(); external_d.wait()
        wait_count(3)
        token_file = temp / "token-file"
        token_file.write_text("fixture-secret-F\n")
        external_file = launch("tunnel", "run", "--token-file", str(token_file))
        wait_count(4)
        assert load(a, write_config("F.json", token="fixture-secret-F")) == 1
        fail(a, write_config("G.json", token="fixture-secret-G"), "Cannot establish")
        external_file.terminate(); external_file.wait()
        wait_count(3)
        print("PASS environment token, matching token-file, ambiguous token-file fails closed")

        assert load(a, path_c) == 1
        unknown = launch("tunnel", "run")
        wait_count(4)
        fail(a, write_config("unknown.json", token="fixture-secret-E"), "Cannot establish")
        assert retry(a) == 1
        assert unknown.poll() is None
        unknown.terminate(); unknown.wait()
        wait_count(3)
        assert set(existing).issubset(processes())  # different-token tunnels were never killed
        print("PASS unknown existing service fails closed; last good config retained")

        path_race = write_config("race.json", token="fixture-secret-race")
        when = time.time() + 1
        workers = [subprocess.Popen([sys.executable, __file__, "--worker", str(path_race), str(when)],
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
                   for _ in range(4)]
        results = []
        for worker in workers:
            stdout, stderr = worker.communicate(timeout=20)
            assert worker.returncode == 0, stderr
            results.append(int(stdout.strip()))
        assert sorted(results) == [1, 1, 1, 2], results
        assert token_count("fixture-secret-race") == 1
        wait_count(4)
        print("PASS concurrent independent processes: exactly one launch")

        # New process exits immediately: failure is not reported as success.
        fail(a, write_config("exit.json", token="fixture-secret-exit"), "exited during startup")
        wait_count(4)
        # Disabling config and destroying a client must not terminate shared processes.
        assert load(a, disabled) == 0
        assert retry(a) == 0
        wait_count(4)
        print("PASS startup failure and disabled reload preserve existing tunnels")

    except AssertionError:
        # Keep test failures visible; cleanup below always runs.
        raise
    finally:
        check(destroy(a))
        check(destroy(b))
        for proc in external:
            if proc.poll() is None:
                proc.terminate()
            proc.wait(timeout=5)
        for pid in processes():
            try:
                os.kill(pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
        wait_count(0)
