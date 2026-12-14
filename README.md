# Support

A single PowerShell module containing `Expand-Directory` and asynchronous recursive CIM namespace discovery.

## Build and import

The project writes the module assembly and backend runtime dependencies directly to the shallow `bin` folder:

```powershell
dotnet build .\Support.csproj
Import-Module .\Support.psd1
```

## Get-CimNamespace

`Get-CimNamespace` recursively visits accessible namespaces with bounded concurrency. `-Backend` selects the implementation explicitly; it never changes backends automatically:

| Backend | Platform | Default object output |
|---|---|---|
| `CimSession` (default, WSMan) | Supported PowerShell hosts | `Microsoft.Management.Infrastructure.CimInstance` |
| `DCom` (CimSession over DCOM) | Windows only | `Microsoft.Management.Infrastructure.CimInstance` |
| `SystemManagement` | Windows only | `System.Management.ManagementObject` |

All backends enumerate `__NAMESPACE` asynchronously, and the same `-ThrottleLimit` (default 2, range 1–16) bounds active namespace queries. `DCom` uses `DComSessionOptions` with the current caller's identity and security defaults. Selecting either Windows-only backend off Windows reports a platform error; it does not fall back to another transport.

The `CimSession` and `DCom` backends preserve raw `CimInstance` output. `SystemManagement` preserves its native `ManagementObject` output. All add `Namespace` and `ClassName` pipeline properties, so their outputs can be piped to `Get-CimClass`. `-AsString` emits only fully qualified namespace strings for any backend.

```powershell
Get-CimNamespace -Namespace root
Get-CimNamespace -Namespace root -Backend DCom
Get-CimNamespace -Namespace root -Backend SystemManagement
Get-CimNamespace -Namespace root -Backend SystemManagement -AsString
Get-CimNamespace -Namespace root -ThrottleLimit 4
```

The default `CimInstance` output and the selected Windows `ManagementObject` output each expose `Namespace` (fully qualified path) and `ClassName` (`*`) for direct pipeline binding:

```powershell
Get-CimNamespace -Namespace root | Get-CimClass
Get-CimNamespace -Namespace root -Backend DCom | Get-CimClass
Get-CimNamespace -Namespace root -Backend SystemManagement | Get-CimClass
```

The command uses the current caller's permissions and does not attempt elevation or ACL bypass. Inaccessible namespaces are skipped with a `-Verbose` notice; other management errors remain non-terminating errors. Since there is no separate low-cost permission API, the namespace query itself is the access check. A permission change between discovery and the query can still race; the denial is handled without recursing into that namespace.

### Instrumentation and comparison

With `-Verbose`, each namespace query reports its backend, result status, number of instances received, namespaces emitted, and elapsed milliseconds. A final record reports total namespaces scanned/emitted, access-denied skips, failures, and total elapsed milliseconds. These diagnostics do not enter the success pipeline.

On Windows, run the included comparison against the same namespace tree and throttle setting:

```powershell
.\tests\Benchmark-CimNamespace.ps1 -Namespace root/cimv2 -ThrottleLimit 2 -WarmUpIterations 1 -Repetitions 3 -Verbose
```

The script uses the same starting namespace, throttle, string output semantics, and warm-up count for each backend. It warms each once, then performs three measured rounds while rotating backend order. Each row reports first-output and total elapsed time, namespace count, access-denied skips, query/setup failures, and whether successful scans returned the same set. DCOM setup errors are retained in `ErrorSummary` instead of being mistaken for an empty successful scan.

Repeated results from one non-elevated run on this host (`root/cimv2`, throttle 2; 1 warm-up and 3 measured runs per backend):

| Backend | First output median (range) | Total median (range) | Namespaces | Denied skips | Errors / setup failures |
|---|---:|---:|---:|---:|---:|
| `CimSession` (WSMan) | 16 ms (14–17) | 15,065 ms (15,058–15,075) | 14 | 3 | 0 / 0 |
| `DCom` | 8 ms (6–10) | 10,054 ms (10,045–10,059) | 14 | 3 | 0 / 0 |
| `SystemManagement` | 7 ms (6–7) | 15,096 ms (15,089–15,098) | 14 | 3 | 0 / 0 |

All measured scans returned the same namespace set. DCOM was consistently about five seconds faster than WSMan for this run; this is a local observation, not a general performance guarantee. Results depend on the host, provider, DCOM configuration, permissions, and denied-namespace response times.

The full `root` tree was also measured with DCOM at higher concurrency (one warm-up, then three measured runs per setting):

| Throttle limit | First output median (range) | Total median (range) | Namespaces | Denied skips | Errors / setup failures |
|---:|---:|---:|---:|---:|---:|
| 4 | Not recorded | 20,156 ms (20,119–20,184) | 114 | 13 | 0 / 0 |
| 8 | 18 ms (14–18) | 10,143 ms (10,113–10,164) | 114 | 13 | 0 / 0 |
| 16 | 18 ms (17–19) | 5,113 ms (5,095–5,641) | 114 | 13 | 0 / 0 |

Every successful run returned the same namespace set. The 16-query bound is the best measured setting here; a default of 2 remains in place because performance varies significantly by backend and host, and higher concurrency increases simultaneous provider requests. The fastest full-tree run still took just over 5 seconds, so the 3-second target was not met. The scan checked and skipped all 13 inaccessible namespaces without access-denied error records; avoiding those live permission checks would weaken the requested completeness/access semantics. CPU and peak memory were not measured, and these timings are specific to this host.
