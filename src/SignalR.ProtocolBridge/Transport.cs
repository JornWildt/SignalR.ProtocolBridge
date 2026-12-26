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
    internal sealed class Transport : IDisposable
    {
        private readonly HubConnectionOptions options;
        private readonly Json json;
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly SemaphoreSlim writer = new SemaphoreSlim(1);
        private readonly MessageFramer framer;
        private readonly byte[] buffer = new byte[8192];
        private IEnumerator<string> records;
        internal string Id { get; private set; }

        internal Transport(HubConnectionOptions options, Json json)
        {
            this.options = options;
            this.json = json;
            framer = new MessageFramer(options.MaximumMessageSize);
        }

        internal static Uri Endpoint(Uri hub, bool negotiate, string token = null)
        {
            var uri = new UriBuilder(hub);
            string query = hub.Query.TrimStart('?');
            if (negotiate) uri.Path = uri.Path.TrimEnd('/') + "/negotiate";
            else uri.Scheme = hub.Scheme == "https" ? "wss" : "ws";
            string extra = negotiate ? "negotiateVersion=1" :
                token == null ? "" : "id=" + Uri.EscapeDataString(token);
            uri.Query = string.Join("&", new[] { query, extra }.Where(s => s.Length > 0));
            return uri.Uri;
        }

        internal string NegotiatedToken(Dictionary<string, object> response)
        {
            if (response.ContainsKey("url") || response.ContainsKey("accessToken"))
                throw new NotSupportedException("Negotiation redirects are disabled.");
            if (response.ContainsKey("error")) throw new IOException("Negotiation refused.");
            if (!(response.TryGetValue("availableTransports", out var transports) &&
                transports is object[] entries && entries.OfType<Dictionary<string, object>>().Any(t =>
                    t.TryGetValue("transport", out var name) && Equals(name, "WebSockets") &&
                    t.TryGetValue("transferFormats", out var formats) &&
                    formats is object[] values && values.Contains("Text"))))
                throw new NotSupportedException("Server does not offer text WebSockets.");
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

        internal async Task Open(Uri hub, HttpClient http, CancellationToken lifetime)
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
                    string token = null;
                    if (!options.SkipNegotiation)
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
                                    throw new IOException("Negotiation HTTP status " + (int)response.StatusCode);
                                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                token = NegotiatedToken(json.Parse(body));
                            }
                        }
                    }
                    socket.Options.Cookies = options.Cookies;
                    if (options.Proxy != null) socket.Options.Proxy = options.Proxy;
                    if (options.Credentials != null) socket.Options.Credentials = options.Credentials;
                    foreach (var header in headers) socket.Options.SetRequestHeader(header.Key, header.Value);
                    await socket.ConnectAsync(Endpoint(hub, false, token), ct).ConfigureAwait(false);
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
                    if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token)
                            .ConfigureAwait(false);
                }
                finally { writer.Release(); }
            }
        }

        public void Dispose() => socket.Dispose();
    }
}
