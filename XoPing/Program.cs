using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace XoPing;

/// <summary>
/// XoPing — TCP-based ping for environments where ICMP is blocked.
/// Probes a set of common ports in parallel using the system DNS resolver.
/// </summary>
internal static class XoPing
{
    private static readonly List<(int Port, string Label)> Probes = new()
    {
        // Web
        (80,   "HTTP"),
        (443,  "HTTPS"),
        (8080, "HTTP-alt"),
        (8443, "HTTPS-alt"),
        // Active Directory core
        (53,   "DNS"),
        (88,   "Kerberos"),
        (135,  "RPC"),
        (389,  "LDAP"),
        (636,  "LDAPS"),
        (3268, "GC-LDAP"),
        // Windows management
        (445,  "SMB"),
        (3389, "RDP"),
        (5985, "WinRM-HTTP"),
        (5986, "WinRM-HTTPS"),
        // Services
        (21,   "FTP"),
        (25,   "SMTP"),
        (1433, "MSSQL"),
    };

    private const int TimeoutMs = 3000;

    // ── Entry point ───────────────────────────────────────────────────────────

    internal static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage();
            return 0;
        }

        string host = args[0];

        Console.WriteLine($"XoPing  : {host}");
        Console.WriteLine($"Ports   : {string.Join(", ", Probes.Select(p => p.Port))}");
        Console.WriteLine($"Timeout : {TimeoutMs / 1000}s");
        Console.WriteLine();

        // Stage 1 — DNS (synchronous, blocking — fail fast before spawning tasks)
        Console.WriteLine("Stage 1 — DNS resolution...");
        IPAddress? target = ResolveIPv4(host);

        if (target is null)
        {
            Console.WriteLine();
            Console.WriteLine("RESULT  : DOWN (DNS failure)");
            return 1;
        }

        Console.WriteLine($"  [ok] Resolved -> {target}");
        Console.WriteLine();

        // Stage 2 — TCP probes (all concurrent)
        Console.WriteLine("Stage 2 — TCP probing...");
        var sw = Stopwatch.StartNew();
        bool up = await ProbeAllAsync(target);
        sw.Stop();

        Console.WriteLine();
        string status = up ? "UP" : "DOWN";
        Console.WriteLine($"RESULT  : {status}  ({sw.ElapsedMilliseconds} ms)");
        return up ? 0 : 1;
    }

    // ── Stage 1 : DNS ─────────────────────────────────────────────────────────

    private static IPAddress? ResolveIPv4(string host)
    {
        try
        {
            IPAddress[] addresses = Dns.GetHostAddresses(host);
            IPAddress? ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

            if (ipv4 is null)
                Console.WriteLine("  [!] No IPv4 address found (IPv6-only host?)");

            return ipv4;
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"  [!] DNS resolution failed: {ex.Message}");
            return null;
        }
    }

    // ── Stage 2 : concurrent TCP probes ──────────────────────────────────────

    private static async Task<bool> ProbeAllAsync(IPAddress target)
    {
        using var cts = new CancellationTokenSource(TimeoutMs);

        var tasks = new List<Task<bool>>();
        foreach (var (port, label) in Probes)
            tasks.Add(ProbePortAsync(target, port, label, cts.Token));

        bool[] results = await Task.WhenAll(tasks);
        return results.Any(r => r);
    }

    private static async Task<bool> ProbePortAsync(IPAddress target, int port, string label, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(target, port, ct);
            Console.WriteLine($"  [+] {port,5}  {label,-10} open");
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static void PrintUsage()
    {
        Console.WriteLine("XoPing -- TCP-based host reachability check");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  xoping <hostname>");
        Console.WriteLine();
        Console.WriteLine("Examples:");
        Console.WriteLine("  xoping google.com");
        Console.WriteLine("  xoping myspector.com");
        Console.WriteLine();
        Console.WriteLine("Probes these ports in parallel:");
        foreach (var (port, label) in Probes)
            Console.WriteLine($"  {port,5}  {label}");
    }
}
