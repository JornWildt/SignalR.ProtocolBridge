using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Http.Connections;
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Services.AddSignalR(options =>
{
    options.MaximumParallelInvocationsPerClient = 32;
    options.KeepAliveInterval = TimeSpan.FromSeconds(2);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(8);
}).AddHubOptions<IdleHub>(options =>
{
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
});
var app = builder.Build();
int recoveryAttempts = 0;
int sseStreams = 0, polls = 0;
string bufferedId = null;
app.Use(async (context, next) =>
{
    // Simulate an unavailable server at startup and again after the first drop.
    if (context.Request.Path == "/hub/negotiate" && context.Request.Query.ContainsKey("recover") &&
        Interlocked.Increment(ref recoveryAttempts) % 4 != 0)
    {
        context.Response.StatusCode = 503;
        return;
    }
    if (context.Request.Path.StartsWithSegments("/workspace"))
    {
        var identity = new ClaimsIdentity("fixture");
        identity.AddClaim(new Claim(ClaimTypes.Name, "JW"));
        if (context.Request.Query.ContainsKey("identified"))
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, "JW"));
        context.User = new ClaimsPrincipal(identity);
    }
    if (context.Request.Path == "/idle" && HttpMethods.IsPost(context.Request.Method))
    {
        var key = context.Request.Query["test"].ToString();
        IdleHub.Posts.AddOrUpdate(key, 1, (_, n) => n + 1);
    }
    if (context.Request.Path == "/buffered")
    {
        if (context.Request.Headers.Accept == "text/event-stream")
        {
            bufferedId = context.Request.Query["id"];
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync(": connected\r\n\r\n");
            await context.Response.Body.FlushAsync();
            await Task.Delay(10000, context.RequestAborted);
            return;
        }
        if (bufferedId != null && context.Request.Query["id"] == bufferedId) return;
    }
    if (context.Request.Path == "/iis" && context.Request.Query.ContainsKey("interrupt") &&
        HttpMethods.IsGet(context.Request.Method))
    {
        if (context.Request.Headers.Accept == "text/event-stream")
        {
            if (Interlocked.Increment(ref sseStreams) == 1)
            {
                using var stop = new CancellationTokenSource(1500);
                using var abort = stop.Token.Register(context.Abort);
                await next();
                return;
            }
        }
        else if (Interlocked.Increment(ref polls) == 4)
        {
            context.Response.StatusCode = 204;
            return;
        }
    }
    if (context.Request.Path == "/blocked" && context.Request.Headers.Accept == "text/event-stream")
    {
        context.Response.StatusCode = 503;
        return;
    }
    // Test fixtures only. Verify credentials on all requests.
    if (context.Request.Path.StartsWithSegments("/secure") &&
        (context.Request.Headers.Authorization != "Bearer fixture" ||
         context.Request.Headers["X-Test"] != "yes" ||
         context.Request.Cookies["test"] != "ok" || context.Request.Query["q"] != "1"))
    {
        context.Response.StatusCode = 401;
        return;
    }
    await next();
});
app.MapGet("/health", () => "ready");
app.UseWebSockets();
app.MapGet("/fixture/{mode}", async (HttpContext context, string mode) =>
{
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var bytes = new byte[256];
    await socket.ReceiveAsync(new ArraySegment<byte>(bytes), context.RequestAborted);
    if (mode != "stall")
    {
        var records = "{}\u001e";
        if (mode == "close") records += "{\"type\":7,\"allowReconnect\":false}\u001e";
        if (mode == "retry") records += "{\"type\":7,\"allowReconnect\":true}\u001e";
        await socket.SendAsync(new ArraySegment<byte>(System.Text.Encoding.UTF8.GetBytes(records)),
            System.Net.WebSockets.WebSocketMessageType.Text, true, context.RequestAborted);
    }
    await Task.Delay(5000, context.RequestAborted);
});
app.MapHub<TestHub>("/hub");
app.MapHub<TestHub>("/secure");
app.MapHub<WorkspaceHub>("/workspace", o =>
    o.Transports = HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling);
app.MapHub<IdleHub>("/idle", o =>
    o.Transports = HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling);
foreach (string path in new[] { "/secure/iis", "/blocked", "/iis", "/buffered" })
    app.MapHub<TestHub>(path, o =>
    {
        o.Transports = HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling;
        o.LongPolling.PollTimeout = TimeSpan.FromMilliseconds(300);
    });
app.Run();

public interface IWorkspaceClient
{
    Task TasksChanged(Guid workspaceId);
}

public class WorkspaceHub : Hub<IWorkspaceClient>
{
    public string RoutingId() => Context.UserIdentifier;
    public Task Publish(Guid workspaceId) => Clients.Users(new[] { "JW" }).TasksChanged(workspaceId);
}

public class IdleHub : Hub
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Posts = new();
    public string CurrentId() => Context.ConnectionId;
    public int PostCount(string key) => Posts[key];
}

public record Payload(string Name, int[] Values, DateTime When);

public class TestHub : Hub
{
    public string Echo(string value) => value;
    public Payload RoundTrip(Payload value) => value;
    public string Nothing() => null;
    public string Large() => new string('ø', 50000);
    public Task Notify(string value) => Clients.Caller.SendAsync("Message", value);
    public Task Changed(Guid workspaceId, Guid taskId) =>
        Clients.Caller.SendAsync("TaskRunsChanged", workspaceId, taskId);
    public Task Broadcast(string value) => Clients.All.SendAsync("Message", value);
    public Task Join(string name) => Groups.AddToGroupAsync(Context.ConnectionId, name);
    public Task Leave(string name) => Groups.RemoveFromGroupAsync(Context.ConnectionId, name);
    public Task Publish(string group, string value) => Clients.Group(group).SendAsync("Message", value);
    public void Fail() => throw new HubException("Fixture failure");
    public async Task<int> Delay(int ms, int value)
    {
        await Task.Delay(ms);
        return value;
    }
    public void Disconnect() => Context.Abort();
    public void Drop() => Context.GetHttpContext()!.Abort();
}
