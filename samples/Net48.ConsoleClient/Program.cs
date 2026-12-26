using System;
using System.Threading.Tasks;
using SignalR.ProtocolBridge;

class Program
{
    static async Task Main(string[] args)
    {
        using (var connection = new HubConnection(args.Length == 0 ? "http://127.0.0.1:5088/hub" : args[0]))
        {
            var proxy = connection.CreateHubProxy("TestHub");
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (proxy.On<string>("Message", value => { received.TrySetResult(value); }))
            {
                await connection.Start();
                Console.WriteLine(await proxy.Invoke<string>("Echo", "Hello from net48"));
                await proxy.Invoke("Notify", "Notification received");
                if (await Task.WhenAny(received.Task, Task.Delay(5000)) != received.Task)
                    throw new TimeoutException();
                Console.WriteLine(await received.Task);
                await connection.StopAsync();
            }
        }
    }
}
