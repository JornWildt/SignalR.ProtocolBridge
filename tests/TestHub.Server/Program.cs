using Microsoft.AspNetCore.SignalR;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Services.AddSignalR(options =>
{
    options.MaximumParallelInvocationsPerClient = 32;
    options.KeepAliveInterval = TimeSpan.FromSeconds(2);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(8);
});
var app = builder.Build();
app.Use(async (context, next) =>
{
    // Test fixtures only. Verify credentials on both HTTP and WebSocket requests.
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
app.Run();

public record Payload(string Name, int[] Values, DateTime When);

public class TestHub : Hub
{
    public string Echo(string value) => value;
    public Payload RoundTrip(Payload value) => value;
    public string Nothing() => null;
    public string Large() => new string('ø', 50000);
    public Task Notify(string value) => Clients.Caller.SendAsync("Message", value);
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
