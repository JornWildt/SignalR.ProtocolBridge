# SignalR.ProtocolBridge

Connect a .NET Framework 4.8 application to an ASP.NET Core SignalR hub over
WebSockets, Server-Sent Events (SSE) or Long Polling. The library uses the JSON hub protocol
and framework assemblies only. Version 0.2.0 is an evaluation build. Validate it in the target application
before deployment.

## Install

Build the package as described below. Add the absolute path of the resulting
`artifacts` directory as a local NuGet source in Visual Studio, then install
`SignalR.ProtocolBridge` version `0.2.0` into a net48 project. For a direct
assembly reference, use `src/SignalR.ProtocolBridge/bin/Release/net48/SignalR.ProtocolBridge.dll`.
The server and test projects are separate from the package.

## Connect

Use the full mapped hub URL. This example matches the included loopback server.

```csharp
using SignalR.ProtocolBridge;
using System;
using System.Threading;
using System.Threading.Tasks;

public static class Example
{
    public static async Task Run(CancellationToken cancellationToken)
    {
        var options = new HubConnectionOptions
        {
            AutomaticReconnect = true,
            InvocationTimeout = TimeSpan.FromSeconds(20)
        };
        using (var connection = new HubConnection("http://127.0.0.1:5088/hub", options))
        {
            var proxy = connection.CreateHubProxy("TestHub");
            using (proxy.On<string>("Message", text => Console.WriteLine(text)))
            {
                await connection.Start();
                try
                {
                    var reply = await proxy.Invoke<string>("Echo", cancellationToken, "hello");
                    Console.WriteLine(reply);
                    await proxy.Invoke("Notify", "message");
                }
                finally { await connection.StopAsync(); }
            }
        }
    }
}
```

For authenticated endpoints use HTTPS. Configure options before construction.
The token provider runs once per connection attempt and takes precedence over
a static `AccessToken`. It should return promptly and honor cancellation.

```csharp
var options = new HubConnectionOptions
{
    BaseAddress = new Uri("https://server.example.com/app/"),
    AccessTokenProvider = ct => GetAccessTokenAsync(ct),
    SkipNegotiation = false,
    ReconnectDelays = new[] { TimeSpan.Zero, TimeSpan.FromSeconds(5) }
};
options.Headers["X-Client"] = "desktop";
var connection = new HubConnection("notificationHub?tenant=example", options);
```

Provide your own `GetAccessTokenAsync`. The client shares `Cookies` between
negotiation and transport requests. `Credentials` and `Proxy` use the framework transport
APIs. HTTP negotiation redirects and service redirect responses are rejected.
Keep secrets out of URLs. The optional `IBridgeLogger` receives fixed messages,
state transitions and exception class names. Application-facing exceptions
can contain server text. Avoid logging them indiscriminately.

## Transport selection

The default `TransportType.Auto` prefers advertised text transports in order
of WebSockets, SSE, then Long Polling. With WebSockets disabled on IIS, keep
the existing hub URL and leave negotiation enabled. Check `connection.ActiveTransport`
after awaiting Start to see which transport connected.

On transport establishment failure, Auto requests a new token before trying
the next advertised option. Connection and handshake deadlines apply per attempt.
After establishment, reconnect starts selection again. If a proxy buffers SSE,
you can select Long Polling explicitly to avoid waiting for a handshake timeout.

```csharp
var connection = new HubConnection(serviceUrl, new HubConnectionOptions
{
    Transport = SignalR.ProtocolBridge.TransportType.LongPolling
});
```

Explicit selection requires that the server advertises that transport with Text.
SSE uses a streaming GET and HTTP POST. Long Polling uses consecutive GETs,
HTTP POST and a best-effort DELETE on shutdown. Set `PollTimeout` above the
server's poll duration. Each poll has its own timeout in place of ServerTimeout.
The SSE event size limit is MaximumMessageSize plus one record separator.

### Why authentication runs every 15 seconds

The client sends a SignalR ping every KeepAliveInterval (15 seconds by
default). SSE and Long Polling send it as a new HTTP POST to the hub.
Authentication middleware can run for each request, including polls and
pings. To confirm a reconnect, check the client's Reconnecting and
Reconnected events or compare the server's Context.ConnectionId across
calls. A new negotiation also generates a POST to the /negotiate route.
Avoid logging the query string because it contains the connection token.

## Operation

| Setting | Default |
| --- | --- |
| ConnectTimeout / HandshakeTimeout | 30 s / 15 s |
| PollTimeout | 120 s |
| KeepAliveInterval / ServerTimeout | 15 s / 30 s |
| InvocationTimeout / CloseTimeout | 30 s / 5 s |
| MaximumMessageSize | 1 MiB per incoming record |
| QueueCapacity | 1,024 entries per queue or pending call set |
| RecursionLimit | 64 |
| AutomaticReconnect / ReconnectDelays | enabled, 0 / 2 / 10 / 30 seconds |

- Standard negotiation uses version 1 and accepts version 0 responses.
  `SkipNegotiation = true` forces direct WebSockets and leaves `ConnectionId` null.
  Both modes take an HTTP(S) URL. Relative URLs require an absolute `BaseAddress`.
- `Start()` and `StartAsync()` complete after the handshake. Initial failure
  is returned to the caller. Automatic retries apply after a successful start.
  `Stop()` and `Dispose()` initiate shutdown. Await `StopAsync()` for completion
  before restarting. A disposed connection cannot restart.
- Calls and callbacks share one endpoint. Register handlers before starting.
  `On` supports zero through four arguments and Task-returning handlers.
  Disposal prevents future registration matches. Already queued handlers can run.
- Handlers run serially in receive and registration order on the thread pool.
  Completions run independently. Marshal UI work to your dispatcher. Exceptions
  go to `Error`. A full callback queue fails the session. Lifecycle notifications
  and logs share a separate bounded worker and may drop events on overflow.
  Keep event handlers brief. Shutdown does not wait for application work.
- `Invoke<T>` awaits a result. `Invoke` awaits a void completion.
  `SendAsync` completes after writing and omits the invocation ID. Pass a
  cancellation token immediately after the method name for cancellable calls.
  Cancellation and timeout after sending trigger best-effort cancellation.
  Server-side work can still finish. Cancellation during a WebSocket write can
  terminate that transport.
- On disconnect pending calls fail. The client never replays them. Reconnect
  retains handlers, performs a fresh handshake and repeats negotiation when
  enabled. Restore groups in response to `Reconnected`. Missed messages can
  be lost. Explicit stop and a hub close without permission to retry are terminal.
- JSON uses `JavaScriptSerializer` without a type resolver. Use public DTO
  properties, ISO dates, numeric enums and string dictionary keys. Set
  `PropertyName` to transform outgoing DTO names. Incoming DTO matching is
  case insensitive. Custom naming schemes beyond casing need matching DTOs.
  Use an explicit object cast to send an array as a single params argument.

## Feature matrix

| Area | Support |
| --- | --- |
| JSON invocation, completion, cancellation, ping, close | Yes |
| WebSockets text, fragmented records, multiple records per read | Yes |
| Bearer, cookies, custom headers | Yes |
| Windows credentials and HTTP proxies | Framework dependent, deployment testing required |
| Client callbacks requesting results | Error completion returned |
| Server-Sent Events and Long Polling | Yes |
| MessagePack and hub streaming | Out of scope |
| Stateful reconnect, ack, sequence, replay | Out of scope |
| Azure SignalR service redirects | Out of scope |
| Classic server protocol, binary replacement, multiplexed hubs | Out of scope |

## Build and verify on Windows

Use the .NET 10 SDK, ASP.NET Core 8 and 10 runtimes, the .NET Framework 4.8
targeting pack and Windows PowerShell. From the repository root run

```powershell
dotnet build SignalR.ProtocolBridge.sln -c Release -m:1 -p:UseSharedCompilation=false
.\test.ps1 -Seconds 60 -Cycles 1000
dotnet pack src/SignalR.ProtocolBridge -c Release --no-build -o artifacts
.\audit.ps1
```

The test programs are executable assertion suites. The script starts and stops
both servers on loopback in turn. Use `-Port` to select a free port. The audit
uses the local NuGet cache for classic client 2.4.3 and its Newtonsoft.Json
6.0.4 dependency. Those packages are used only by the isolated audit fixture.
For manual testing start the server with
`dotnet run --project tests/TestHub.Server -f net10.0 -- --urls http://127.0.0.1:5088`
and run `samples/Net48.ConsoleClient/bin/Release/net48/Net48.ConsoleClient.exe`.
The fixture endpoints and credentials are only for local testing.

See MIGRATION.md, DEPENDENCIES.md and TEST-REPORT.md in the source tree.

Protocol references include Microsoft's [hub specification](https://github.com/dotnet/aspnetcore/blob/main/src/SignalR/docs/specs/HubProtocol.md),
[transport specification](https://github.com/dotnet/aspnetcore/blob/main/src/SignalR/docs/specs/TransportProtocols.md),
[client implementation](https://github.com/dotnet/aspnetcore/blob/main/src/SignalR/clients/csharp/Client.Core/src/HubConnection.cs)
and [ClientWebSocket API](https://learn.microsoft.com/en-us/dotnet/api/system.net.websockets.clientwebsocket).
