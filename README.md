# XoPing
**by Thierry Bremard — t.bremard@gmail.com**

> *TCP-based ping for environments where ICMP has been "secured" away.*

---

## What is it?

XoPing is a command-line tool that mimics `ping` by probing a set of common TCP ports **in parallel**, using the system DNS resolver. It tells you whether a host (or a range of hosts) is reachable — without ever sending a single ICMP packet.

Works on any Windows machine. No dependencies. No install. Just drop the `.exe` and run.

---

## Why does it exist?

Because some network administrators block ICMP — specifically ICMP Echo (ping) — believing this makes their infrastructure harder to scan or discover.

It does not.

### The Security Theater of Blocking ICMP

Here is the reasoning, as it usually goes inside a meeting room:

> *"If we block ping, attackers cannot know our hosts exist."*

This sounds clever. It is not. Here is why:

- **Any open TCP port reveals the host.** A SYN packet to port 80, 443, 445, or 3389 that gets a SYN-ACK back is exactly as revealing as an ICMP echo reply. The host is visible. Always was.
- **Nmap has done this since 1997.** The `-Pn` flag (skip ping, go straight to port scan) is literally the first thing anyone does when ICMP is blocked. The "security" measure is bypassed in one flag.
- **Tools like XoPing take 20 minutes to write.** If a junior developer can build a full subnet scanner in an afternoon using nothing but `TcpClient`, the threat model of "they won't think of TCP" deserves scrutiny.
- **Active Directory environments are self-defeating.** Kerberos (88), LDAP (389), SMB (445), RDP (3389) — these ports *must* be open for the environment to function. Blocking ICMP while leaving the entire AD port surface exposed is the network equivalent of locking the front door and leaving the garage wide open.

### The Bandwidth Argument — Where They Really Lose the Plot

The final act of the ICMP-blocking saga is the bandwidth justification:

> *"We also block ping to reduce unnecessary traffic on the network."*

Let us do the math.

An ICMP Echo request is **64 bytes**. An ICMP Echo reply is **64 bytes**. A full round-trip: **128 bytes**.

Compare that to what XoPing (or any TCP scanner) sends instead, per host, per probe:

| Step | Packets | Bytes (approx.) |
|------|---------|-----------------|
| TCP SYN | 1 | ~60 bytes |
| TCP RST or SYN-ACK + ACK + RST | 2–3 | ~120–180 bytes |
| **Per port probed** | **3–4** | **~180–240 bytes** |
| **×17 ports (XoPing default)** | **51–68** | **~3,000–4,000 bytes** |

So by blocking a **128-byte** ICMP round-trip, they forced every reachability check to consume **30× more bandwidth** via TCP probes. Per host. Multiplied across every monitoring tool, every script, every health check, every developer who just wants to know if the server is up.

**They did not save bandwidth. They multiplied it.**

And they still got scanned.

---

## Usage

```
xoping [options] <target>
```

### Target formats

| Format | Example | Description |
|--------|---------|-------------|
| Hostname | `myspector.com` | Single host via DNS |
| IP address | `192.168.1.10` | Single host direct |
| CIDR | `192.168.1.0/24` | Full subnet (skips network + broadcast) |
| Wildcard | `192.168.1.*` | Expands to `.1–.254` |

### Options

| Flag | Description |
|------|-------------|
| `-v`, `--verbose` | Show DNS resolution and per-port results |
| `-h`, `--help` | Show help |

### Examples

```
xoping myspector.com
xoping 192.168.0.0/24
xoping 10.0.0.*
xoping -v google.com
```

### Default output (quiet mode)

```
myspector.com -> 185.218.125.142
Status: UP
```

### Verbose output

```
XoPing  : myspector.com
Ports   : 80, 443, 8080, ...
Timeout : 3s

Stage 1 — DNS resolution...
  [ok] Resolved -> 185.218.125.142

Stage 2 — TCP probing...
  [+]    443  HTTPS        open
  [+]     25  SMTP         open

myspector.com -> 185.218.125.142
Status: UP  (3012 ms)
```

### Range scan output

```
192.168.0.1       UP
192.168.0.21      UP
192.168.0.118     UP

Scanned 254 hosts: 3 up, 251 down  (00:00:09.042)
```

Only UP hosts are printed. DOWN hosts are silent.

---

## Probed ports

| Port | Service | Why it matters |
|------|---------|----------------|
| 80 | HTTP | Web, intranet |
| 443 | HTTPS | Secure web |
| 8080 | HTTP-alt | Proxies, dev servers |
| 8443 | HTTPS-alt | Management consoles |
| 53 | DNS | AD-critical |
| 88 | Kerberos | AD authentication |
| 135 | RPC | DCOM, WMI, AD replication |
| 389 | LDAP | AD queries |
| 636 | LDAPS | LDAP over TLS |
| 3268 | GC-LDAP | AD Global Catalog |
| 445 | SMB | File shares, AD replication |
| 3389 | RDP | Remote Desktop |
| 5985 | WinRM-HTTP | PowerShell remoting |
| 5986 | WinRM-HTTPS | PowerShell remoting (secure) |
| 21 | FTP | File transfer |
| 25 | SMTP | Mail relay |
| 1433 | MSSQL | SQL Server |

---

## Build

Requires .NET SDK 8.x.

```
dotnet build XoPing.sln -c Release
```

### Publish self-contained executable + zip

```powershell
.\publish.ps1
```

Produces `xoping.zip` — a single self-contained `XoPing.exe`, no runtime required.

---

## License

Do whatever you want with it. If it helps you prove a point in a meeting about ICMP, all the better.
