using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SignalR.ProtocolBridge
{
    // One worker per nonempty queue. A handler can await an invocation because
    // completion processing happens independently on the socket reader.
    internal sealed class Dispatch
    {
        private readonly Queue<Func<Task>> queue = new Queue<Func<Task>>();
        private readonly int limit;
        private readonly Action<Exception> error;
        private bool running;

        internal Dispatch(int limit, Action<Exception> error)
        {
            this.limit = limit;
            this.error = error;
        }

        internal bool Post(Func<Task> work)
        {
            lock (queue)
            {
                if (queue.Count >= limit) return false;
                queue.Enqueue(work);
                if (!running)
                {
                    running = true;
                    Task.Run(Drain);
                }
                return true;
            }
        }

        private async Task Drain()
        {
            while (true)
            {
                Func<Task> work;
                lock (queue)
                {
                    if (queue.Count == 0) { running = false; return; }
                    work = queue.Dequeue();
                }
                try { await work().ConfigureAwait(false); }
                catch (Exception ex) { error?.Invoke(ex); }
            }
        }
    }

    internal sealed class Callbacks
    {
        private sealed class Subscription : IDisposable
        {
            internal string Name;
            internal Type[] Types;
            internal Func<object[], Task> Handler;
            internal Action Remove;
            public void Dispose() => Interlocked.Exchange(ref Remove, null)?.Invoke();
        }

        private readonly List<Subscription> handlers = new List<Subscription>();
        private readonly Dispatch dispatch;
        private readonly Json json;

        internal Callbacks(Json json, int capacity, Action<Exception> error)
        {
            dispatch = new Dispatch(capacity, error);
            this.json = json;
        }

        internal IDisposable Add(string name, Type[] types, Func<object[], Task> handler)
        {
            var sub = new Subscription { Name = name, Types = types, Handler = handler };
            sub.Remove = () => { lock (handlers) handlers.Remove(sub); };
            lock (handlers) handlers.Add(sub);
            return sub;
        }

        internal void Deliver(string name, object[] args)
        {
            Subscription[] snapshot;
            lock (handlers) snapshot = handlers.Where(h =>
                string.Equals(name, h.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var sub in snapshot)
            {
                if (!dispatch.Post(() =>
                {
                    if (sub.Types.Length != args.Length) throw new ArgumentException("Callback argument count.");
                    return sub.Handler(args.Select((a, i) => json.ConvertValue(a, sub.Types[i])).ToArray());
                })) throw new InvalidOperationException("Callback queue full.");
            }
        }
    }

    internal sealed class Pending
    {
        private readonly Dictionary<string, TaskCompletionSource<object>> calls =
            new Dictionary<string, TaskCompletionSource<object>>();
        private bool closed;
        internal Task<object> Add(string id, int limit)
        {
            lock (calls)
            {
                if (closed) throw new InvalidOperationException("Disconnected.");
                if (calls.Count >= limit) throw new InvalidOperationException("Too many pending calls.");
                var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                calls.Add(id, completion);
                return completion.Task;
            }
        }

        internal bool Finish(string id, object result = null, Exception error = null)
        {
            lock (calls)
            {
                if (!calls.TryGetValue(id, out var call)) return false;
                calls.Remove(id);
                if (error is OperationCanceledException) call.TrySetCanceled();
                else if (error != null) call.TrySetException(error);
                else call.TrySetResult(result);
                return true;
            }
        }

        internal void Close()
        {
            lock (calls)
            {
                closed = true;
                foreach (var call in calls.Values)
                    call.TrySetException(new InvalidOperationException("Connection terminated."));
                calls.Clear();
            }
        }
    }
}
