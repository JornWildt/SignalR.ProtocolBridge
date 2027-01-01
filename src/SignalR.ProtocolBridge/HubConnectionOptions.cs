using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace SignalR.ProtocolBridge
{
    public enum ConnectionState { Disconnected, Connecting, Connected, Reconnecting }
    public enum TransportType { Auto, WebSockets, ServerSentEvents, LongPolling }
    public enum BridgeLogLevel { Information, Warning, Error }

    public interface IBridgeLogger
    {
        void Log(BridgeLogLevel level, string message, Exception exception);
    }

    public sealed class HubException : Exception
    {
        public HubException(string message) : base(message) { }
    }

    public sealed class HubConnectionOptions
    {
        public Uri BaseAddress { get; set; }
        public bool SkipNegotiation { get; set; }
        public TransportType Transport { get; set; } = TransportType.Auto;
        public TimeSpan PollTimeout { get; set; } = TimeSpan.FromSeconds(120);
        public bool AutomaticReconnect { get; set; } = true;
        public bool RetryInitialConnection { get; set; }
        public bool RepeatLastReconnectDelay { get; set; }
        public TimeSpan[] ReconnectDelays { get; set; } = new[]
            { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) };
        public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(30);
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(15);
        public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(15);
        public TimeSpan ServerTimeout { get; set; } = TimeSpan.FromSeconds(30);
        public TimeSpan InvocationTimeout { get; set; } = TimeSpan.FromSeconds(30);
        public TimeSpan CloseTimeout { get; set; } = TimeSpan.FromSeconds(5);
        public int MaximumMessageSize { get; set; } = 1024 * 1024;
        public int QueueCapacity { get; set; } = 1024;
        public string AccessToken { get; set; }
        public Func<CancellationToken, Task<string>> AccessTokenProvider { get; set; }
        public IDictionary<string, string> Headers { get; private set; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public CookieContainer Cookies { get; set; } = new CookieContainer();
        public ICredentials Credentials { get; set; }
        public IWebProxy Proxy { get; set; }
        public IBridgeLogger Logger { get; set; }
        public Func<string, string> PropertyName { get; set; } = name => name;
        public int RecursionLimit { get; set; } = 64;

        internal bool TryGetRetryDelay(bool established, long attempt, out TimeSpan delay)
        {
            delay = TimeSpan.Zero;
            if (!(established ? AutomaticReconnect : RetryInitialConnection)) return false;
            if (ReconnectDelays.Length == 0) return false;
            if (attempt >= ReconnectDelays.Length && !RepeatLastReconnectDelay) return false;
            delay = ReconnectDelays[Math.Min(attempt, ReconnectDelays.Length - 1)];
            return true;
        }

        internal HubConnectionOptions Snapshot()
        {
            var copy = (HubConnectionOptions)MemberwiseClone();
            if (!Enum.IsDefined(typeof(TransportType), Transport))
                throw new ArgumentOutOfRangeException(nameof(Transport));
            if (SkipNegotiation && Transport != TransportType.Auto && Transport != TransportType.WebSockets)
                throw new ArgumentException("Only WebSockets can skip negotiation.");
            copy.Headers = new Dictionary<string, string>(Headers, StringComparer.OrdinalIgnoreCase);
            if (ReconnectDelays == null) throw new ArgumentNullException(nameof(ReconnectDelays));
            copy.ReconnectDelays = (TimeSpan[])ReconnectDelays.Clone();
            if (RepeatLastReconnectDelay && (copy.ReconnectDelays.Length == 0 ||
                copy.ReconnectDelays[copy.ReconnectDelays.Length - 1].TotalMilliseconds < 1))
                throw new ArgumentException("Repeating retries require a positive final delay of at least 1 ms.",
                    nameof(ReconnectDelays));
            foreach (var t in new[] { ConnectTimeout, HandshakeTimeout, PollTimeout, KeepAliveInterval,
                ServerTimeout, InvocationTimeout, CloseTimeout })
                if (t.TotalMilliseconds < 1 || t.TotalMilliseconds > int.MaxValue)
                    throw new ArgumentOutOfRangeException(nameof(t));
            foreach (var t in copy.ReconnectDelays)
                if (t < TimeSpan.Zero || t.TotalMilliseconds > int.MaxValue)
                    throw new ArgumentOutOfRangeException(nameof(ReconnectDelays));
            if (MaximumMessageSize < 1 || QueueCapacity < 1 || RecursionLimit < 1)
                throw new ArgumentOutOfRangeException("Limits must be positive");
            return copy;
        }
    }
}
