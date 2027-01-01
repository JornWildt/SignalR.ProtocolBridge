using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using TransportType = SignalR.ProtocolBridge.TransportType;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SignalR.ProtocolBridge;

class Program
{
    public class Payload
    {
        public string Name { get; set; }
        public int[] Values { get; set; }
        public DateTime When { get; set; }
    }

    static void Check(bool ok, string test)
    {
        if (!ok) throw new Exception(test);
    }

    static async Task Expect<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T));
    }

    static async Task<T> Within<T>(Task<T> task)
    {
        if (await Task.WhenAny(task, Task.Delay(10000)) != task) throw new TimeoutException("Event timeout.");
        return await task;
    }

    static TaskCompletionSource<T> Signal<T>() =>
        new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

    static async Task<int> Main(string[] args)
    {
        try
        {
            var root = new Uri(args[0]);
            var seconds = int.Parse(args[2]);
            await Task.WhenAll(Run(root, int.Parse(args[1]), seconds),
                CheckIdle(root, TransportType.Auto, seconds),
                CheckIdle(root, TransportType.LongPolling, seconds));
            Console.WriteLine("Integration passed.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static async Task CheckIdle(Uri root, TransportType transport, int seconds)
    {
        if (seconds < 16) return;
        var key = Guid.NewGuid().ToString("N");
        using (var c = new HubConnection("idle?test=" + key,
            new HubConnectionOptions { BaseAddress = root, Transport = transport }))
        {
            int retries = 0;
            c.Reconnecting += ex => Interlocked.Increment(ref retries);
            var hub = c.CreateHubProxy("Idle");
            await c.Start();
            var id = c.ConnectionId;
            int before = await hub.Invoke<int>("PostCount", key);
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            int posts = await hub.Invoke<int>("PostCount", key) - before - 1;
            Check(posts >= 1, "Missing keepalive POST");
            Check(id == c.ConnectionId && id == await hub.Invoke<string>("CurrentId") && retries == 0,
                "Unexpected HTTP reconnect");
            Console.WriteLine($"{c.ActiveTransport}: {posts} idle POSTs, same server connection ID, zero retries.");
            await c.StopAsync();
        }
    }

    static async Task Run(Uri root, int cycles, int seconds)
    {
        var options = new HubConnectionOptions
        {
            BaseAddress = root,
            KeepAliveInterval = TimeSpan.FromSeconds(2),
            ServerTimeout = TimeSpan.FromSeconds(7),
            InvocationTimeout = TimeSpan.FromSeconds(2)
        };
        using (var connection = new HubConnection("hub", options))
        {
            var proxy = connection.CreateHubProxy("Test");
            await Task.WhenAll(connection.Start(), connection.StartAsync());
            string original = connection.ConnectionId;
            Check(original != null, "negotiated id");
            Check(connection.ActiveTransport == TransportType.WebSockets, "WebSockets preferred");
            Check(await proxy.Invoke<string>("Nothing") == null, "null");
            Check((await proxy.Invoke<string>("Large")).Length == 50000, "large");
            var dto = new Payload { Name = "å🌍", Values = new[] { 4 }, When = DateTime.UtcNow.Date };
            var copy = await proxy.Invoke<Payload>("RoundTrip", dto);
            Check(copy.Name == dto.Name && copy.Values.Single() == 4 && copy.When.ToUniversalTime() == dto.When, "DTO");
            await Expect<HubException>(proxy.Invoke("Fail"));
            await Task.WhenAll(Enumerable.Range(0, 100).Select(async i =>
                Check(await proxy.Invoke<int>("Delay", 31 - i % 32, i) == i, "correlation")));
            Console.WriteLine("Typed calls and concurrency passed.");
            var error = Signal<Exception>();
            connection.Error += ex => error.TrySetResult(ex);
            var received = Signal<string>();
            using (proxy.On<string>("Message", (Action<string>)(x => throw new Exception("callback"))))
            using (proxy.On<string>("Message", async x => received.TrySetResult(await proxy.Invoke<string>("Echo", x))))
            {
                await proxy.Invoke("Join", "room");
                await proxy.SendAsync("Publish", "room", "nested");
                Check(await Within(received.Task) == "nested", "reentrant callback");
                Check((await Within(error.Task)).Message == "callback", "callback isolation");
                await proxy.Invoke("Leave", "room");
            }
            using (var cancel = new CancellationTokenSource(100))
                await Expect<OperationCanceledException>(proxy.Invoke("Delay", cancel.Token, 500, 1));
            await Expect<TimeoutException>(proxy.Invoke("Delay", 2300, 2));
            await Task.Delay(500);
            Check(await proxy.Invoke<string>("Echo", "late") == "late", "late completion");
            Console.WriteLine("Callbacks, cancellation and timeout passed.");
            var restored = Signal<string>();
            var notification = Signal<string>();
            connection.Reconnected += id => restored.TrySetResult(id);
            using (proxy.On<string>("Message", x => { notification.TrySetResult(x); }))
            {
                var outstanding = proxy.Invoke("Delay", 5000, 3);
                await proxy.SendAsync("Drop");
                await Expect<InvalidOperationException>(outstanding);
                Check(await Within(restored.Task) != original, "fresh ID");
                await proxy.Invoke("Notify", "restored");
                Check(await Within(notification.Task) == "restored", "preserved subscription");
            }
            Console.WriteLine("Reconnect passed.");
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            Check(connection.ConnectionId == await restored.Task, "idle reconnect");
            Check(await proxy.Invoke<string>("Echo", "idle") == "idle", "keepalive");
            await Task.WhenAll(connection.StopAsync(), connection.StopAsync());
            Check(connection.State == ConnectionState.Disconnected, "stop");
        }

        await HttpTransports(root);
        using (var denied = new HubConnection("secure?q=1", options))
            await Expect<System.IO.IOException>(denied.Start());
        options.Headers["X-Test"] = "yes";
        options.Cookies.Add(root, new Cookie("test", "ok"));
        options.AccessTokenProvider = ct => Task.FromResult("fixture");
        foreach (bool direct in new[] { false, true })
        {
            options.SkipNegotiation = direct;
            using (var c = new HubConnection("secure?q=1", options))
            {
                await c.Start();
                Check((c.ConnectionId == null) == direct, "direct ID");
                await c.StopAsync();
            }
        }
        Console.WriteLine("Authentication passed.");
        await Fixtures(root);
        await Recovery(root, TransportType.WebSockets);
        await Recovery(root, TransportType.ServerSentEvents);
        using (var c = new HubConnection("hub", options))
        {
            var sessions = new WeakReference[cycles + 1];
            var active = typeof(HubConnection).GetField("active", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i <= cycles; i++)
            {
                await c.Start();
                sessions[i] = new WeakReference(active.GetValue(c));
                await c.StopAsync();
                if (i % 250 == 0 || i == cycles)
                {
                    await Task.Delay(i == cycles ? 6000 : 250);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    using (var p = Process.GetCurrentProcess())
                        Console.WriteLine($"Cycle {i}: handles={p.HandleCount}, threads={p.Threads.Count}, heap={GC.GetTotalMemory(true)}");
                    var alive = sessions.Count(s => s != null && s.IsAlive);
                    Console.WriteLine($"Retained sessions={alive}");
                    Check(alive <= 1, "obsolete sessions retained");
                }
            }
        }
    }

    static async Task HttpTransports(Uri root)
    {
        using (var named = new HubConnection(new Uri(root, "workspace").AbsoluteUri))
        {
            await named.Start();
            Check(await named.CreateHubProxy("WorkspaceHub").Invoke<string>("RoutingId") == null,
                "Name alone should not supply a SignalR user ID");
            await named.StopAsync();
        }
        foreach (var kind in new[] { TransportType.ServerSentEvents, TransportType.LongPolling })
        {
            using (var workspace = new HubConnection("workspace?identified=1",
                new HubConnectionOptions { BaseAddress = root, Transport = kind }))
            {
                var hub = workspace.CreateHubProxy("WorkspaceHub");
                var received = Signal<Guid>();
                using (hub.On<Guid>("TasksChanged", id => { received.TrySetResult(id); }))
                {
                    await workspace.Start();
                    Check(await hub.Invoke<string>("RoutingId") == "JW", "SignalR user ID");
                    var id = Guid.NewGuid();
                    await hub.Invoke("Publish", id);
                    Check(await Within(received.Task) == id, "User-targeted TasksChanged");
                    Console.WriteLine(kind + " user-targeted TasksChanged passed.");
                    await workspace.StopAsync();
                }
            }
            using (var c = new HubConnection("iis?interrupt=1", new HubConnectionOptions
                { BaseAddress = root, Transport = kind }))
            {
                var restored = Signal<string>();
                c.Reconnected += id => restored.TrySetResult(id);
                var proxy = c.CreateHubProxy("WorkspaceHub");
                var changed = Signal<bool>();
                var workspace = Guid.NewGuid();
                var task = Guid.NewGuid();
                using (proxy.On<Guid, Guid>("TaskRunsChanged", (w, t) =>
                    { changed.TrySetResult(w == workspace && t == task); }))
                {
                    await c.Start();
                    var original = c.ConnectionId;
                    Check(await Within(restored.Task) != original, "HTTP reconnect");
                    await proxy.Invoke("Changed", workspace, task);
                    Check(await Within(changed.Task), "Guid callback");
                    await c.StopAsync();
                    Console.WriteLine(kind + " reconnect and Guid callback passed.");
                }
            }
        }
        foreach (var path in new[] { "iis", "blocked", "buffered", "secure/iis?q=1", "secure/iis?q=1&poll=1" })
        {
            bool polling = path == "blocked" || path == "buffered" || path.Contains("poll=");
            var settings = new HubConnectionOptions { BaseAddress = root, HandshakeTimeout = TimeSpan.FromSeconds(4) };
            if (path == "buffered") settings.HandshakeTimeout = TimeSpan.FromSeconds(1);
            if (path.StartsWith("secure"))
            {
                settings.Transport = polling ? TransportType.LongPolling : TransportType.ServerSentEvents;
                settings.AccessToken = "fixture";
                settings.Headers["X-Test"] = "yes";
                settings.Cookies.Add(root, new Cookie("test", "ok"));
            }
            using (var c = new HubConnection(path, settings))
            {
                Console.WriteLine("Testing " + path);
                var proxy = c.CreateHubProxy("Test");
                var got = Signal<string>();
                using (proxy.On<string>("Message", x => { got.TrySetResult(x); }))
                {
                    await Within(StartAndCheck(c));
                    Check(c.ActiveTransport == (polling ? TransportType.LongPolling : TransportType.ServerSentEvents), path);
                    await Task.Delay(750);
                    await proxy.SendAsync("Notify", "ø🌍");
                    Check(await Within(got.Task) == "ø🌍", path);
                    Check((await Within(proxy.Invoke<string>("Large"))).Length == 50000, "HTTP large");
                    await Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
                        Check(await Within(proxy.Invoke<int>("Delay", 15 - i, i)) == i, "HTTP concurrent")));
                    await c.StopAsync();
                    await c.Start();
                    Check(await Within(proxy.Invoke<string>("Echo", "again")) == "again", path);
                    await c.StopAsync();
                }
            }
        }
    }

    static async Task<bool> StartAndCheck(HubConnection connection)
    {
        await connection.Start();
        return true;
    }

    static async Task Recovery(Uri root, TransportType transport)
    {
        var options = new HubConnectionOptions
        {
            BaseAddress = root,
            RetryInitialConnection = true,
            Transport = transport,
            RepeatLastReconnectDelay = true,
            ReconnectDelays = new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(100) }
        };
        using (var c = new HubConnection("hub?recover=1", options))
        {
            var proxy = c.CreateHubProxy("Workspace");
            var rejoined = Signal<string>();
            var received = Signal<string>();
            int outages = 0;
            c.Reconnecting += ex => Interlocked.Increment(ref outages);
            c.Reconnected += id => { _ = Rejoin(id); };
            async Task Rejoin(string id)
            {
                try
                {
                    await proxy.Invoke("Join", "workspace");
                    rejoined.TrySetResult(id);
                }
                catch (Exception ex) { rejoined.TrySetException(ex); }
            }
            using (proxy.On<string>("Message", value => { received.TrySetResult(value); }))
            {
                await Within(StartAndCheck(c));
                var first = c.ConnectionId;
                await proxy.Invoke("Join", "workspace");
                await proxy.SendAsync("Drop");
                Check(await Within(rejoined.Task) != first && outages == 1, "recovery lifecycle");
                await proxy.Invoke("Publish", "workspace", "updated");
                Check(await Within(received.Task) == "updated", "restored group");
                await c.StopAsync();
            }
        }
        using (var denied = new HubConnection("secure", options))
            await Expect<System.IO.IOException>(Within(StartAndCheck(denied)));

        options.ReconnectDelays = new[] { TimeSpan.FromSeconds(30) };
        options.AccessTokenProvider = ct => throw new System.IO.IOException("Offline");
        using (var c = new HubConnection("hub", options))
        {
            var failed = Signal<bool>();
            c.Error += ex => failed.TrySetResult(true);
            var start = c.Start();
            await Within(failed.Task);
            Check(c.State == ConnectionState.Connecting && !start.IsCompleted, "startup retry");
            await c.StopAsync();
            await Expect<OperationCanceledException>(start);
        }
        Console.WriteLine(transport + " repeated startup and reconnect retries, group rejoin and stop passed.");
    }

    static async Task Fixtures(Uri root)
    {
        var blocked = Signal<string>();
        var connecting = new HubConnectionOptions
        {
            BaseAddress = root,
            AccessTokenProvider = ct => blocked.Task,
            ConnectTimeout = TimeSpan.FromMilliseconds(300)
        };
        using (var c = new HubConnection("hub", connecting))
        {
            await Expect<TimeoutException>(c.Start());
            Task start = c.Start();
            await c.StopAsync();
            await Expect<OperationCanceledException>(start);
            blocked.SetResult("unused");
        }
        foreach (var mode in new[] { "stall", "idle", "close", "retry" })
        {
            var options = new HubConnectionOptions
            {
                SkipNegotiation = true,
                BaseAddress = root,
                AutomaticReconnect = mode != "idle",
                RepeatLastReconnectDelay = true,
                HandshakeTimeout = TimeSpan.FromMilliseconds(500),
                ServerTimeout = TimeSpan.FromMilliseconds(500),
                ReconnectDelays = new[] { TimeSpan.FromSeconds(20) }
            };
            using (var c = new HubConnection("fixture/" + mode, options))
            {
                var closed = Signal<Exception>();
                var retry = Signal<bool>();
                c.Closed += ex => closed.TrySetResult(ex);
                c.Reconnecting += ex => retry.TrySetResult(true);
                if (mode == "stall") await Expect<TimeoutException>(c.Start());
                else await c.Start();
                if (mode == "retry")
                {
                    await Within(retry.Task);
                    await c.StopAsync();
                }
                var error = await Within(closed.Task);
                Check(retry.Task.IsCompleted == (mode == "retry"), mode);
                if (mode == "idle") Check(error is TimeoutException, "idle timeout");
            }
        }
        Console.WriteLine("Handshake, idle timeout and close policies passed.");
    }
}
