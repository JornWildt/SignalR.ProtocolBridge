using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SignalR.ProtocolBridge;

class Program
{
    static void Check(bool ok)
    {
        if (!ok) throw new Exception("Assertion failed");
    }

    static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T));
    }

    public class Payload
    {
        public string Name { get; set; }
        public int[] Values { get; set; }
        public DateTime When { get; set; }
    }

    static async Task Main()
    {
        var options = new HubConnectionOptions();
        var json = new Json(options);
        Check((DayOfWeek)json.ConvertValue(2, typeof(DayOfWeek)) == DayOfWeek.Tuesday);
        var offset = new DateTimeOffset(2020, 1, 2, 12, 0, 0, TimeSpan.FromHours(2));
        Check((DateTimeOffset)json.ConvertValue(json.Normalize(offset), typeof(DateTimeOffset)) == offset);
        Check((bool)json.ConvertValue(true, typeof(bool)));
        Check(json.ConvertValue(null, typeof(string)) == null);
        Check(json.Parse("{\"nested\":{\"value\":1}}").Count == 1);
        var frame = new MessageFramer(64);
        var sse = new EventStream(64);
        var encoded = Encoding.UTF8.GetBytes("\ufeff: comment\r\ndata: ø🌍\r\ndata:second\r\n\r\ndata:x\n\n");
        var decoded = encoded.SelectMany(b => sse.Feed(new[] { b }, 1)).Select(b => Encoding.UTF8.GetString(b));
        Check(decoded.SequenceEqual(new[] { "ø🌍\nsecond", "x" }));
        Reject<InvalidDataException>(() => new EventStream(2).Feed(encoded, encoded.Length).ToList());
        Reject<ArgumentException>(() => new HubConnectionOptions
            { Transport = TransportType.LongPolling, SkipNegotiation = true }.Snapshot());
        var bytes = Encoding.UTF8.GetBytes("{}\u001e🌍å\u001e");
        Check(bytes.SelectMany(b => frame.Feed(new[] { b }, 1)).SequenceEqual(new[] { "{}", "🌍å" }));
        Check(frame.Feed(bytes, bytes.Length).Count() == 2);
        Reject<InvalidDataException>(() => new MessageFramer(1).Feed(bytes, 2).ToList());
        Reject<DecoderFallbackException>(() => frame.Feed(new byte[] { 255, 30 }, 2).ToList());
        json.Handshake("{}");
        Reject<InvalidDataException>(() => json.Handshake("{\"error\":\"no\"}"));
        Reject<InvalidDataException>(() => json.Parse("{"));
        var dto = new Payload { Name = "å", Values = new[] { 3 }, When = DateTime.UtcNow.Date };
        var record = Encoding.UTF8.GetString(json.Encode(new { result = json.Normalize(dto) })).TrimEnd((char)30);
        var copy = (Payload)json.ConvertValue(json.Parse(record)["result"], typeof(Payload));
        Check(copy.Name == dto.Name && copy.Values.Single() == 3 && copy.When.ToUniversalTime() == dto.When);
        var url = new Uri("https://example.org/hub?q=a");
        Check(Transport.Endpoint(url, true).AbsoluteUri == "https://example.org/hub/negotiate?q=a&negotiateVersion=1");
        Check(Transport.Endpoint(url, false, "+/=").AbsoluteUri == "wss://example.org/hub?q=a&id=%2B%2F%3D");
        using (var transport = new Transport(options, json))
        {
            var reply = json.Parse(@"{""connectionId"":""a"",""availableTransports"":[{""transport"":""WebSockets"",""transferFormats"":[""Text""]}]}");
            Check(transport.NegotiatedToken(reply) == "a");
            reply["negotiateVersion"] = 1;
            reply["connectionToken"] = "b";
            Check(transport.NegotiatedToken(reply) == "b");
            reply["url"] = "https://example.org";
            Reject<NotSupportedException>(() => transport.NegotiatedToken(reply));
        }
        Check(options.TryGetRetryDelay(true, 3, out var delay) && delay == TimeSpan.FromSeconds(30));
        Check(!options.TryGetRetryDelay(true, 4, out _) && !options.TryGetRetryDelay(false, 0, out _));
        options.RepeatLastReconnectDelay = true;
        options.RetryInitialConnection = true;
        Check(options.TryGetRetryDelay(true, long.MaxValue, out delay) && delay == TimeSpan.FromSeconds(30));
        options.AutomaticReconnect = false;
        Check(!options.TryGetRetryDelay(true, 0, out _) && options.TryGetRetryDelay(false, 10, out _));
        Reject<ArgumentException>(() => new HubConnectionOptions
            { RepeatLastReconnectDelay = true, ReconnectDelays = new[] { TimeSpan.Zero } }.Snapshot());
        var pending = new Pending();
        var calls = Enumerable.Range(0, 100).Select(i => pending.Add(i.ToString(), 100)).ToArray();
        Reject<InvalidOperationException>(() => pending.Add("overflow", 100));
        Parallel.For(0, 100, i => Check(pending.Finish(i.ToString(), i)));
        Check((await Task.WhenAll(calls)).Cast<int>().SequenceEqual(Enumerable.Range(0, 100)));
        Check(!pending.Finish("1"));
        var cancelled = pending.Add("cancel", 1);
        pending.Finish("cancel", error: new OperationCanceledException());
        Check(cancelled.IsCanceled && !pending.Finish("cancel"));
        var timed = pending.Add("timeout", 1);
        pending.Finish("timeout", error: new TimeoutException());
        Check(timed.Exception.InnerException is TimeoutException && !pending.Finish("timeout"));
        var lost = pending.Add("lost", 1);
        pending.Close();
        Check(lost.Exception.InnerException is InvalidOperationException);
        Reject<InvalidOperationException>(() => pending.Add("closed", 1));
        var callbacks = new Callbacks(json, 10, null);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        var sub = callbacks.Add("a", Type.EmptyTypes, a => { count++; return Task.CompletedTask; });
        callbacks.Deliver("A", new object[0]);
        sub.Dispose();
        sub.Dispose();
        callbacks.Deliver("a", new object[0]);
        callbacks.Add("end", Type.EmptyTypes, a => { done.SetResult(true); return Task.CompletedTask; });
        callbacks.Deliver("end", new object[0]);
        Check(await Task.WhenAny(done.Task, Task.Delay(2000)) == done.Task && count == 1);
        Console.WriteLine("Unit checks passed.");
    }
}
