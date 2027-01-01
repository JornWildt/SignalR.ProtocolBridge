using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SignalR.ProtocolBridge
{
    public sealed class HubConnection : IDisposable
    {
        private readonly object gate = new object();
        private readonly Uri hub;
        private readonly HubConnectionOptions options;
        private readonly HttpClient http;
        private readonly Callbacks callbacks;
        private readonly Dispatch events;
        private CancellationTokenSource lifetime;
        private Task worker = Task.CompletedTask;
        private TaskCompletionSource<bool> ready;
        private Session active;
        private bool disposed;
        private bool stopping;
        private ConnectionState state;
        internal readonly Json Json;

        public event Action<ConnectionState, ConnectionState> StateChanged;
        public event Action<Exception> Closed;
        public event Action<Exception> Reconnecting;
        public event Action<string> Reconnected;
        public event Action<Exception> Error;
        public ConnectionState State { get { lock (gate) return state; } }
        public string ConnectionId { get { lock (gate) return active?.Wire.Id; } }
        public TransportType? ActiveTransport { get { lock (gate) return active?.Wire.Kind; } }

        public HubConnection(string url, HubConnectionOptions options = null)
        {
            this.options = options = (options ?? new HubConnectionOptions()).Snapshot();
            hub = options.BaseAddress == null ? new Uri(url, UriKind.Absolute) : new Uri(options.BaseAddress, url);
            if ((hub.Scheme != "https" && hub.Scheme != "http") || hub.Fragment.Length != 0 || hub.UserInfo.Length != 0)
                throw new ArgumentException("Expected an HTTP(S) hub URL without credentials or fragment.", nameof(url));
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                MaxConnectionsPerServer = 8,
                CookieContainer = options.Cookies,
                Credentials = options.Credentials
            };
            if (options.Proxy != null) handler.Proxy = options.Proxy;
            http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = 1024 * 1024 };
            Json = new Json(options);
            events = new Dispatch(options.QueueCapacity, null);
            callbacks = new Callbacks(Json, options.QueueCapacity, Report);
        }

        public HubProxy CreateHubProxy(string hubName)
        {
            if (string.IsNullOrWhiteSpace(hubName)) throw new ArgumentException(nameof(hubName));
            return new HubProxy(this);
        }

        private void Notify(Action action) => events.Post(() => { action(); return Task.CompletedTask; });

        private void Log(string message, BridgeLogLevel level = BridgeLogLevel.Information)
        {
            if (options.Logger != null) Notify(() => options.Logger.Log(level, message, null));
        }

        private void Report(Exception error)
        {
            Log("Bridge operation failed (" + error.GetType().Name + ").", BridgeLogLevel.Error);
            Notify(() => Error?.Invoke(error));
        }

        private void Transition(ConnectionState next)
        {
            var previous = state;
            state = next;
            Log(previous + " -> " + next);
            Notify(() => StateChanged?.Invoke(previous, next));
        }

        public Task Start() => StartAsync();

        public Task StartAsync()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(HubConnection));
                if (stopping || state == ConnectionState.Reconnecting)
                    throw new InvalidOperationException("Connection changing state.");
                if (state != ConnectionState.Disconnected) return ready.Task;
                lifetime = new CancellationTokenSource();
                ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Transition(ConnectionState.Connecting);
                worker = Task.Run(() => Run(lifetime.Token, ready));
                return ready.Task;
            }
        }

        private async Task Run(CancellationToken stop, TaskCompletionSource<bool> started)
        {
            Exception failure = null;
            bool established = false;
            long attempts = 0;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (established || failure != null)
                    {
                        if (!options.TryGetRetryDelay(established, attempts, out var delay)) break;
                        lock (gate)
                        {
                            if (stopping) break;
                            if (established && state != ConnectionState.Reconnecting)
                            {
                                Transition(ConnectionState.Reconnecting);
                                var cause = failure;
                                Notify(() => Reconnecting?.Invoke(cause));
                            }
                        }
                        Log((established ? "Reconnect attempt " : "Startup retry ") + (++attempts));
                        await Task.Delay(delay, stop).ConfigureAwait(false);
                    }

                    var session = new Session(options, Json, callbacks);
                    bool retry;
                    try
                    {
                        await session.Wire.Open(hub, http, stop).ConfigureAwait(false);
                        lock (gate)
                        {
                            if (stopping) break;
                            stop.ThrowIfCancellationRequested();
                            active = session;
                            Transition(ConnectionState.Connected);
                            if (established) Notify(() => Reconnected?.Invoke(session.Wire.Id));
                            established = true;
                            attempts = 0;
                            failure = null;
                            started.TrySetResult(true);
                        }
                        retry = await session.Run(stop).ConfigureAwait(false);
                        failure = session.CloseError;
                    }
                    catch (Exception ex)
                    {
                        if (stop.IsCancellationRequested) break;
                        failure = ex;
                        // Preserve the original finite reconnect policy. Avoid repeatedly
                        // submitting rejected credentials when retries can run forever.
                        retry = !(ex is NotSupportedException);
                        if (!established || options.RepeatLastReconnectDelay)
                            retry = retry && !(ex is ArgumentException) && !(ex is System.IO.InvalidDataException)
                                && !(ex is NegotiationRejectedException);
                        Log("Connection, handshake or protocol failure.", BridgeLogLevel.Warning);
                    }
                    finally
                    {
                        lock (gate) active = null;
                        session.Dispose();
                    }
                    if (failure != null) Report(failure);
                    if (!retry) break;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { failure = ex; Report(ex); }
            finally
            {
                lock (gate)
                {
                    if (stopping) failure = null;
                    if (failure == null) started.TrySetCanceled();
                    else started.TrySetException(failure);
                    Transition(ConnectionState.Disconnected);
                    stopping = false;
                    lifetime.Dispose();
                    lifetime = null;
                    if (disposed) http.Dispose();
                    Notify(() => Closed?.Invoke(failure));
                }
            }
        }

        public void Stop() => _ = StopAsync();

        public Task StopAsync()
        {
            CancellationTokenSource source;
            Task done;
            lock (gate)
            {
                if (lifetime == null || stopping) return worker;
                stopping = true;
                source = lifetime;
                done = worker;
            }
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
            return done;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                if (lifetime == null) http.Dispose();
            }
            Stop();
        }

        private Session Current()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(HubConnection));
                if (active == null || stopping) throw new InvalidOperationException("Not connected.");
                return active;
            }
        }

        internal IDisposable Subscribe(string name, Type[] types, Func<object[], Task> handler) =>
            callbacks.Add(name, types, handler);

        internal async Task<object> Invoke(string method, object[] args, CancellationToken ct)
        {
            try { return await Current().Invoke(method, args ?? new object[] { null }, ct).ConfigureAwait(false); }
            catch (Exception) { Log("Invocation failed.", BridgeLogLevel.Warning); throw; }
        }

        internal Task Send(string method, object[] args) => Current().Send(method, args ?? new object[] { null });
    }
}
