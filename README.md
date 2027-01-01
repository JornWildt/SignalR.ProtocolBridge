# SignalR.ProtocolBridge

Connect a .NET Framework 4.8 application to an ASP.NET Core SignalR hub over
WebSockets, Server-Sent Events (SSE) or Long Polling. The library uses the JSON hub protocol
and framework assemblies only.

Codex built this entire project from the [initial instructions in INSTRUCTIONS.md](https://github.com/JornWildt/SignalR.ProtocolBridge/blob/main/Docs/INSTRUCTIONS.md).

## Install

In a .NET Framework 4.8 project, select the NuGet source containing the
package and run this command in Visual Studio's Package Manager Console.

```powershell
Install-Package SignalR.ProtocolBridge -Version 1.1.0
```

If you have the `.nupkg` file, add its containing folder as a local NuGet
source first. For existing classic clients, see the [migration guide](https://github.com/JornWildt/SignalR.ProtocolBridge/blob/main/Docs/MIGRATION.md).

## Connect

Use the full mapped hub URL. Replace the sample URL and method names with those of your hub.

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

## Recovering after sleep or network loss

The bridge detects broken connections through transport errors and timeouts.
After resume, the connection may briefly appear connected while detection is
pending. By default, an established connection gets four retry attempts. If
Wi-Fi or a VPN can take longer to recover, enable repeating retries.

```csharp
var options = new HubConnectionOptions
{
    AutomaticReconnect = true,
    RetryInitialConnection = true,
    RepeatLastReconnectDelay = true
};
var connection = new HubConnection(serviceUrl, options);
var hub = connection.CreateHubProxy("WorkspaceHub");
connection.Reconnected += id => { _ = RestoreAsync(); };

async Task RestoreAsync()
{
    try { await JoinAndRefreshAsync(); }
    catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name); }
}

async Task JoinAndRefreshAsync()
{
    await hub.Invoke("Join", "workspace");
    await RefreshWorkspaceAsync();
}

await connection.StartAsync();
await JoinAndRefreshAsync();
```

Replace `Join` with your server's subscription method and use the groups
currently selected by the user. Implement `RefreshWorkspaceAsync` to reload
changes missed during the outage. Register notification handlers once before
starting. Group membership belongs to the old connection. The bridge cannot
infer group membership from past calls. `Reconnected` signals transport
recovery, so wait for group joins before reporting that subscriptions are
ready. Handle failed joins separately and marshal UI updates to the UI thread.

Both retry paths use `ReconnectDelays`, restarting the schedule after each
successful handshake. The example waits 0, 2, 10 and 30 seconds, then keeps
waiting 30 seconds between attempts. Repeating requires a final delay of at
least 1 ms. Each attempt also takes time to connect and negotiate.

During startup retries, state stays `Connecting` and `StartAsync()` remains
pending. Only recovery after a successful start raises `Reconnecting` and
`Reconnected`. Startup retries are independent of `AutomaticReconnect`.
Use `StopAsync()` to cancel either retry loop. Unsupported transports, an
explicit server close forbidding reconnect, and intentional shutdown end
recovery. Startup and repeating retries also stop on negotiation rejection,
including HTTP 401 and 403. Observe `Error` for failures and `Closed` for
terminal shutdown.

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
| RetryInitialConnection / RepeatLastReconnectDelay | disabled / disabled |

- Standard negotiation uses version 1 and accepts version 0 responses.
  `SkipNegotiation = true` forces direct WebSockets and leaves `ConnectionId` null.
  Both modes take an HTTP(S) URL. Relative URLs require an absolute `BaseAddress`.
- `Start()` and `StartAsync()` complete after the handshake. By default,
  initial failure is returned to the caller.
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
