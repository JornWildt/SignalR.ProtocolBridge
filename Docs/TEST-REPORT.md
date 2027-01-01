# Release test report for 1.1.0

Windows, SDK 10.0.404, net48 client executables compiled with C# 7.3.
The installed .NET Framework release registry value was 534296 (4.8.1).
No separate machine with the original 4.8 runtime was tested. ASP.NET Core
shared runtimes installed for the target versions included 8.0.34 and 10.0.16.

## Execution

- Release build with `--no-restore`, unit tests, `tests/test.ps1 -Cycles 1000 -Seconds 60`,
  Release pack and `tests/audit.ps1` passed. On both servers the WebSocket and
  SSE recovery fixtures returned HTTP 503 three times at startup and again
  after a forced drop. With two delays and repetition enabled, the client
  recovered, rejoined from Reconnected and received a group-only message.
  Stopping during startup backoff cancelled StartAsync. A negotiation 401
  ended retries. Physical hibernation and VPN recovery were not exercised.

- Single-worker Release build with shared compilation disabled passed with
  zero warnings and zero errors.
- The net48 unit executable passed. Coverage included byte-wise UTF-8 and
  batched records, invalid UTF-8, malformed and oversized records, handshake
  rejection, version 0 and 1 negotiation, redirect rejection, escaped tokens,
  DTOs, enums, dates, callbacks and disposal, retry boundaries, parallel
  pending calls, cancellation, failure, timeout and duplicate completions.
- `./tests/test.ps1 -Cycles 1000 -Seconds 60` passed against both real hub servers.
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
- Loopback Kestrel endpoints advertised only SSE and Long Polling, matching
  the reported IIS transport list. Auto selected SSE and fell back to Long
  Polling after HTTP 503 or a stalled SSE handshake. Both HTTP transports
  passed explicit selection, credentials, query preservation, cold restart,
  concurrent invocation, large response and notification tests. Forced SSE
  stream loss and a 204 poll response triggered fresh connections that retained
  a two-Guid callback. Unit checks covered byte-fragmented SSE, line endings,
  comment lines, multiple data lines and size limits.
- Package installation and dependency checks passed. See the [dependency audit](DEPENDENCIES.md).

## Resource observations

The direct-mode WebSocket test reused one connection per server for a warm-up and 1,000
start/stop cycles. Each sample followed forced collection and a check for
sessions retained through weak references. The final sample included a
six-second cooldown. All sampled session retention counts were zero.

| Server | Handles start → end | Threads start → end | Managed bytes at 0 / 250 / 500 / 750 / 1,000 |
| --- | --- | --- | --- |
| ASP.NET Core 8 | 493 → 591 | 25 → 39 | 2,504,448 / 3,066,632 / 3,647,432 / 2,618,392 / 3,958,752 |
| ASP.NET Core 10 | 508 → 599 | 27 → 40 | 2,493,504 / 3,064,944 / 3,630,464 / 2,604,384 / 3,941,608 |

The managed heap fell between cycles 500 and 750, then ended about 1.45 MB
above baseline in each process. Thread and handle counts also increased. The cause was not isolated.
These samples cannot rule out leaks or orphaned tasks. Longer profiling under
representative application load remains advisable.

## Remaining validation

The 1,000-cycle check used WebSockets. All three transports passed 60-second idle checks. The actual IIS deployment, application and approved Newtonsoft.Json version were unavailable.
Windows integrated authentication, corporate proxies, production TLS endpoints,
UI hosts and multi-hour endurance were outside this local run. Version 0
negotiation used a unit fixture. The framework serializer can accept some
nonstandard JSON syntax. Validate real DTOs and deployment conditions before
production use.
