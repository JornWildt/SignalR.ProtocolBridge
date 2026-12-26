# Release test report for 0.1.0

Windows, SDK 10.0.404, net48 client executables compiled with C# 7.3.
The installed .NET Framework release registry value was 534296 (4.8.1).
No separate machine with the original 4.8 runtime was tested. ASP.NET Core
shared runtimes installed for the target versions included 8.0.34 and 10.0.16.

## Execution

- Single-worker Release build with shared compilation disabled passed with
  zero warnings and zero errors.
- The net48 unit executable passed. Coverage included byte-wise UTF-8 and
  batched records, invalid UTF-8, malformed and oversized records, handshake
  rejection, version 0 and 1 negotiation, redirect rejection, escaped tokens,
  DTOs, enums, dates, callbacks and disposal, retry boundaries, parallel
  pending calls, cancellation, failure, timeout and duplicate completions.
- `./test.ps1 -Cycles 1000 -Seconds 60` passed against both real hub servers.
  The console sample also ran against each. Checks included concurrent Start,
  100 overlapping delayed calls, Unicode DTO and large result, null and void
  completions, errors, group notification, nested RPC, callback isolation,
  cancellation, timeout, late responses, forced transport loss with a pending
  call, new negotiated IDs, preserved handlers and 60 seconds of idle keepalive.
  Bearer provider, header, query and cookie checks passed in both connection
  modes. Missing credentials were rejected.
- Additional loopback WebSocket fixtures exercised handshake and server
  timeouts, combined handshake and close records, both reconnect flags and
  stopping during backoff. A stalled token provider and stopping during
  connection startup were also exercised.
- Package installation and dependency checks passed. See DEPENDENCIES.md.

## Resource observations

The direct-mode test reused one connection per server for a warm-up and 1,000
start/stop cycles. Each sample followed forced collection and a check for
sessions retained through weak references. The final sample included a
six-second cooldown. All sampled session retention counts were zero.

| Server | Handles start → end | Threads start → end | Managed bytes at 0 / 250 / 500 / 750 / 1,000 |
| --- | --- | --- | --- |
| ASP.NET Core 8 | 507 → 507 | 27 → 26 | 2,218,216 / 3,057,208 / 3,617,232 / 2,593,536 / 3,951,504 |
| ASP.NET Core 10 | 493 → 491 | 24 → 23 | 2,216,016 / 3,041,640 / 3,601,720 / 2,575,936 / 3,933,976 |

The managed heap fell between cycles 500 and 750, then ended about 1.7 MB
above baseline in each process. The source of that increase was not isolated.
These samples cannot rule out leaks or orphaned tasks. Longer profiling under
representative application load remains advisable.

## Remaining validation

The actual application and approved Newtonsoft.Json version were unavailable.
Windows integrated authentication, corporate proxies, production TLS endpoints,
UI hosts and multi-hour endurance were outside this local run. Version 0
negotiation used a unit fixture. The framework serializer can accept some
nonstandard JSON syntax. Validate real DTOs and deployment conditions before
production use.
