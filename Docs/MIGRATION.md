# Migrating a classic client

1. Keep the existing classic package for endpoints that still use classic
   SignalR. Add the bridge package for ASP.NET Core endpoints. Recompile the
   migrated code. Microsoft assemblies remain unchanged.
2. Use a separate connection for each mapped Core hub. Ask the server team for
   the complete route and the method names. Remove classic connection data,
   generated proxies and transport-selection code.
3. Register handlers before starting. Keep the subscription objects and dispose
   them when the view or service no longer needs those callbacks.
4. Await invocations and shutdown. Replace blocking UI calls with async methods.
   Dispatch UI updates onto the UI thread.
5. Handle missed messages using application state or a server snapshot.
   Rejoin groups after reconnect. Treat a failed invocation as having an
   unknown server outcome. Make retries idempotent where necessary.

Use namespace aliases when both libraries are in the same file.

```csharp
using Classic = Microsoft.AspNet.SignalR.Client;
using Bridge = SignalR.ProtocolBridge;
```

| Classic pattern | Bridge equivalent |
| --- | --- |
| Base server URL plus hub name | Full mapped hub endpoint plus a descriptive proxy name |
| Multiple proxies on one connection | Each proxy addresses the same endpoint |
| HubConnection.Start | await connection.StartAsync() |
| IHubProxy.On | proxy.On with Action or Func returning Task |
| Invoke with result | await proxy.Invoke<T>(method, args) |
| Fire and forget | await proxy.SendAsync(method, args) |
| Transport fallback | Default Auto selection prefers WebSockets, then SSE, then Long Polling |
| Stop then immediately start | await StopAsync before restarting |

`StateChanged` supplies old and new states. `Reconnecting` and `Closed` supply
an exception when available. `Reconnected` supplies the new ID or null in direct
mode. Use a Task-returning application method to restore group membership and
handle failures inside that method, for example

```csharp
connection.Reconnected += id => { _ = RestoreAsync(proxy); };

async Task RestoreAsync(Bridge.HubProxy hub)
{
    try { await hub.Invoke("Join", "room"); }
    catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name); }
}
```

## User-specific notifications

For `Clients.User` and `Clients.Users`, check `Context.UserIdentifier` in the
server hub's `OnConnectedAsync`. By default SignalR reads `ClaimTypes.NameIdentifier`.
Setting only `ClaimTypes.Name` can leave the routing ID null even when the
username appears correct. Supply a unique, stable identifier in the authenticated
principal and match its casing exactly when targeting users. If the server
uses a custom `IUserIdProvider`, check its output instead. Reconnect after
changing claims so the hub receives the updated identity.

## Contract checks

Check the server's date, enum, null and DTO conventions against actual
payloads before rollout. See Microsoft's [SignalR version differences](https://learn.microsoft.com/en-us/aspnet/core/signalr/version-differences).
