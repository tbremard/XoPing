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

    private const int TimeoutMs    = 3000;
    private const int MaxParallel  = 100;  // max concurrent hosts in range scan

    // ── Entry point ───────────────────────────────────────────────────────────

    internal static async Task<int> Main(string[] args)
    {
        var opts = ParseArgs(args);
        if (opts is null)
        {
            PrintUsage();
            return 0;
        }

        bool   verbose = opts.Value.Verbose;
        string target  = opts.Value.Target;

        if (IsRange(target))
            return await RunRange(target, verbose);
        else
            return await RunSingle(target, verbose);
    }

    // ── Single host ───────────────────────────────────────────────────────────

    private static async Task<int> RunSingle(string host, bool verbose)
    {
        if (verbose)
        {
            Console.WriteLine($"XoPing  : {host}");
            Console.WriteLine($"Ports   : {string.Join(", ", Probes.Select(p => p.Port))}");
            Console.WriteLine($"Timeout : {TimeoutMs / 1000}s");
            Console.WriteLine();
            Console.WriteLine("Stage 1 — DNS resolution...");
        }

        IPAddress? ip = ResolveIPv4(host, verbose);

        if (ip is null)
        {
            PrintStatus(host, null, false, 0, verbose);
            return 1;
        }

        if (verbose)
        {
            Console.WriteLine($"  [ok] Resolved -> {ip}");
            Console.WriteLine();
            Console.WriteLine("Stage 2 — TCP probing...");
        }
        else
        {
            Console.WriteLine($"{host} -> {ip}");
        }

        var sw = Stopwatch.StartNew();
        bool up = await ProbeAllAsync(ip, verbose);
        sw.Stop();

        if (verbose)
            Console.WriteLine();

        PrintStatus(host, ip, up, sw.ElapsedMilliseconds, verbose);
        return up ? 0 : 1;
    }

    // ── Range scan ────────────────────────────────────────────────────────────

    private static async Task<int> RunRange(string range, bool verbose)
    {
        List<IPAddress> addresses = ExpandRange(range).ToList();

        if (verbose)
        {
            Console.WriteLine($"XoPing  : {range}  ({addresses.Count} hosts)");
            Console.WriteLine($"Ports   : {string.Join(", ", Probes.Select(p => p.Port))}");
            Console.WriteLine($"Timeout : {TimeoutMs / 1000}s");
            Console.WriteLine();
        }

        int upCount   = 0;
        int doneCount = 0;
        var sem       = new SemaphoreSlim(MaxParallel);
        var lockObj   = new object();
        var sw        = Stopwatch.StartNew();

        var tasks = new List<Task>();
        foreach (IPAddress ip in addresses)
        {
            await sem.WaitAsync();
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    bool up = await ProbeAllAsync(ip, verbose: false);
                    lock (lockObj)
                    {
                        if (up) upCount++;
                        doneCount++;
                    }
                    if (up) PrintRangeResult(ip);
                }
                finally
                {
                    sem.Release();
                }
            }));
        }

        await Task.WhenAll(tasks);
        sw.Stop();

        Console.WriteLine();
        Console.WriteLine($"Scanned {addresses.Count} hosts: {upCount} up, {addresses.Count - upCount} down  ({sw.Elapsed:hh\\:mm\\:ss\\.fff})");
        return upCount > 0 ? 0 : 1;
    }

    private static void PrintRangeResult(IPAddress ip)
    {
        lock (typeof(Console))
        {
            Console.Write($"{ip,-16}  ");
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("UP");
            Console.ResetColor();
            Console.WriteLine();
        }
    }

    // ── Range expansion ───────────────────────────────────────────────────────

    private static bool IsRange(string s) => s.Contains('/') || s.Contains('*');

    private static IEnumerable<IPAddress> ExpandRange(string range)
    {
        if (range.Contains('/'))  return ExpandCidr(range);
        if (range.Contains('*'))  return ExpandWildcard(range);
        return Enumerable.Empty<IPAddress>();
    }

    private static IEnumerable<IPAddress> ExpandCidr(string cidr)
    {
        string[] parts  = cidr.Split('/');
        uint     base32 = IpToUint(IPAddress.Parse(parts[0]));
        int      prefix = int.Parse(parts[1]);
        uint     mask   = prefix == 0 ? 0u : ~0u << (32 - prefix);
        uint     net    = base32 & mask;
        uint     count  = 1u << (32 - prefix);

        // skip network address (i=0) and broadcast (i=count-1)
        for (uint i = 1; i < count - 1; i++)
            yield return UintToIp(net + i);
    }

    private static IEnumerable<IPAddress> ExpandWildcard(string pattern)
    {
        // supports trailing .* — e.g. 192.168.1.*
        string prefix = pattern[..^1]; // remove '*'
        for (int i = 1; i <= 254; i++)
            yield return IPAddress.Parse(prefix + i);
    }

    private static uint IpToUint(IPAddress ip)
    {
        byte[] b = ip.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static IPAddress UintToIp(uint addr) =>
        new(new byte[] { (byte)(addr >> 24), (byte)(addr >> 16), (byte)(addr >> 8), (byte)addr });

    // ── Arg parsing ───────────────────────────────────────────────────────────

    private static (string Target, bool Verbose)? ParseArgs(string[] args)
    {
        string? target  = null;
        bool    verbose = false;

        foreach (string arg in args)
        {
            if (arg is "-v" or "--verbose")
                verbose = true;
            else if (arg is "-h" or "--help")
                return null;
            else if (!arg.StartsWith('-'))
                target = arg;
        }

        return target is null ? null : (target, verbose);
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

    // ── DNS ───────────────────────────────────────────────────────────────────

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

    // ── TCP probes ────────────────────────────────────────────────────────────

    private static async Task<bool> ProbeAllAsync(IPAddress target, bool verbose)
    {
        using var cts = new CancellationTokenSource(TimeoutMs);

        var tasks = new List<Task<bool>>();
        foreach (var (port, label) in Probes)
            tasks.Add(ProbePortAsync(target, port, label, verbose, cts.Token));

        if (verbose)
        {
            bool[] results = await Task.WhenAll(tasks);
            return results.Any(r => r);
        }
        else
        {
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
        Console.WriteLine("XoPing -- by Thierry Bremard - t.bremard@gmail.com");
        Console.WriteLine("TCP-based host reachability check");
        Console.WriteLine("(For networks \"secured\" by people who block ICMP and think");
        Console.WriteLine(" that makes them invisible -- spoiler: it doesn't.)");
        Console.WriteLine();
        Console.WriteLine("Usage:  xoping [options] <target>");
        Console.WriteLine();
        Console.WriteLine("Target:");
        Console.WriteLine("  hostname          single host    e.g.  myspector.com");
        Console.WriteLine("  x.x.x.x/prefix   CIDR range     e.g.  192.168.1.0/24");
        Console.WriteLine("  x.x.x.*          wildcard       e.g.  192.168.1.*");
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
