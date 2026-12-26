using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SignalR.ProtocolBridge
{
    // Parse SSE envelopes before handing the data bytes to the SignalR framer.
    internal sealed class EventStream
    {
        private readonly MemoryStream line = new MemoryStream();
        private readonly MemoryStream data = new MemoryStream();
        private readonly int limit;
        private bool cr;
        private bool first = true;
        private bool hasData;

        internal EventStream(int limit) { this.limit = limit; }

        internal IEnumerable<byte[]> Feed(byte[] buffer, int count)
        {
            for (int i = 0; i < count; i++)
            {
                byte b = buffer[i];
                bool skip = cr && b == 10;
                cr = b == 13;
                if (skip) continue;
                if (!cr && b != 10)
                {
                    if (line.Length >= limit + 16L) throw new InvalidDataException("SSE line too large.");
                    line.WriteByte(b);
                    continue;
                }
                var bytes = line.GetBuffer();
                int n = (int)line.Length;
                line.SetLength(0);
                int p = first && n >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191 ? 3 : 0;
                first = false;
                if (p == n)
                {
                    if (hasData) yield return data.ToArray();
                    data.SetLength(0);
                    hasData = false;
                }
                else if (n - p >= 4 && bytes[p] == 'd' && bytes[p+1] == 'a' &&
                    bytes[p+2] == 't' && bytes[p+3] == 'a' && (n == p+4 || bytes[p+4] == ':'))
                {
                    p = Math.Min(n, p + 5);
                    if (p < n && bytes[p] == ' ') p++;
                    if (hasData) data.WriteByte(10);
                    if (data.Length + n - p > limit + 1L) throw new InvalidDataException("SSE event too large.");
                    data.Write(bytes, p, n - p);
                    hasData = true;
                }
            }
        }
    }

    internal sealed class HttpTransport : IDisposable
    {
        private readonly HttpClient client;
        private readonly Uri endpoint;
        private readonly IDictionary<string, string> headers;
        private readonly EventStream events;
        private readonly TimeSpan pollTimeout;
        private readonly byte[] buffer = new byte[8192];
        private readonly MessageFramer framer;
        private HttpResponseMessage response;
        private Stream stream;
        private IEnumerator<string> records;
        private CancellationTokenSource poll;

        internal HttpTransport(HttpClient client, Uri endpoint, IDictionary<string, string> headers,
            TransportType kind, HubConnectionOptions options, MessageFramer framer)
        {
            this.client = client;
            this.endpoint = endpoint;
            this.headers = headers;
            this.framer = framer;
            pollTimeout = options.PollTimeout;
            if (kind == TransportType.ServerSentEvents) events = new EventStream(options.MaximumMessageSize);
        }

        private HttpRequestMessage Request(HttpMethod method)
        {
            var request = new HttpRequestMessage(method, endpoint);
            foreach (var header in headers) request.Headers.Add(header.Key, header.Value);
            request.Headers.Accept.Clear();
            if (method == HttpMethod.Get)
            {
                request.Headers.Accept.ParseAdd(events == null ? "*/*" : "text/event-stream");
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            }
            return request;
        }

        internal async Task Open(CancellationToken ct)
        {
            using (var request = Request(HttpMethod.Get))
            {
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NoContent) throw new EndOfStreamException();
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new IOException("Transport GET failed with HTTP " + (int)response.StatusCode);
                if (events != null && !string.Equals(response.Content.Headers.ContentType?.MediaType,
                    "text/event-stream", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expected an SSE response.");
                stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            }
        }

        private IEnumerable<string> Decode(int count)
        {
            if (events == null) return framer.Feed(buffer, count);
            return DecodeEvents(count);
        }

        private IEnumerable<string> DecodeEvents(int count)
        {
            foreach (var data in events.Feed(buffer, count))
                foreach (var record in framer.Feed(data, data.Length))
                    yield return record;
        }

        internal async Task<string> Read(CancellationToken ct)
        {
            while (records == null || !records.MoveNext())
            {
                ct.ThrowIfCancellationRequested();
                if (stream == null)
                {
                    poll = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    poll.CancelAfter(pollTimeout);
                    await Open(poll.Token).ConfigureAwait(false);
                }
                int count;
                // Framework network streams may ignore cancellation after headers arrive.
                using (ct.Register(stream.Dispose))
                using (poll == null ? default(CancellationTokenRegistration) : poll.Token.Register(stream.Dispose))
                    count = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                if (count == 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (events != null) throw new EndOfStreamException();
                    if (poll != null && poll.IsCancellationRequested) throw new TimeoutException("Poll expired.");
                    DisposeResponse();
                    continue;
                }
                records = Decode(count).GetEnumerator();
            }
            return records.Current;
        }

        internal async Task Send(byte[] bytes, CancellationToken ct)
        {
            using (var request = Request(HttpMethod.Post))
            {
                request.Content = new ByteArrayContent(bytes);
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
                using (var result = await client.SendAsync(request, ct).ConfigureAwait(false))
                    if (result.StatusCode != HttpStatusCode.OK)
                        throw new IOException("Transport POST failed with HTTP " + (int)result.StatusCode);
            }
        }

        internal async Task Close(CancellationToken ct)
        {
            if (events != null) return;
            using (var request = Request(HttpMethod.Delete))
            using (var result = await client.SendAsync(request, ct).ConfigureAwait(false))
                result.EnsureSuccessStatusCode();
        }

        private void DisposeResponse()
        {
            response?.Dispose();
            response = null;
            stream = null;
            poll?.Dispose();
            poll = null;
        }

        public void Dispose() => DisposeResponse();
    }
}
