> These are the initial instructions used to kick off SignalR.ProtocolBridge.
> They are preserved for historical context. See the [developer guide](DEVELOPMENT.md)
> for current build and test instructions.

Project: SignalR.ProtocolBridge
Objective
Build a lightweight, production-quality C# class library that allows legacy .NET Framework 4.8 applications to communicate with modern ASP.NET Core SignalR hubs without referencing the official ASP.NET Core SignalR client or introducing its extensive dependency tree.

The library must implement the ASP.NET Core SignalR JSON hub protocol over WebSockets, Server-Sent Events and Long Polling and expose an API resembling the classic Microsoft.AspNet.SignalR.Client library to minimize migration effort.
1. Strict technical constraints
- Target .NET Framework 4.8 (net48).
- Maintain compatibility with C# 7.3.
- Use System.Net.WebSockets.ClientWebSocket for WebSockets.
- Use System.Net.Http.HttpClient for negotiation, Server-Sent Events and Long Polling.
- Use standard .NET Framework classes for threading, synchronization, collections and asynchronous operations.
- Use Newtonsoft.Json if the consuming application already references it. Inspect the existing version and do not upgrade it without approval.
- If Newtonsoft.Json is unavailable, investigate a framework-native JSON serialization implementation.
- Do not implement a custom JSON parser or WebSocket stack.
- Do not introduce any additional runtime NuGet dependencies without explicit approval.
- Do not modify the consuming application's binding redirects or upgrade its existing dependencies.
Specifically, do not introduce:
- Microsoft.AspNetCore.*
- Microsoft.Extensions.*
- System.Text.Json
- System.Memory
- System.Buffers
- System.Threading.Channels
- Microsoft.Bcl.AsyncInterfaces
Test-only and build-only dependencies are acceptable if they remain isolated from the distributed library.

The output must be a reusable DLL and optionally an internally distributable NuGet package.
2. Public API
Design a public API inspired by classic SignalR.

The intended consumption pattern should look like this:
using SignalR.ProtocolBridge;

var connection = new HubConnection(
    "https://server.example.com/notificationHub");

var proxy = connection.CreateHubProxy("NotificationHub");

proxy.On<string>("ReceiveNotification", message =>
{
    Console.WriteLine(message);
});

await connection.Start();

await proxy.Invoke("SendNotification", "Hello");

var result = await proxy.Invoke<string>(
    "GetStatus", 123);

await connection.StopAsync();

connection.Dispose();


Support the following functionality:

HubConnection
- Start()
- StartAsync()
- Stop()
- StopAsync()
- Dispose()
- CreateHubProxy(string hubName)
- ConnectionId
- State
- Authentication and custom headers.
- Configurable connection timeouts.
- Automatic reconnection.
- StateChanged, Closed, Reconnecting, Reconnected and Error events.
HubProxy
- On(string methodName, Action handler)
- On<T>()
- On<T1, T2>()
- On<T1, T2, T3>()
- On<T1, T2, T3, T4>()
- Async callback overloads.
- Invoke(string methodName, params object[] args)
- Invoke<T>(string methodName, params object[] args)
- SendAsync()
- Invocation cancellation and configurable timeout.
- Disposable event subscriptions.
Also provide a simpler direct connection API if appropriate.

Use the library's own namespace. Do not impersonate or replace Microsoft's assemblies.

ASP.NET Core SignalR connects each connection to one hub endpoint. The classic CreateHubProxy() API should therefore be a compatibility facade for that endpoint, not an attempt to multiplex several server hubs over a single connection.
3. Connection establishment
Implement two connection modes.

Mode A — Standard negotiation

Perform an HTTP POST request to:
POST /notificationHub/negotiate?negotiateVersion=1


Parse the response:
{
  "negotiateVersion": 1,
  "connectionId": "connection-id",
  "connectionToken": "connection-token",
  "availableTransports": [
    {
      "transport": "WebSockets",
      "transferFormats": ["Text", "Binary"]
    }
  ]
}


Connect to the selected transport using the URL-encoded connectionToken as the id query parameter.

Support negotiation version 0 responses using connectionId where applicable.

Select advertised text transports in order of preference WebSockets, Server-Sent Events, Long Polling. Allow explicitly selecting one transport. Renegotiate before fallback. Preserve existing query parameters and correctly handle relative hub paths.

Mode B — Direct WebSocket connection

Provide an explicit SkipNegotiation option.

Connect directly to:
wss://server.example.com/notificationHub


Convert HTTP and HTTPS URLs into WS and WSS URLs, respectively.

Do not fabricate a connection ID when negotiation is skipped.

Default to standard negotiation.
4. SignalR handshake
Immediately after establishing the transport, send:
{"protocol":"json","version":1}


Append the SignalR record separator character, 0x1E, to the UTF-8 encoded message.

Wait for the server handshake response before marking the connection as established.

A successful response is an empty JSON object:
{}


An unsuccessful response may contain an error:
{"error":"Protocol not supported"}


Implement handshake timeout handling and correctly process any hub messages received in the same buffer as the handshake response.
5. JSON hub protocol implementation
Implement the following message types:
Type	Name	Requirement
1	Invocation	Required
2	StreamItem	Reserved for future streaming support
3	Completion	Required
4	StreamInvocation	Reserved for future streaming support
5	CancelInvocation	Required for supported invocation cancellation
6	Ping	Required
7	Close	Required
8	Ack	Out of scope
9	Sequence	Out of scope
Client-to-server invocation:
{
  "type": 1,
  "invocationId": "42",
  "target": "GetStatus",
  "arguments": [123]
}


Server completion with result:
{
  "type": 3,
  "invocationId": "42",
  "result": "Online"
}


Server completion with error:
{
  "type": 3,
  "invocationId": "42",
  "error": "Operation failed"
}


Server-to-client invocation:
{
  "type": 1,
  "target": "ReceiveNotification",
  "arguments": ["Hello"]
}


Implement unique invocation IDs and a thread-safe collection of pending invocations using TaskCompletionSource<T>.

Properly handle:
- Typed return values.
- Null return values.
- Void method completions.
- Server-side exceptions.
- Invocation timeouts.
- Invocation cancellation.
- Connection termination while requests are outstanding.
- Late and duplicate completion messages.
Fire-and-forget messages must omit invocationId.

If the server requests a return value from a client callback, either implement that functionality explicitly or return a protocol-compliant error completion.
6. WebSocket message framing
Implement a robust streaming message parser.

Do not assume that one WebSocket receive operation corresponds to one complete SignalR message.

Handle:
- Several SignalR messages arriving in a single buffer.
- Messages split across multiple receive operations.
- Fragmented WebSocket messages.
- UTF-8 characters split across buffer boundaries.
- Large messages.
- Malformed JSON.
- WebSocket close frames.
- Configurable maximum message size.
Maintain a byte buffer and separate SignalR messages using the 0x1E record separator.

Use the ArraySegment<byte> overloads of the WebSocket APIs available in .NET Framework 4.8.
7. Thread safety and asynchronous operations
The library must be safe to use in WinForms, WPF, Windows services and classic ASP.NET applications.

Requirements:
- Exactly one receive loop per active connection.
- Serialize outgoing messages using SemaphoreSlim or an equivalent framework-native mechanism.
- Use ConfigureAwait(false) for internal asynchronous operations.
- Do not block on asynchronous operations using .Result or .Wait().
- Use TaskCreationOptions.RunContinuationsAsynchronously where appropriate.
- Do not execute user callbacks while holding internal locks.
- Ensure slow callbacks do not prevent processing of incoming completion messages.
- Support callbacks that themselves invoke server methods.
- Ensure user callback exceptions do not terminate the receive loop.
- Define callback ordering and synchronization-context behavior.
- Bound internal queues and buffers.
8. Connection lifecycle
Implement a well-defined connection state machine:
Disconnected
    │ Start
    ▼
Connecting
    │ Handshake successful
    ▼
Connected
    │ Unexpected disconnect
    ▼
Reconnecting
    │ Reconnect successful
    └───────────────────► Connected

Stop / terminal failure ─► Disconnected


Include:
- Idempotent shutdown.
- Cancellation of background tasks.
- Clean disposal of WebSockets, HTTP responses and streams.
- Connection and handshake timeouts.
- Failure of outstanding invocations upon disconnect.
- Protection against simultaneous start, stop and reconnect operations.
- Prevention of obsolete receive loops affecting newer connections.
Each reconnection attempt must create a fresh transport instance.
9. Keep-alive and timeout handling
Implement SignalR application-level ping messages:
{"type":6}


Make the following settings configurable:
Setting	Suggested default
Keep-alive interval	15 seconds
Server timeout	30 seconds
Handshake timeout	15 seconds
Invocation timeout	30 seconds
Close timeout	5 seconds
Maximum incoming message size	1 MB
Track incoming activity and detect silently disconnected or unresponsive connections.

Do not confuse WebSocket-level keep-alive mechanisms with SignalR application-level ping messages.
10. Automatic reconnection
Support configurable reconnect policies.

Example default delays:
0 seconds
2 seconds
10 seconds
30 seconds


Requirements:
- Reconnect after recoverable connection failures.
- Respect the allowReconnect property of SignalR close messages.
- Do not reconnect after an intentional stop.
- Preserve registered client callbacks.
- Fire appropriate connection lifecycle events.
- Repeat negotiation and handshake on every reconnect.
- Allow applications to rejoin SignalR groups or restore subscriptions.
- Ensure that failed invocations are never automatically replayed.
Document that ordinary reconnection does not guarantee delivery of messages missed while disconnected.
11. Authentication
Support:
- Bearer tokens.
- An asynchronous access-token provider.
- Custom HTTP headers.
- Cookies.
- Windows credentials where supported by the underlying transport.
- Configurable HTTP proxy settings.
Example:
var options = new HubConnectionOptions
{
    AccessTokenProvider = async cancellationToken =>
    {
        return await GetAccessTokenAsync();
    },

    AutomaticReconnect = true,
    SkipNegotiation = false
};

var connection = new HubConnection(
    "https://server.example.com/myHub",
    options);


Authentication configuration must be applied consistently to negotiation and all transport requests.

Never disable TLS certificate validation.

Never expose authentication tokens, connection tokens or sensitive HTTP headers in diagnostics.

Reject unsupported negotiation redirects explicitly in the initial release, rather than forwarding credentials to arbitrary hosts.
12. Serialization
Manage JSON serialization through an internal abstraction.

Use the existing approved Newtonsoft.Json version if available.

Support:
- Strings and numeric values.
- Boolean values.
- Null values.
- Arrays.
- DTOs and nested objects.
- Enums.
- Dates and times.
- Configurable property naming and serialization settings.
Default to safe serialization settings, including disabling automatic type-name-based deserialization.

Avoid exposing Newtonsoft.Json-specific types in the public API wherever possible.
13. Logging and diagnostics
Do not depend on Microsoft.Extensions.Logging.

Provide a lightweight diagnostics abstraction, for example:
public interface IBridgeLogger
{
    void Log(
        BridgeLogLevel level,
        string message,
        Exception exception);
}


Provide a no-op logger by default and optionally a System.Diagnostics.Trace implementation.

Log connection transitions, reconnect attempts, handshake failures, protocol errors and invocation failures.

Do not log complete application payloads by default.
14. Suggested solution structure
SignalR.ProtocolBridge/
├── SignalR.ProtocolBridge.sln
├── src/
│   └── SignalR.ProtocolBridge/
│       ├── HubConnection.cs
│       ├── HubProxy.cs
│       ├── HubConnectionOptions.cs
│       ├── ConnectionState.cs
│       ├── Protocol/
│       │   ├── HubProtocol.cs
│       │   ├── HubMessage.cs
│       │   ├── HandshakeProtocol.cs
│       │   └── MessageFramer.cs
│       ├── Transport/
│       │   ├── WebSocketTransport.cs
│       │   └── NegotiationClient.cs
│       ├── Internal/
│       │   ├── InvocationManager.cs
│       │   ├── CallbackRegistry.cs
│       │   └── ReconnectPolicy.cs
│       ├── Serialization/
│       └── Diagnostics/
├── tests/
│   ├── SignalR.ProtocolBridge.Tests/
│   ├── SignalR.ProtocolBridge.IntegrationTests/
│   └── TestHub.Server/
├── samples/
│   └── Net48.ConsoleClient/
├── README.md
└── CHANGELOG.md


Keep the implementation focused. Avoid unnecessary abstraction layers and frameworks.
15. Testing requirements
Create unit tests for:
- JSON serialization and deserialization.
- Protocol message framing.
- Fragmented messages and Unicode.
- Handshake parsing.
- Invocation correlation.
- Callback registration and disposal.
- Invocation timeout and cancellation.
- Reconnection policy.
- Malformed and oversized messages.
- Concurrent invocations.
Create a real ASP.NET Core SignalR test server exposing methods for:
- Echoing arguments and returning typed results.
- Sending client notifications.
- Broadcasting messages.
- Returning server-side errors.
- Delaying responses.
- Joining and leaving groups.
- Testing authentication.
- Testing disconnect and reconnect behavior.
Run integration tests from an actual .NET Framework 4.8 client against ASP.NET Core 8 and 10 SignalR servers on Windows.

Include sustained connection tests and repeated connect/disconnect cycles to detect memory leaks, orphaned tasks and resource leaks.

Do not consider the implementation complete based solely on mocked tests or compilation against a modern .NET runtime.
16. Dependency verification
This is a critical acceptance criterion.

After building:
1. Inspect the compiled assembly references.
2. Inspect the NuGet package dependency declarations.
3. List all runtime and transitive dependencies.
4. Verify that none of the prohibited packages are referenced.
5. Install the package into a clean .NET Framework 4.8 sample application.
6. Verify that installation introduces no unexpected DLLs, dependency upgrades or binding redirects.
7. Test coexistence with the classic Microsoft.AspNet.SignalR.Client package.
8. Test compatibility with the actual consuming application's Newtonsoft.Json version.
If available, inspect the existing application before implementation to identify its approved dependencies and assembly versions.
17. Explicitly out of scope for version 1
Do not implement:
- MessagePack.
- Streaming hub invocations.
- Stateful reconnection and replay buffers.
- Azure SignalR Service-specific negotiation and redirects.
- A server-side implementation of classic SignalR.
- Transparent compatibility with an unchanged classic SignalR binary.
- Multiple hubs multiplexed over a single WebSocket connection.
Document these limitations clearly.
18. Authoritative protocol references
Use Microsoft's published protocol specifications as the source of truth:
- ASP.NET Core SignalR Hub Protocol
- ASP.NET Core SignalR Transport Protocol
- Differences between classic and modern SignalR
- .NET ClientWebSocket API
Study the official SignalR implementation for protocol behavior and edge cases, but do not import the existing dependency-heavy implementation wholesale.
19. Deliverables
Deliver:
- Complete C# source code.
- Visual Studio solution.
- Compiled SignalR.ProtocolBridge.dll.
- NuGet package.
- Unit and integration tests.
- Sample .NET Framework 4.8 console application.
- Sample ASP.NET Core SignalR server.
- README with installation and configuration examples.
- Migration guide from classic SignalR.
- Dependency audit report.
- Supported feature matrix.
- Test execution report with any remaining limitations.
Implement the project incrementally, running tests at each stage. Do not claim production readiness until actual interoperability, concurrency and lifecycle tests pass.
