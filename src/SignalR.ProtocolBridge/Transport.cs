using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace SignalR.ProtocolBridge
{
    internal sealed class NegotiationRejectedException : IOException
    {
        internal NegotiationRejectedException(string message) : base(message) { }
    }

    internal sealed class Transport : IDisposable
    {
        private readonly HubConnectionOptions options;
        private readonly Json json;
        private ClientWebSocket socket;
        private HttpTransport httpWire;
        internal TransportType Kind { get; private set; } = TransportType.WebSockets;
        private static readonly TransportType[] Priority =
            { TransportType.WebSockets, TransportType.ServerSentEvents, TransportType.LongPolling };
        private TransportType[] candidates;
        private readonly SemaphoreSlim writer = new SemaphoreSlim(1);
        private MessageFramer framer;
        private readonly byte[] buffer = new byte[8192];
        private IEnumerator<string> records;
        internal string Id { get; private set; }

        internal Transport(HubConnectionOptions options, Json json)
        {
            this.options = options;
            this.json = json;
            framer = new MessageFramer(options.MaximumMessageSize);
        }

        internal static Uri Endpoint(Uri hub, bool negotiate, string token = null, bool webSocket = true)
        {
            var uri = new UriBuilder(hub);
            string query = hub.Query.TrimStart('?');
            if (negotiate) uri.Path = uri.Path.TrimEnd('/') + "/negotiate";
            else if (webSocket) uri.Scheme = hub.Scheme == "https" ? "wss" : "ws";
            string extra = negotiate ? "negotiateVersion=1" :
                token == null ? "" : "id=" + Uri.EscapeDataString(token);
            uri.Query = string.Join("&", new[] { query, extra }.Where(s => s.Length > 0));
            return uri.Uri;
        }

        internal string NegotiatedToken(Dictionary<string, object> response, int start = 0)
        {
            if (response.ContainsKey("url") || response.ContainsKey("accessToken"))
                throw new NotSupportedException("Negotiation redirects are disabled.");
            if (response.ContainsKey("error")) throw new NegotiationRejectedException("Negotiation refused.");
            if (!response.TryGetValue("availableTransports", out var transports) || !(transports is object[] entries))
                throw new InvalidDataException("Missing availableTransports.");
            candidates = Priority.Skip(start).Where(kind =>
                (options.Transport == TransportType.Auto || options.Transport == kind) &&
                entries.OfType<Dictionary<string, object>>().Any(t =>
                    t.TryGetValue("transport", out var name) && Equals(name, kind.ToString()) &&
                    t.TryGetValue("transferFormats", out var formats) &&
                    formats is object[] values && values.Contains("Text"))).ToArray();
            if (candidates.Length == 0)
                throw new NotSupportedException("No compatible text transport advertised for " + options.Transport + ".");
            Kind = candidates[0];
            response.TryGetValue("connectionId", out var connectionId);
            Id = connectionId as string;
            if (string.IsNullOrEmpty(Id)) throw new InvalidDataException("Missing connection ID.");
            if (!response.TryGetValue("negotiateVersion", out var version) || Equals(version, 0)) return Id;
            if (!Equals(version, 1) || !response.TryGetValue("connectionToken", out var rawToken) ||
                !(rawToken is string token) || token.Length == 0)
                throw new InvalidDataException("Invalid negotiation response.");
            return token;
        }

        private async Task<string> Bearer(CancellationToken ct)
        {
            if (options.AccessTokenProvider == null) return options.AccessToken;
            var provider = options.AccessTokenProvider(ct);
            if (!provider.IsCompleted)
            {
                var expired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ct.Register(() => expired.TrySetResult(true)))
                {
                    if (await Task.WhenAny(provider, expired.Task).ConfigureAwait(false) != provider)
                    {
                        // A provider that ignores cancellation may fault after the attempt ends.
                        _ = provider.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                        ct.ThrowIfCancellationRequested();
                    }
                }
            }
            return await provider.ConfigureAwait(false);
        }

        private async Task<string> Negotiate(Uri hub, HttpClient http, IDictionary<string, string> headers,
            int start, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(hub, true)))
            {
                request.Content = new ByteArrayContent(Array.Empty<byte>());
                foreach (var header in headers) request.Headers.Add(header.Key, header.Value);
                using (var response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    if ((int)response.StatusCode / 100 == 3)
                        throw new NotSupportedException("HTTP redirects are disabled.");
                    if (!response.IsSuccessStatusCode)
                    {
                        int status = (int)response.StatusCode;
                        string message = "Negotiation HTTP status " + status;
                        if (status >= 400 && status < 500 && status != 408 && status != 429)
                            throw new NegotiationRejectedException(message);
                        throw new IOException(message);
                    }
                    var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return NegotiatedToken(json.Parse(body), start);
                }
            }
        }

        internal async Task Open(Uri hub, HttpClient http, CancellationToken lifetime)
        {
            int start = 0;
            while (true)
            {
                candidates = null;
                try
                {
                    await OpenAttempt(hub, http, start, lifetime).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (!lifetime.IsCancellationRequested && candidates?.Length > 1 &&
                    (ex is IOException || ex is HttpRequestException || ex is WebSocketException ||
                     ex is TimeoutException || ex is InvalidDataException))
                {
                    // A transport may have consumed the token and delivered a partial record.
                    // Retry only before establishment with a fresh negotiation and parser.
                    Dispose();
                    socket = null;
                    httpWire = null;
                    records = null;
                    framer = new MessageFramer(options.MaximumMessageSize);
                    start = Array.IndexOf(Priority, Kind) + 1;
                }
            }
        }

        private async Task OpenAttempt(Uri hub, HttpClient http, int start, CancellationToken lifetime)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime))
            {
                timeout.CancelAfter(options.ConnectTimeout);
                var ct = timeout.Token;
                string stage = "Connection";
                try
                {
                    var headers = new Dictionary<string, string>(options.Headers, StringComparer.OrdinalIgnoreCase);
                    var bearer = await Bearer(ct).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(bearer)) headers["Authorization"] = "Bearer " + bearer;
                    var token = options.SkipNegotiation ? null :
                        await Negotiate(hub, http, headers, start, ct).ConfigureAwait(false);
                    if (Kind == TransportType.WebSockets)
                    {
                        socket = new ClientWebSocket();
                        socket.Options.Cookies = options.Cookies;
                        if (options.Proxy != null) socket.Options.Proxy = options.Proxy;
                        if (options.Credentials != null) socket.Options.Credentials = options.Credentials;
                        foreach (var header in headers) socket.Options.SetRequestHeader(header.Key, header.Value);
                        await socket.ConnectAsync(Endpoint(hub, false, token), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        httpWire = new HttpTransport(http, Endpoint(hub, false, token, false),
                            headers, Kind, options, framer);
                        await httpWire.Open(ct).ConfigureAwait(false);
                    }
                    stage = "Handshake";
                    timeout.CancelAfter(options.HandshakeTimeout);
                    await Send(new { protocol = "json", version = 1 }, ct).ConfigureAwait(false);
                    json.Handshake(await Read(ct).ConfigureAwait(false));
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    lifetime.ThrowIfCancellationRequested();
                    throw new TimeoutException(stage + " timed out.");
                }
            }
        }

        // Preserve the iterator when a read contains the handshake and hub records.
        internal async Task<string> Read(CancellationToken ct)
        {
            if (httpWire != null) return await httpWire.Read(ct).ConfigureAwait(false);
            while (records == null || !records.MoveNext())
            {
                var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (part.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
                if (part.MessageType != WebSocketMessageType.Text) throw new InvalidDataException("Expected text.");
                records = framer.Feed(buffer, part.Count).GetEnumerator();
            }
            return records.Current;
        }

        internal async Task Send(object message, CancellationToken ct)
        {
            var bytes = json.Encode(message);
            await writer.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (httpWire != null) { await httpWire.Send(bytes, ct).ConfigureAwait(false); return; }
                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct)
                    .ConfigureAwait(false);
            }
            finally { writer.Release(); }
        }

        internal async Task Close()
        {
            using (var timeout = new CancellationTokenSource(options.CloseTimeout))
            {
                await writer.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    if (httpWire != null) await httpWire.Close(timeout.Token).ConfigureAwait(false);
                    else if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token)
                            .ConfigureAwait(false);
                }
                finally { writer.Release(); }
            }
        }

        public void Dispose()
        {
            socket?.Dispose();
            httpWire?.Dispose();
        }
    }
}
