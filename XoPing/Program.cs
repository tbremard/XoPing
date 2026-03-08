using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace XoPing;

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
        var opts = ParseArgs(args);
        if (opts is null)
        {
            PrintUsage();
            return 0;
        }

        bool verbose = opts.Value.Verbose;
        string host  = opts.Value.Host;

        if (verbose)
        {
            Console.WriteLine($"XoPing  : {host}");
            Console.WriteLine($"Ports   : {string.Join(", ", Probes.Select(p => p.Port))}");
            Console.WriteLine($"Timeout : {TimeoutMs / 1000}s");
            Console.WriteLine();
            Console.WriteLine("Stage 1 — DNS resolution...");
        }

        IPAddress? target = ResolveIPv4(host, verbose);

        if (target is null)
        {
            PrintStatus(host, null, false, 0, verbose);
            return 1;
        }

        if (verbose)
        {
            Console.WriteLine($"  [ok] Resolved -> {target}");
            Console.WriteLine();
            Console.WriteLine("Stage 2 — TCP probing...");
        }
        else
        {
            Console.WriteLine($"{host} -> {target}");
        }

        var sw = Stopwatch.StartNew();
        bool up = await ProbeAllAsync(target, verbose);
        sw.Stop();

        if (verbose)
            Console.WriteLine();

        PrintStatus(host, target, up, sw.ElapsedMilliseconds, verbose);
        return up ? 0 : 1;
    }

    // ── Arg parsing ───────────────────────────────────────────────────────────

    private static (string Host, bool Verbose)? ParseArgs(string[] args)
    {
        string? host    = null;
        bool    verbose = false;

        foreach (string arg in args)
        {
            if (arg is "-v" or "--verbose")
                verbose = true;
            else if (arg is "-h" or "--help")
                return null;
            else if (!arg.StartsWith('-'))
                host = arg;
        }

        return host is null ? null : (host, verbose);
    }

    // ── Output ────────────────────────────────────────────────────────────────

    private static void PrintStatus(string host, IPAddress? ip, bool up, long ms, bool verbose)
    {
        if (verbose || ip is null)
        {
            string ipStr = ip is null ? "DNS failure" : ip.ToString();
            Console.WriteLine($"{host} -> {ipStr}");
        }

        Console.Write("Status: ");
        Console.ForegroundColor = up ? ConsoleColor.Green : ConsoleColor.Red;
        Console.Write(up ? "UP" : "DOWN");
        Console.ResetColor();
        if (verbose)
            Console.Write($"  ({ms} ms)");
        Console.WriteLine();
    }

    // ── Stage 1 : DNS ─────────────────────────────────────────────────────────

    private static IPAddress? ResolveIPv4(string host, bool verbose)
    {
        try
        {
            IPAddress[] addresses = Dns.GetHostAddresses(host);
            IPAddress? ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

            if (ipv4 is null && verbose)
                Console.WriteLine("  [!] No IPv4 address found (IPv6-only host?)");

            return ipv4;
        }
        catch (SocketException ex)
        {
            if (verbose)
                Console.WriteLine($"  [!] DNS resolution failed: {ex.Message}");
            return null;
        }
    }

    // ── Stage 2 : concurrent TCP probes ──────────────────────────────────────

    private static async Task<bool> ProbeAllAsync(IPAddress target, bool verbose)
    {
        using var cts = new CancellationTokenSource(TimeoutMs);

        var tasks = new List<Task<bool>>();
        foreach (var (port, label) in Probes)
            tasks.Add(ProbePortAsync(target, port, label, verbose, cts.Token));

        if (verbose)
        {
            // Wait for all — show every open port
            bool[] results = await Task.WhenAll(tasks);
            return results.Any(r => r);
        }
        else
        {
            // Stop at first ACK
            while (tasks.Count > 0)
            {
                Task<bool> done = await Task.WhenAny(tasks);
                if (await done)
                {
                    cts.Cancel();
                    return true;
                }
                tasks.Remove(done);
            }
            return false;
        }
    }

    private static async Task<bool> ProbePortAsync(IPAddress target, int port, string label, bool verbose, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(target, port, ct);
            if (verbose)
                Console.WriteLine($"  [+] {port,5}  {label,-12} open");
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch                              { return false; }
    }

    // ── Help ──────────────────────────────────────────────────────────────────

    private static void PrintUsage()
    {
        Console.WriteLine("XoPing -- TCP-based host reachability check");
        Console.WriteLine();
        Console.WriteLine("Usage:  xoping [options] <hostname>");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  -v, --verbose   Show DNS resolution and per-port results");
        Console.WriteLine("  -h, --help      Show this help");
        Console.WriteLine();
        Console.WriteLine("Probes these ports in parallel:");
        foreach (var (port, label) in Probes)
            Console.WriteLine($"  {port,5}  {label}");
    }
}
