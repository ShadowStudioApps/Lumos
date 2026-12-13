using System;
using System.Diagnostics;
using System.Management;
using System.Threading;
using System.Threading.Tasks;

namespace Prism
{
    // Detection only inspects process names. Only the confirmed Devices command
    // calls StopAsync, and it never changes a service's startup configuration.
    static class LConnect
    {
        const string Client = "L-Connect 3";

        public static bool IsRunning()
        {
            try
            {
                foreach (string name in new[] { Client, "L-Connect-Service", "L-Connect-Service-Watcher" })
                {
                    var processes = Process.GetProcessesByName(name);
                    foreach (var process in processes) process.Dispose();
                    if (processes.Length != 0) return true;
                }
            }
            catch (Exception ex) { Log.Problem("L-Connect detection", ex.Message); }
            return false;
        }

        public static async Task StopAsync()
        {
            using (var cancel = new CancellationTokenSource())
            {
                var token = cancel.Token;
                Task stop = Task.Run(delegate { Stop(token); });
                if (await Task.WhenAny(stop, Task.Delay(20000)) != stop)
                {
                    // WMI can outlive its provider timeout. Never advance to another
                    // stop request if that call eventually returns.
                    cancel.Cancel();
                    ObserveLateFailure(stop, "L-Connect 3 stop");
                    throw new TimeoutException("L-Connect 3 did not stop within 20 seconds.");
                }
                await stop;
            }
        }

        internal static async void ObserveLateFailure(Task operation, string name)
        {
            try { await operation.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Error(name + " failed after timeout", ex); }
        }

        static void Stop(CancellationToken token)
        {
            StopService("LConnectServiceWatcher", token);
            StopService("LConnectService", token);
            token.ThrowIfCancellationRequested();
            int session;
            using (var current = Process.GetCurrentProcess()) session = current.SessionId;
            var clients = Process.GetProcessesByName(Client);
            try
            {
                foreach (var client in clients)
                {
                    token.ThrowIfCancellationRequested();
                    if (client.HasExited || client.SessionId != session || client.MainWindowHandle == IntPtr.Zero) continue;
                    token.ThrowIfCancellationRequested();
                    try { client.CloseMainWindow(); }
                    catch (InvalidOperationException) { if (!client.HasExited) throw; }
                }
                // The desktop client may minimize to the tray instead of exiting.
                if (clients.Length != 0) Thread.Sleep(1500);
                foreach (var client in clients)
                {
                    token.ThrowIfCancellationRequested();
                    if (client.HasExited || client.SessionId != session) continue;
                    token.ThrowIfCancellationRequested();
                    try { client.Kill(); }
                    catch (InvalidOperationException) { if (!client.HasExited) throw; }
                    if (!client.WaitForExit(2000)) throw new TimeoutException("L-Connect 3 did not exit.");
                }
            }
            finally { foreach (var client in clients) client.Dispose(); }
        }

        static void StopService(string name, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                using (var service = new ManagementObject("Win32_Service.Name=\"" + name + "\""))
                {
                    service.Options.Timeout = TimeSpan.FromSeconds(3);
                    service.Get();
                    if ((string)service["State"] == "Stopped") return;
                    if ((string)service["State"] != "Stop Pending")
                    {
                        token.ThrowIfCancellationRequested();
                        var options = new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(3) };
                        using (var result = service.InvokeMethod("StopService", null, options))
                        {
                            uint code = Convert.ToUInt32(result["ReturnValue"]);
                            if (code != 0 && code != 6) // 6 = already stopped
                                throw new InvalidOperationException("Windows returned code " + code + ".");
                        }
                    }
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        service.Get();
                        if ((string)service["State"] == "Stopped") return;
                        Thread.Sleep(200);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                var error = ex as ManagementException;
                if (error != null && error.ErrorCode == ManagementStatus.NotFound) return;
                throw new InvalidOperationException("Could not stop " + name + ": " + ex.Message, ex);
            }
        }
    }
}
