#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;

namespace MSUO.Client;

public enum TunnelStartupResult
{
    Disabled = 0,
    AlreadyRunning = 1,
    Started = 2,
    Deferred = 3
}

// Reads the frontend's existing App.Network-to-Edge configuration shape.
// Never serializes or exposes the tunnel token through the authentication store.
internal sealed class NetworkToEdgeConfig
{
    internal static readonly NetworkToEdgeConfig Disabled = new(false, "");
    internal bool Enabled { get; }
    internal string Token { get; }

    private NetworkToEdgeConfig(bool enabled, string token) =>
        (Enabled, Token) = (enabled, token);

    internal static NetworkToEdgeConfig Parse(JsonElement root)
    {
        var app = RequiredObject(root, "App");
        if (!app.TryGetProperty("Network-to-Edge", out var edge))
            return Disabled;
        if (edge.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("App.Network-to-Edge must be an object.");
        if (!edge.TryGetProperty("Enabled", out var enabled))
            return Disabled;
        if (enabled.ValueKind == JsonValueKind.False)
            return Disabled;
        if (enabled.ValueKind != JsonValueKind.True)
            throw new ArgumentException("App.Network-to-Edge.Enabled must be a boolean.");
        var cloudflare = RequiredObject(RequiredObject(edge, "Provider"), "Cloudflare");
        if (!cloudflare.TryGetProperty("Token", out var tokenValue)
            || tokenValue.ValueKind != JsonValueKind.String
            || !NetworkToEdge.ValidToken(tokenValue.GetString()))
            throw new ArgumentException("Enabled Cloudflare tunnel requires a nonempty token without whitespace.");
        return new NetworkToEdgeConfig(true, tokenValue.GetString()!);
    }

    private static JsonElement RequiredObject(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Missing or invalid configuration object: " + name);
        return value;
    }
}

// Adapted from MSUOTools.NetworkToEdge.BootCloudflareTunnel.
// Unlike the server's original implementation, this never kills other tunnels.
// All cooperating MSUO clients serialize inspection and launch through one OS
// lock. We also inspect external processes (including service processes).
internal static class NetworkToEdge
{
    private enum Match { Different, Same, Unknown }
    // Same name across every client and MSUO host process. A global lock also
    // serializes launches of different tokens during process enumeration.
    private const string MutexName = @"Global\MSUO.Cloudflared.Boot.v1";

    internal static bool ValidToken(string? token) =>
        !string.IsNullOrEmpty(token) && token.Length <= 65536 &&
        !token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    internal static TunnelStartupResult BootCloudflareTunnel(NetworkToEdgeConfig config)
    {
        if (!config.Enabled) return TunnelStartupResult.Disabled;
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Cloudflare tunnel inspection is supported on Windows and Linux.");
        using (StartupLock.Acquire())
        {
            bool unknown = false, same = false;
            var processes = Process.GetProcessesByName("cloudflared");
            try
            {
                foreach (var proc in processes)
                {
                    if (Exited(proc)) continue;
                    Match match = Inspect(proc, config.Token);
                    if (match == Match.Same) same = true;
                    if (match == Match.Unknown) unknown = true;
                }
            }
            finally
            {
                foreach (var proc in processes) proc.Dispose();
            }
            if (same) return TunnelStartupResult.AlreadyRunning;
            if (unknown)
                throw new InvalidOperationException("Cannot establish token uniqueness: an existing Cloudflared process or service cannot be identified safely.");

            // Keep the source loader's HTTP/2 transport for CGNAT/LTE.
            // Use an argument list rather than interpolating a shell command.
            // TLS verification is left enabled. Do not copy --no-tls-verify.
            var startInfo = new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "cloudflared.exe" : "cloudflared",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in new[] { "tunnel", "--loglevel", "info", "--protocol", "http2", "run", "--token", config.Token })
                startInfo.ArgumentList.Add(arg);
            // An inherited default token must not influence the child.
            startInfo.Environment.Remove("TUNNEL_TOKEN");
            startInfo.Environment.Remove("TUNNEL_TOKEN_FILE");

            Process? child;
            try { child = Process.Start(startInfo); }
            catch { throw new InvalidOperationException("Cloudflared launch failed. Check installation, PATH, and process permissions."); }
            if (child == null)
                throw new InvalidOperationException("Cloudflared launch failed.");
            using (child)
            {
                // Hold the startup lock until the OS has started the child. Catch
                // immediate failures without claiming an edge connection exists.
                if (child.WaitForExit(600))
                    throw new InvalidOperationException("Cloudflared exited during startup. Check its configuration and logs.");
                if (Inspect(child, config.Token) != Match.Same)
                    throw new InvalidOperationException("Cloudflared started but its token could not be verified; no further instance was started.");
            }
            return TunnelStartupResult.Started;
        }
    }

    // On Linux use an OS advisory file lock (flock), not a runtime-local named
    // synchronization object. Each invocation opens its own descriptor, so
    // threads and separate processes all coordinate. Do not unlink the lock.
    // On Windows a named global kernel mutex coordinates across sessions.
    private sealed class StartupLock : IDisposable
    {
        private int _fd = -1;
        private Mutex? _mutex;
        private const int Exclusive = 2, NonBlocking = 4;
        [DllImport("libc", SetLastError = true)]
        private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mode);
        [DllImport("libc", SetLastError = true)]
        private static extern int flock(int fd, int operation);
        [DllImport("libc")]
        private static extern int close(int fd);

        internal static StartupLock Acquire()
        {
            var result = new StartupLock();
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var mutex = new Mutex(false, MutexName);
                    bool locked;
                    try { locked = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
                    catch (AbandonedMutexException) { locked = true; }
                    catch { mutex.Dispose(); throw; }
                    if (!locked)
                    {
                        mutex.Dispose();
                        throw new InvalidOperationException("Timed out waiting for the Cloudflare startup safeguard.");
                    }
                    result._mutex = mutex;
                }
                else
                {
                    const string path = "/tmp/msuo-cloudflared-startup-v1.lock";
                    // Linux: O_CLOEXEC | O_NOFOLLOW | O_CREAT | O_RDWR.
                    const int safeFlags = 0x80000 | 0x20000;
                    result._fd = open(path, safeFlags | 0x40 | 2, 438);
                    // flock on Linux permits an exclusive lock on a read-only
                    // descriptor. This supports an existing lock owned by a
                    // different account, if its permissions allow inspection.
                    if (result._fd < 0)
                        result._fd = open(path, safeFlags, 0);
                    if (result._fd < 0)
                        throw new InvalidOperationException("Cannot access the Cloudflare startup safeguard.");
                    var watch = Stopwatch.StartNew();
                    while (flock(result._fd, Exclusive | NonBlocking) != 0)
                    {
                        int error = Marshal.GetLastPInvokeError();
                        if (error != 11 && error != 4)
                            throw new InvalidOperationException("Cannot acquire the Cloudflare startup safeguard.");
                        if (watch.Elapsed >= TimeSpan.FromSeconds(15))
                            throw new InvalidOperationException("Timed out waiting for the Cloudflare startup safeguard.");
                        Thread.Sleep(25);
                    }
                }
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        public void Dispose()
        {
            if (_mutex != null)
            {
                _mutex.ReleaseMutex();
                _mutex.Dispose();
                _mutex = null;
            }
            if (_fd >= 0)
            {
                close(_fd);
                _fd = -1;
            }
        }
    }

    private static bool Exited(Process proc)
    {
        try { return proc.HasExited; }
        catch { return false; }
    }

    // The running process's explicit --token or --token-file is authoritative.
    // On Linux inspect environment-based token configuration as a fallback.
    // Unknown modes (including inaccessible service processes, YAML-only
    // credentials, or Windows environment-only configuration) fail closed.
    private static Match Inspect(Process proc, string requested)
    {
        try
        {
            string[] args;
            string? cwd = null;
            if (OperatingSystem.IsLinux())
                args = ReadProc(proc.Id, "cmdline");
            else
                args = WindowsCommandLine.Read(proc.Id);

            if (args.Length < 2) return Exited(proc) ? Match.Different : Match.Unknown;
            var tokens = new List<string>();
            var files = new List<string>();
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--token" || arg == "--token-file")
                {
                    if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                        return Match.Unknown;
                    (arg == "--token" ? tokens : files).Add(args[i]);
                }
                else if (arg.StartsWith("--token=", StringComparison.Ordinal))
                    tokens.Add(arg.Substring("--token=".Length));
                else if (arg.StartsWith("--token-file=", StringComparison.Ordinal))
                    files.Add(arg.Substring("--token-file=".Length));
            }
            if (tokens.Count == 0 && files.Count == 0 && OperatingSystem.IsLinux())
            {
                foreach (var item in ReadProc(proc.Id, "environ"))
                {
                    if (item.StartsWith("TUNNEL_TOKEN=", StringComparison.Ordinal))
                        tokens.Add(item.Substring("TUNNEL_TOKEN=".Length));
                    if (item.StartsWith("TUNNEL_TOKEN_FILE=", StringComparison.Ordinal))
                        files.Add(item.Substring("TUNNEL_TOKEN_FILE=".Length));
                }
            }
            foreach (string file in files)
            {
                if (!Path.IsPathFullyQualified(file))
                {
                    if (!OperatingSystem.IsLinux()) return Match.Unknown;
                    cwd ??= Directory.ResolveLinkTarget($"/proc/{proc.Id}/cwd", true)?.FullName;
                    if (cwd == null) return Match.Unknown;
                }
                // Files may have changed since the external process was started.
                // A match is safe to reuse; a different current file is not proof
                // of a different in-memory token. Treat that identity as unknown.
                string full = Path.IsPathFullyQualified(file) ? file : Path.Combine(cwd!, file);
                using var stream = File.OpenRead(full);
                if (stream.Length > 65536) return Match.Unknown;
                using var reader = new StreamReader(stream);
                if (reader.ReadToEnd().Trim() == requested) return Match.Same;
                return Match.Unknown;
            }
            if (tokens.Count == 0 || tokens.Any(t => !ValidToken(t)))
                return Match.Unknown;
            if (tokens.Any(t => string.Equals(t, requested, StringComparison.Ordinal)))
                return Match.Same;
            // Conflicting token sources cannot establish which identity is active.
            return tokens.Distinct(StringComparer.Ordinal).Count() == 1
                ? Match.Different : Match.Unknown;
        }
        catch { return Exited(proc) ? Match.Different : Match.Unknown; }
    }

    private static string[] ReadProc(int pid, string file) =>
        File.ReadAllText($"/proc/{pid}/{file}").Split('\0', StringSplitOptions.RemoveEmptyEntries);

    // NativeAOT-compatible Windows process command-line inspection without
    // shell/PowerShell subprocesses, COM/WMI, or a new package dependency.
    private static class WindowsCommandLine
    {
        private const uint QueryLimitedInformation = 0x1000;
        private const int ProcessCommandLineInformation = 60;
        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString
        {
            internal ushort Length;
            internal ushort MaximumLength;
            internal nint Buffer;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint OpenProcess(uint access, int inherit, int pid);
        [DllImport("kernel32.dll")]
        private static extern int CloseHandle(nint handle);
        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(nint process, int infoClass,
            nint output, uint length, out uint returnedLength);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern nint CommandLineToArgvW(string commandLine, out int count);
        [DllImport("kernel32.dll")]
        private static extern nint LocalFree(nint memory);

        internal static string[] Read(int pid)
        {
            nint handle = OpenProcess(QueryLimitedInformation, 0, pid);
            if (handle == 0) throw new InvalidOperationException("Process inspection denied.");
            try
            {
                NtQueryInformationProcess(handle, ProcessCommandLineInformation, 0, 0, out uint size);
                if (size < Marshal.SizeOf<UnicodeString>() || size > 1_048_576)
                    throw new InvalidOperationException("Process command line unavailable.");
                nint buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    int result = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _);
                    if (result != 0) throw new InvalidOperationException("Process command line unavailable.");
                    var value = Marshal.PtrToStructure<UnicodeString>(buffer);
                    long offset = value.Buffer.ToInt64() - buffer.ToInt64();
                    if (value.Length == 0 || value.Length % 2 != 0 ||
                        offset < Marshal.SizeOf<UnicodeString>() || offset + value.Length > size)
                        throw new InvalidOperationException("Invalid process command line.");
                    var command = Marshal.PtrToStringUni(value.Buffer, value.Length / 2)!;
                    nint argv = CommandLineToArgvW(command, out int count);
                    if (argv == 0) throw new InvalidOperationException("Process command line unavailable.");
                    try
                    {
                        var args = new string[count];
                        for (int i = 0; i < count; i++)
                            args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
                        return args;
                    }
                    finally { LocalFree(argv); }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { CloseHandle(handle); }
        }
    }
}
