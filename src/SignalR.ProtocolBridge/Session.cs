using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SignalR.ProtocolBridge
{
    // All mutable transport state belongs to exactly one connection attempt.
    internal sealed class Session : IDisposable
    {
        private readonly HubConnectionOptions options;
        private readonly Json json;
        private readonly Callbacks callbacks;
        private readonly Pending pending = new Pending();
        private readonly CancellationTokenSource end = new CancellationTokenSource();
        private readonly CancellationToken token;
        private readonly SemaphoreSlim capacity;
        internal readonly Transport Wire;
        private long nextId;
        private int sending;

        internal Session(HubConnectionOptions options, Json json, Callbacks callbacks)
        {
            this.options = options;
            this.json = json;
            this.callbacks = callbacks;
            Wire = new Transport(options, json);
            token = end.Token;
            capacity = new SemaphoreSlim(options.QueueCapacity);
        }

        internal async Task Send(string target, object[] args)
        {
            if (Interlocked.Increment(ref sending) > options.QueueCapacity)
            {
                Interlocked.Decrement(ref sending);
                throw new InvalidOperationException("Send queue full.");
            }
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(options.InvocationTimeout);
                    await Wire.Send(new { type = 1, target, arguments = json.Normalize(args) }, deadline.Token)
                        .ConfigureAwait(false);
                }
            }
            finally { Interlocked.Decrement(ref sending); }
        }

        internal async Task<object> Invoke(string target, object[] args, CancellationToken caller)
        {
            caller.ThrowIfCancellationRequested();
            string invocationId = Interlocked.Increment(ref nextId).ToString();
            var arguments = json.Normalize(args);
            var result = pending.Add(invocationId, options.QueueCapacity);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, caller))
            {
                deadline.CancelAfter(options.InvocationTimeout);
                try
                {
                    await Wire.Send(new { type = 1, invocationId, target, arguments }, deadline.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    pending.Finish(invocationId, error: deadline.IsCancellationRequested && !caller.IsCancellationRequested
                        && !token.IsCancellationRequested ? new TimeoutException("Invocation timed out.") : ex);
                }
                using (deadline.Token.Register(() =>
                {
                    Exception error = caller.IsCancellationRequested ? (Exception)new OperationCanceledException()
                        : new TimeoutException("Invocation timed out.");
                    if (pending.Finish(invocationId, error: error)) _ = Cancel(invocationId);
                }))
                    return await result.ConfigureAwait(false);
            }
        }

        private async Task Cancel(string invocationId)
        {
            if (!await capacity.WaitAsync(0).ConfigureAwait(false)) return;
            try { await Wire.Send(new { type = 5, invocationId }, token).ConfigureAwait(false); }
            catch (Exception) { /* Cancellation is best effort. */ }
            finally { capacity.Release(); }
        }

        private async Task Ping()
        {
            while (true)
            {
                await Task.Delay(options.KeepAliveInterval, token).ConfigureAwait(false);
                await Wire.Send(new { type = 6 }, token).ConfigureAwait(false);
            }
        }

        private async Task<bool> Receive()
        {
            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                while (true)
                {
                    if (Wire.Kind != TransportType.LongPolling) idle.CancelAfter(options.ServerTimeout);
                    string record;
                    try { record = await Wire.Read(idle.Token).ConfigureAwait(false); }
                    catch (Exception) when (idle.IsCancellationRequested && !token.IsCancellationRequested)
                    {
                        throw new TimeoutException("Server timed out.");
                    }
                    var message = json.Parse(record);
                    if (!message.TryGetValue("type", out var kind) || !(kind is int type))
                        throw new InvalidDataException("Missing message type.");
                    message.TryGetValue("invocationId", out var id);
                    message.TryGetValue("error", out var error);
                    switch (type)
                    {
                        case 1:
                            callbacks.Deliver((string)message["target"], (object[])message["arguments"]);
                            if (id != null)
                                await Wire.Send(new { type = 3, invocationId = id,
                                    error = "Client results are unsupported." }, idle.Token).ConfigureAwait(false);
                            break;
                        case 3:
                            message.TryGetValue("result", out var result);
                            pending.Finish((string)id, result, error == null ? null : new HubException((string)error));
                            break;
                        case 6: break;
                        case 7:
                            CloseError = error == null ? null : new HubException((string)error);
                            return message.TryGetValue("allowReconnect", out var allow) && Equals(allow, true);
                    }
                }
            }
        }

        internal Exception CloseError { get; private set; }

        internal async Task<bool> Run(CancellationToken stop)
        {
            var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (stop.Register(() => stopped.TrySetResult(false)))
            {
                var reader = Receive();
                var ping = Ping();
                try
                {
                    var first = await Task.WhenAny(reader, ping, stopped.Task).ConfigureAwait(false);
                    if (first == ping) await ping.ConfigureAwait(false);
                    if (first == reader) return await reader.ConfigureAwait(false);
                    return false;
                }
                finally
                {
                    pending.Close();
                    try { await Wire.Close().ConfigureAwait(false); }
                    catch (Exception) { }
                    end.Cancel();
                    try { await ping.ConfigureAwait(false); } catch (Exception) { }
                    try { await reader.ConfigureAwait(false); } catch (Exception) { }
                }
            }
        }

        public void Dispose()
        {
            pending.Close();
            end.Cancel();
            Wire.Dispose();
            end.Dispose();
        }
    }
}
