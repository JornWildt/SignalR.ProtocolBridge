# Developer guide

## Build and verify on Windows

Use the .NET 10 SDK, ASP.NET Core 8 and 10 runtimes, the .NET Framework 4.8
targeting pack and Windows PowerShell. From the repository root run

```powershell
dotnet build SignalR.ProtocolBridge.sln -c Release -m:1 -p:UseSharedCompilation=false
.\tests\test.ps1 -Seconds 60 -Cycles 1000
dotnet pack src/SignalR.ProtocolBridge -c Release --no-build -o artifacts
.\tests\audit.ps1
```

Release builds generate the NuGet package and symbols under
`src/SignalR.ProtocolBridge/bin/Release`. The pack command writes a copy
to `artifacts` for the audit. Before publishing, verify that the project
version, release notes and [changelog](CHANGELOG.md) agree. The package
includes the [root README](../README.md).

The test programs are executable assertion suites. The script starts and stops
both servers on loopback in turn. Use `-Port` to select a free port. The audit
uses the local NuGet cache for classic client 2.4.3 and its Newtonsoft.Json
6.0.4 dependency. Those packages are used only by the isolated audit fixture.
For manual testing start the server with
`dotnet run --project tests/TestHub.Server -f net10.0 -- --urls http://127.0.0.1:5088`
and run `samples/Net48.ConsoleClient/bin/Release/net48/Net48.ConsoleClient.exe`.
The fixture endpoints and credentials are only for local testing.

## Related documentation

- [Migration from classic SignalR](MIGRATION.md)
- [Dependency audit](DEPENDENCIES.md)
- [Test report](TEST-REPORT.md)
- [Initial project instructions](INSTRUCTIONS.md)

## Protocol references

Protocol references include Microsoft's [hub specification](https://github.com/dotnet/aspnetcore/blob/main/src/SignalR/docs/specs/HubProtocol.md),
[transport specification](https://github.com/dotnet/aspnetcore/blob/main/src/SignalR/docs/specs/TransportProtocols.md),
[client implementation](https://github.com/dotnet/aspnetcore/blob/main/src/SignalR/clients/csharp/Client.Core/src/HubConnection.cs)
and [ClientWebSocket API](https://learn.microsoft.com/en-us/dotnet/api/system.net.websockets.clientwebsocket).
