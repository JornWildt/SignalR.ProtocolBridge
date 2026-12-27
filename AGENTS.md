# SignalR.ProtocolBridge

Read the [initial project instructions](Docs/INSTRUCTIONS.md) for historical
context and the [developer guide](Docs/DEVELOPMENT.md) for current workflows. Check `git status --short`
and preserve unrelated work.

## Implementation

- Keep the distributed library compatible with net48 and C# 7.3. Use
  ClientWebSocket and HttpClient for transport and negotiation.
- Check the consuming application's approved Newtonsoft.Json version before
  selecting a serializer. If unavailable, investigate framework-native JSON.
  Get explicit approval for any new runtime package. Keep server, test and
  build dependencies isolated from the library.
- Follow Microsoft's hub and transport specifications. Each connection targets
  one hub endpoint. Keep proxy subscriptions across reconnects and never
  replay failed invocations.
- Serialize sends, keep one receive loop per connection and run callbacks
  outside locks. Keep credentials, connection tokens and payloads out of logs.

## Verification

Work incrementally and run relevant tests after each change. Record the
commands, results and any checks that could not run. From Windows PowerShell
at the repository root, use the .NET 10 SDK and the net48 targeting pack.

```powershell
dotnet build SignalR.ProtocolBridge.sln -c Release -m:1 -p:UseSharedCompilation=false
.\tests\SignalR.ProtocolBridge.Tests\bin\Release\net48\SignalR.ProtocolBridge.Tests.exe
.\tests\test.ps1 -Cycles 1000 -Seconds 60
dotnet pack src/SignalR.ProtocolBridge -c Release --no-build -o artifacts
.\tests\audit.ps1
```

The test script runs the unit executable and launches both loopback servers.
See [the developer guide](Docs/DEVELOPMENT.md) for runtime and audit prerequisites.

Before claiming production readiness, complete sections 15 and 16 of
Docs/INSTRUCTIONS.md, including Windows net48 interoperability with both ASP.NET
Core 8 and 10, concurrency and lifecycle testing, and dependency verification
in a clean consumer. Report remaining limitations explicitly.
