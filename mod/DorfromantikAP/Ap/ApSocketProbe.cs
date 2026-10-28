using System;
using System.Net.Sockets;
using System.Threading;
using HarmonyLib;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Isolates *where* an Archipelago connection fails.
    ///
    /// A login timeout with no assembly-load error could be the network, the server, or
    /// the WebSocket implementation. Unity's Mono has historically shipped an incomplete
    /// System.Net.WebSockets.ClientWebSocket, which is what the client library uses, so
    /// this checks each layer separately:
    ///
    ///   1. Is a plain TCP connection possible at all?
    ///   2. Does the ClientWebSocket type even exist in this runtime?
    ///   3. Can it complete a handshake against the server?
    ///
    /// Whichever step fails first tells us whether to fix configuration, the runtime, or
    /// the library choice.
    /// </summary>
    [HarmonyPatch]
    internal static class ApSocketProbe
    {
        private static bool _probed;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
        private static void TileStack_Setup()
        {
            if (!Plugin.DebugDumps.Value) return;
            if (!ConnectionWindow.ConnectRequested) return;
            if (_probed) return;
            _probed = true;

            var host = Plugin.ApHost.Value;
            var port = Plugin.ApPort.Value;

            ProbeTcp(host, port);
            ProbeWebSocketType();
            ProbeThreadPool();
            ProbeAsyncContinuations();
            ProbeBackgroundReceive(host, port);
            ProbeWebSocketConnect(host, port);
        }

        /// <summary>
        /// Does an await inside a Task.Run'd async method actually resume?
        ///
        /// The earlier thread-pool probe only ran a synchronous delegate, which proves
        /// scheduling but not continuation. The client library's receive loop is
        /// Task.Run(PollingLoop) where PollingLoop awaits - and we now know it starts,
        /// throws nothing, and never delivers a packet. That is what an await which never
        /// resumes looks like.
        /// </summary>
        private static void ProbeAsyncContinuations()
        {
            try
            {
                var resumed = new ManualResetEventSlim(false);

                System.Threading.Tasks.Task.Run(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(50);
                    resumed.Set();
                });

                Plugin.Log.LogInfo(
                    resumed.Wait(TimeSpan.FromSeconds(5))
                        ? "[Probe] await inside Task.Run RESUMED."
                        : "[Probe] await inside Task.Run NEVER RESUMED - async continuations are broken here.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Probe] async continuation probe threw: {e.GetType().Name}: {e.Message}");
            }
        }

        /// <summary>
        /// Mimics the library's receive loop exactly: connect, then read from a
        /// Task.Run'd async method rather than by blocking. The earlier receive probe
        /// used a blocking Wait, which is a different code path.
        /// </summary>
        private static void ProbeBackgroundReceive(string host, int port)
        {
            try
            {
                var socket = new System.Net.WebSockets.ClientWebSocket();
                if (!socket.ConnectAsync(new Uri($"ws://{host}:{port}"), CancellationToken.None)
                        .Wait(TimeSpan.FromSeconds(8)))
                {
                    Plugin.Log.LogError("[Probe] (bg receive) connect timed out.");
                    return;
                }

                var got = new ManualResetEventSlim(false);
                var count = 0;

                System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        var buffer = new byte[1024];
                        var result = await socket.ReceiveAsync(
                            new ArraySegment<byte>(buffer), CancellationToken.None);
                        count = result.Count;
                        got.Set();
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogError($"[Probe] (bg receive) threw: {e.GetType().Name}: {e.Message}");
                        got.Set();
                    }
                });

                Plugin.Log.LogInfo(
                    got.Wait(TimeSpan.FromSeconds(10))
                        ? $"[Probe] (bg receive) awaited ReceiveAsync returned {count} bytes."
                        : "[Probe] (bg receive) awaited ReceiveAsync NEVER RETURNED - this is the bug.");

                socket.Abort();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Probe] (bg receive) setup threw: {e.GetType().Name}: {e.Message}");
            }
        }

        /// <summary>
        /// Runs the client library's own ConnectAsync, separately from login.
        ///
        /// TryConnectAndLogin folds two 4-second waits into one error message: first
        /// waiting for RoomInfo, then waiting for Connected. Both report "Connection timed
        /// out", so the message alone cannot say which half failed. A raw socket already
        /// connects and receives here, so this pins down whether the library's own
        /// connect works and it is login that stalls.
        /// </summary>
        private static void ProbeLibrarySocket(string host, int port)
        {
            Plugin.Log.LogInfo(
                $"[Probe] Main thread SynchronizationContext: " +
                $"{SynchronizationContext.Current?.GetType().FullName ?? "<null>"}");

            RunLibraryConnect(host, port, "main-thread");

            var done = new ManualResetEventSlim(false);
            var thread = new System.Threading.Thread(() =>
            {
                Plugin.Log.LogInfo(
                    $"[Probe] Worker thread SynchronizationContext: " +
                    $"{SynchronizationContext.Current?.GetType().FullName ?? "<null>"}");
                RunLibraryConnect(host, port, "worker-thread");
                done.Set();
            })
            {
                IsBackground = true,
                Name = "AP Probe",
            };

            thread.Start();
            done.Wait(TimeSpan.FromSeconds(25));
        }

        private static void RunLibraryConnect(string host, int port, string label)
        {
            try
            {
                var session = Archipelago.MultiClient.Net.ArchipelagoSessionFactory
                    .CreateSession(new Uri($"ws://{host}:{port}"));

                var connect = session.Socket.ConnectAsync();
                var completed = connect.Wait(TimeSpan.FromSeconds(10));

                Plugin.Log.LogInfo(
                    $"[Probe] ({label}) ConnectAsync completed={completed} " +
                    $"faulted={connect.IsFaulted} socketConnected={session.Socket.Connected}");

                if (connect.IsFaulted && connect.Exception != null)
                {
                    var deepest = (Exception)connect.Exception;
                    while (deepest.InnerException != null) deepest = deepest.InnerException;
                    Plugin.Log.LogError($"[Probe] ({label}) fault: {deepest.GetType().Name}: {deepest.Message}");
                }

                if (session.Socket.Connected) session.Socket.DisconnectAsync();
            }
            catch (Exception e)
            {
                var deepest = e;
                while (deepest.InnerException != null) deepest = deepest.InnerException;
                Plugin.Log.LogError(
                    $"[Probe] ({label}) threw: {e.GetType().Name}: {e.Message} " +
                    $"| innermost: {deepest.GetType().Name}: {deepest.Message}");
            }
        }

        /// <summary>
        /// The client library runs its receive and send loops via Task.Run. If this
        /// runtime's thread pool cannot schedule work, RoomInfo is never read and the
        /// login times out even though the socket is healthy.
        /// </summary>
        private static void ProbeThreadPool()
        {
            try
            {
                var signal = new ManualResetEventSlim(false);
                System.Threading.Tasks.Task.Run(() => signal.Set());

                Plugin.Log.LogInfo(
                    signal.Wait(TimeSpan.FromSeconds(5))
                        ? "[Probe] Task.Run scheduled OK."
                        : "[Probe] Task.Run NEVER RAN - thread pool is starved.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Probe] Task.Run threw: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void ProbeTcp(string host, int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var async = client.BeginConnect(host, port, null, null);
                    var ok = async.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                    if (ok && client.Connected)
                    {
                        client.EndConnect(async);
                        Plugin.Log.LogInfo($"[Probe] TCP to {host}:{port} OK.");
                    }
                    else
                    {
                        Plugin.Log.LogError($"[Probe] TCP to {host}:{port} FAILED (timeout).");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Probe] TCP threw: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void ProbeWebSocketType()
        {
            try
            {
                var type = Type.GetType("System.Net.WebSockets.ClientWebSocket, System", throwOnError: false)
                           ?? Type.GetType("System.Net.WebSockets.ClientWebSocket", throwOnError: false);

                if (type == null)
                {
                    Plugin.Log.LogError("[Probe] ClientWebSocket type NOT FOUND in this runtime.");
                    return;
                }

                Plugin.Log.LogInfo($"[Probe] ClientWebSocket found in '{type.Assembly.GetName().Name}'.");

                var instance = Activator.CreateInstance(type);
                Plugin.Log.LogInfo($"[Probe] ClientWebSocket instantiated: {instance != null}");
            }
            catch (Exception e)
            {
                var inner = e.InnerException != null ? $" -> {e.InnerException.GetType().Name}: {e.InnerException.Message}" : "";
                Plugin.Log.LogError($"[Probe] ClientWebSocket construction threw: {e.GetType().Name}: {e.Message}{inner}");
            }
        }

        private static void ProbeWebSocketConnect(string host, int port)
        {
            try
            {
                var socket = new System.Net.WebSockets.ClientWebSocket();
                var uri = new Uri($"ws://{host}:{port}");

                var task = socket.ConnectAsync(uri, CancellationToken.None);
                if (!task.Wait(TimeSpan.FromSeconds(8)))
                {
                    Plugin.Log.LogError("[Probe] ClientWebSocket handshake TIMED OUT after 8s.");
                    return;
                }

                Plugin.Log.LogInfo($"[Probe] ClientWebSocket handshake OK, state={socket.State}.");

                // The handshake succeeding proves nothing about receiving. Archipelago
                // sends RoomInfo immediately on connect, and the client library's 4-second
                // login timeout fires precisely when that message never arrives - so this
                // is the step that actually matters.
                var buffer = new byte[8192];
                var receive = socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer), CancellationToken.None);

                if (!receive.Wait(TimeSpan.FromSeconds(8)))
                {
                    Plugin.Log.LogError(
                        "[Probe] ReceiveAsync TIMED OUT - the socket connects but cannot read. " +
                        "This is what makes the client library report 'Connection timed out'.");
                }
                else
                {
                    var text = System.Text.Encoding.UTF8.GetString(buffer, 0, receive.Result.Count);
                    if (text.Length > 160) text = text.Substring(0, 160) + "...";
                    Plugin.Log.LogInfo($"[Probe] Received {receive.Result.Count} bytes: {text}");
                }

                socket.Abort();
            }
            catch (Exception e)
            {
                var deepest = e;
                while (deepest.InnerException != null) deepest = deepest.InnerException;
                Plugin.Log.LogError(
                    $"[Probe] ClientWebSocket connect threw: {e.GetType().Name}: {e.Message} " +
                    $"| innermost: {deepest.GetType().Name}: {deepest.Message}");
            }
        }
    }
}
