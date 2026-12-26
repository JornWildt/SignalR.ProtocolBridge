using System;
using System.Threading;
using System.Threading.Tasks;

namespace SignalR.ProtocolBridge
{
    public sealed class HubProxy
    {
        private readonly HubConnection connection;
        internal HubProxy(HubConnection connection) { this.connection = connection; }

        public IDisposable On(string methodName, Action handler) =>
            connection.Subscribe(methodName, Type.EmptyTypes, a => { handler(); return Task.CompletedTask; });

        public IDisposable On(string methodName, Func<Task> handler) =>
            connection.Subscribe(methodName, Type.EmptyTypes, a => handler());

        public IDisposable On<T1>(string methodName, Action<T1> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1) }, a => { handler((T1)a[0]); return Task.CompletedTask; });

        public IDisposable On<T1>(string methodName, Func<T1, Task> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1) }, a => handler((T1)a[0]));

        public IDisposable On<T1, T2>(string methodName, Action<T1, T2> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1), typeof(T2) }, a => { handler((T1)a[0], (T2)a[1]); return Task.CompletedTask; });

        public IDisposable On<T1, T2>(string methodName, Func<T1, T2, Task> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1), typeof(T2) }, a => handler((T1)a[0], (T2)a[1]));

        public IDisposable On<T1, T2, T3>(string methodName, Action<T1, T2, T3> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1), typeof(T2), typeof(T3) }, a => { handler((T1)a[0], (T2)a[1], (T3)a[2]); return Task.CompletedTask; });

        public IDisposable On<T1, T2, T3>(string methodName, Func<T1, T2, T3, Task> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1), typeof(T2), typeof(T3) }, a => handler((T1)a[0], (T2)a[1], (T3)a[2]));

        public IDisposable On<T1, T2, T3, T4>(string methodName, Action<T1, T2, T3, T4> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4) }, a => { handler((T1)a[0], (T2)a[1], (T3)a[2], (T4)a[3]); return Task.CompletedTask; });

        public IDisposable On<T1, T2, T3, T4>(string methodName, Func<T1, T2, T3, T4, Task> handler) =>
            connection.Subscribe(methodName, new[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4) }, a => handler((T1)a[0], (T2)a[1], (T3)a[2], (T4)a[3]));

        public Task Invoke(string methodName, params object[] args) =>
            Invoke(methodName, CancellationToken.None, args);

        public Task<T> Invoke<T>(string methodName, params object[] args) =>
            Invoke<T>(methodName, CancellationToken.None, args);

        public Task Invoke(string methodName, CancellationToken cancellationToken, params object[] args) =>
            connection.Invoke(methodName, args, cancellationToken);

        public async Task<T> Invoke<T>(string methodName, CancellationToken cancellationToken, params object[] args)
        {
            var result = await connection.Invoke(methodName, args, cancellationToken).ConfigureAwait(false);
            return (T)connection.Json.ConvertValue(result, typeof(T));
        }

        public Task SendAsync(string methodName, params object[] args) =>
            connection.Send(methodName, args);
    }
}
