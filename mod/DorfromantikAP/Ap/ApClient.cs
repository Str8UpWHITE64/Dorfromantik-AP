using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Models;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Owns the Archipelago connection.
    ///
    /// Everything the library raises - item receipts, messages, disconnects - arrives on
    /// background threads, and Unity objects may only be touched on the main thread. So
    /// nothing here calls into the game directly: received items are queued, and
    /// <see cref="Pump"/> drains that queue from the main thread.
    ///
    /// The main-thread tick comes from Harmony patches on game Updates (see ApRuntime).
    /// This plugin's own MonoBehaviour never ticks in Dorfromantik (the host GameObject is
    /// destroyed during startup).
    /// </summary>
    internal static class ApClient
    {
        internal const string GameName = "Dorfromantik";

        /// <summary>
        /// The session in use. Null after a failed attempt or a disconnect. Written by the
        /// connect thread and the main thread, read by the library's threads as well.
        /// </summary>
        private static volatile ArchipelagoSession _session;

        /// <summary>A received item, with the session that delivered it.</summary>
        private struct QueuedItem
        {
            internal readonly ArchipelagoSession Session;
            internal readonly ItemInfo Item;
            internal QueuedItem(ArchipelagoSession session, ItemInfo item) { Session = session; Item = item; }
        }

        private static readonly ConcurrentQueue<QueuedItem> PendingItems = new ConcurrentQueue<QueuedItem>();
        private static readonly ConcurrentQueue<string> PendingLog = new ConcurrentQueue<string>();

        internal struct Toast
        {
            internal readonly string Kind;
            internal readonly string Text;
            internal readonly string Item, Class;
            internal Toast(string kind, string text, string item = null, string cls = null) { Kind = kind; Text = text; Item = item; Class = cls; }
        }

        private static readonly ConcurrentQueue<Toast> PendingToasts = new ConcurrentQueue<Toast>();

        /// <summary>Unscaled time of the last completed login; items arriving just after are history.</summary>
        internal static float ConnectedAt = float.MaxValue;

        /// <summary>
        /// Position in the server's received-item history of the item being handled: 0 for the
        /// first item of a connection, counting up. The history replays from 0 every time.
        /// </summary>
        internal static int ItemIndex;

        internal static volatile bool IsConnected;
        internal static volatile bool IsConnecting;

        /// <summary>
        /// Why the last connection attempt failed, in words a player can act on. Null while
        /// connected or before any failure. Short enough for the one-line status strip.
        /// </summary>
        internal static volatile string FailureShort;

        /// <summary>The same failure with the full instructions, for the pop-up.</summary>
        private static volatile string _failureLong;

        /// <summary>True when the failure means the server could not be reached at all.</summary>
        internal static volatile bool FailureUnreachable;

        /// <summary>How many attempts in a row have failed. Drives the retry back-off.</summary>
        internal static volatile int ConsecutiveFailures;

        /// <summary>True once a login has succeeded this session (so a drop is a reconnect).</summary>
        internal static volatile bool HadConnection;

        private static int _failureSerial;
        private static int _failureSerialShown;
        private static string _lastFailureToast;

        /// <summary>Set when the connection dropped after being up; shown once as a pop-up.</summary>
        private static volatile bool _droppedNotice;

        /// <summary>Set when the seed's apworld and this mod are different versions. Main thread.</summary>
        internal static string VersionWarning;

        internal const string ConfigHint = @"BepInEx\config\DorfromantikAP.cfg";

        /// <summary>Set by the connect thread, consumed once by the main thread in Pump.</summary>
        internal static volatile bool JustConnected;

        internal static Dictionary<string, object> SlotData { get; private set; } = new Dictionary<string, object>();

        /// <summary>The room's seed, used to keep each multiworld's saves and progress apart.</summary>
        internal static string SeedName { get; private set; }

        /// <summary>Raised on the main thread once per received item.</summary>
        internal static event Action<string> OnItemReceived;

        /// <summary>Raised on the main thread when a connection has finished handshaking.</summary>
        internal static event Action OnConnected;

        /// <summary>
        /// Starts connecting on a background thread and returns immediately.
        ///
        /// TryConnectAndLogin blocks while it waits for the server, and its internal
        /// continuations capture Unity's SynchronizationContext - so calling it from the
        /// main thread deadlocks: the continuation needs the main thread, which is parked
        /// inside the call. The symptom is a login that always ends in "Connection timed
        /// out" even though the socket and server are healthy.
        /// </summary>
        private static bool _tracingExceptions;

        /// <summary>
        /// Logs exceptions even when nothing observes them.
        ///
        /// The client library starts its receive loop with a fire-and-forget
        /// Task.Run(PollingLoop). If that loop throws, the task is discarded, no handler
        /// runs, and the only visible symptom is that packets never arrive - which is
        /// exactly what we see. First-chance tracing catches the throw itself, before
        /// anyone has a chance to swallow it.
        /// </summary>
        private static void StartExceptionTracing()
        {
            if (_tracingExceptions) return;
            _tracingExceptions = true;

            AppDomain.CurrentDomain.FirstChanceException += (sender, args) =>
            {
                try
                {
                    var e = args.Exception;
                    var stack = e.StackTrace ?? "";

                    // Only what could plausibly be the client's receive path; the game
                    // throws and handles plenty of its own exceptions every frame.
                    if (!stack.Contains("Archipelago") && !stack.Contains("Newtonsoft")
                        && !stack.Contains("WebSocket") && !stack.Contains("PollingLoop"))
                    {
                        return;
                    }

                    var first = stack.Split('\n');
                    PendingLog.Enqueue(
                        $"EXCEPTION {e.GetType().Name}: {e.Message} @ " +
                        $"{(first.Length > 0 ? first[0].Trim() : "?")}");
                    ApLog.Debug("error", $"First-chance exception in the client: {e.GetType().Name}: {e.Message}");
                }
                catch
                {
                    // never let tracing throw
                }
            };
        }

        internal static void BeginConnect(string host, int port, string slot, string password, bool? forcedTls)
        {
            if (IsConnected || IsConnecting) return;

            if (Plugin.ApTraceExceptions.Value) StartExceptionTracing();

            IsConnecting = true;

            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    // Try both schemes rather than making the player know which: an
                    // Archipelago server is ws on localhost and wss on archipelago.gg, and
                    // the wrong one looks like a timeout. Only "could not reach it" moves on
                    // to the other scheme; a server that answered and refused the login is
                    // the real answer.
                    var schemes = new List<bool>(SchemesToTry(host, forcedTls));
                    for (var i = 0; i < schemes.Count; i++)
                    {
                        _reachedServer = false;
                        var last = i == schemes.Count - 1;
                        if (ConnectBlocking(host, port, slot, password, schemes[i], last) || IsConnected) break;
                        if (_reachedServer) break;
                        PendingLog.Enqueue($"{(schemes[i] ? "wss" : "ws")} did not connect; trying the other scheme.");
                    }
                }
                finally
                {
                    IsConnecting = false;
                }
            })
            {
                IsBackground = true,
                Name = "Dorfromantik AP Connect",
            };

            thread.Start();
        }

        private static volatile bool _reachedServer;

        /// <summary>
        /// Which schemes to attempt, best guess first: plain ws for a server on this machine,
        /// wss for anything else. A forced scheme (UseTls = ws or wss) is the only one tried.
        /// </summary>
        private static IEnumerable<bool> SchemesToTry(string host, bool? forced)
        {
            if (forced.HasValue)
            {
                yield return forced.Value;
                yield break;
            }

            var local = string.IsNullOrEmpty(host)
                        || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                        || host.StartsWith("127.")
                        || host.Equals("::1", StringComparison.Ordinal);

            yield return !local;
            yield return local;
        }

        internal enum Tone { Plain, Busy, Good, Bad }

        /// <summary>
        /// The one-line connection state, in the same words for the connection window and the
        /// bottom-left strip.
        /// </summary>
        internal static string StatusWords(out Tone tone)
        {
            tone = Tone.Plain;
            if (IsConnected) { tone = Tone.Good; return "Connected"; }

            var failure = FailureShort;
            if (failure != null)
            {
                tone = Tone.Bad;
                if (HadConnection && FailureUnreachable) { tone = Tone.Busy; return "AP reconnecting..."; }
                return failure;
            }
            if (HadConnection) { tone = Tone.Busy; return "AP reconnecting..."; }
            if (IsConnecting) { tone = Tone.Busy; return "Connecting..."; }
            return "Not connected";
        }

        /// <summary>
        /// Forgets the last failure and the retry back-off, for a fresh attempt the player
        /// asked for (the connection window's Connect). Main thread only.
        /// </summary>
        internal static void ForgetFailure()
        {
            FailureShort = null;
            _failureLong = null;
            _lastFailureToast = null;
            FailureUnreachable = false;
            ConsecutiveFailures = 0;
            HadConnection = false;
            VersionWarning = null;
        }

        private static void Fail(string text, bool unreachable)
        {
            FailureShort = text;
            _failureLong = text;
            FailureUnreachable = unreachable;
            ConsecutiveFailures++;
            ApLog.Warn("conn", (unreachable ? "Could not reach the server: " : "Server refused the login: ") + text);
            _failureSerial++;
        }

        private static void FailUnreachable(string host, int port, string detail, bool report)
        {
            if (report) Fail("Could not connect", true);
        }

        private static void FailLogin(LoginFailure failure, string slot)
        {
            var codes = failure?.ErrorCodes ?? new ConnectionRefusedError[0];
            var has = new HashSet<ConnectionRefusedError>(codes);

            if (has.Contains(ConnectionRefusedError.InvalidSlot))
                Fail($"No slot named {slot}", false);
            else if (has.Contains(ConnectionRefusedError.InvalidGame))
                Fail("Wrong game", false);
            else if (has.Contains(ConnectionRefusedError.InvalidPassword))
                Fail("Wrong password", false);
            else if (has.Contains(ConnectionRefusedError.IncompatibleVersion))
                Fail("Incompatible version", false);
            else
            {
                var reasons = failure != null && failure.Errors != null && failure.Errors.Length > 0
                    ? string.Join("; ", failure.Errors)
                    : "unknown reason";
                Fail($"Login refused: {reasons}", false);
            }
        }

        private static bool ConnectBlocking(string host, int port, string slot, string password, bool useTls, bool report)
        {
            if (IsConnected) return true;

            ArchipelagoSession session = null;
            try
            {
                // Build the URI explicitly rather than using the (host, port) overload.
                // That overload negotiates a scheme, and against a plain local server the
                // TLS attempt is read as a malformed HTTP request - the server answers
                // 400 Bad Request and the client just times out.
                var scheme = useTls ? "wss" : "ws";
                var uri = new Uri($"{scheme}://{host}:{port}");

                PendingLog.Enqueue($"Using {uri}");
                ApLog.Info("conn", $"Opening {scheme}://{host}:{port}");
                // Work on a local reference: Disconnect() (the connection window, on the
                // main thread) nulls the shared _session while this thread is still parked
                // in a 30 s wait, and the timeout report below then dereferenced null.
                session = ArchipelagoSessionFactory.CreateSession(uri);
                _session = session;

                // Every handler is told which session raised the event. A session this
                // code gave up on can still open, log in and receive the item history
                // afterwards (the library gives a login only 4 seconds before it reports
                // a timeout, and a busy server can answer later than that). Its events
                // must not reach the queues or the flags the next session uses.
                var mine = session;
                session.Items.ItemReceived += helper => HandleItemReceived(mine, helper);
                session.MessageLog.OnMessageReceived += message => HandleMessage(mine, message);
                session.Socket.ErrorReceived += HandleSocketError;
                session.Socket.SocketClosed += reason => HandleSocketClosed(mine, reason);

                // Raw packet tracing. If ConnectAsync hangs waiting for RoomInfo with no
                // error raised, the question is whether the receive loop is reading and
                // deserialising at all - this answers it directly rather than by inference.
                session.Socket.SocketOpened += () =>
                {
                    PendingLog.Enqueue("socket opened");

                    // A socket that only opens after its attempt was given up could not
                    // be closed at that point, so close it now.
                    if (!IsCurrent(mine)) CloseSocket(mine);
                };
                session.Socket.PacketReceived += packet =>
                    PendingLog.Enqueue($"packet in: {packet?.GetType().Name ?? "<null>"}");

                // Deliberately NOT TryConnectAndLogin: that helper allows only 4 seconds
                // for the socket to connect, and under Unity's Mono the handshake can
                // take longer than that - which surfaces as "Connection timed out" even
                // though the socket goes on to connect successfully. Driving the two
                // phases separately lets us use a workable timeout and, just as usefully,
                // report which phase was slow.
                var timeout = TimeSpan.FromSeconds(Math.Max(5f, Plugin.ApConnectTimeout.Value));

                // session.ConnectAsync(), NOT session.Socket.ConnectAsync(). The socket
                // version only opens the connection; the session version additionally
                // waits for the server's RoomInfo, which LoginAsync requires - calling
                // login before it arrives fails instantly with "You are not connected".
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                var connectTask = session.ConnectAsync();

                if (!connectTask.Wait(timeout))
                {
                    PendingLog.Enqueue(
                        $"No RoomInfo within {timeout.TotalSeconds:0}s (socket state: " +
                        $"{(session.Socket.Connected ? "connected" : "disconnected")}).");
                    FailUnreachable(host, port, "no answer in time", report);
                    Abandon(session);
                    return false;
                }

                if (connectTask.IsFaulted)
                {
                    var fault = (Exception)connectTask.Exception;
                    while (fault.InnerException != null) fault = fault.InnerException;
                    PendingLog.Enqueue($"Connect failed: {fault.GetType().Name}: {fault.Message}");
                    ApLog.Error("error", $"Connect failed: {fault}");
                    FailUnreachable(host, port, null, report);
                    Abandon(session);
                    return false;
                }

                _reachedServer = true;
                PendingLog.Enqueue($"Connected and RoomInfo received in {stopwatch.ElapsedMilliseconds} ms.");

                stopwatch.Restart();
                var loginTask = session.LoginAsync(
                    GameName,
                    slot,
                    ItemsHandlingFlags.AllItems,
                    new Version(0, 6, 8),
                    null,
                    null,
                    string.IsNullOrEmpty(password) ? null : password);

                if (!loginTask.Wait(timeout))
                {
                    PendingLog.Enqueue($"Login did not finish within {timeout.TotalSeconds:0}s.");
                    FailUnreachable(host, port, "login timed out", true);
                    Abandon(session);
                    return false;
                }

                var result = loginTask.Result;
                PendingLog.Enqueue($"Login exchange took {stopwatch.ElapsedMilliseconds} ms.");

                if (!(result is LoginSuccessful success))
                {
                    var failure = result as LoginFailure;
                    var reasons = failure != null ? string.Join("; ", failure.Errors) : "unknown";
                    PendingLog.Enqueue($"Login failed: {reasons}");
                    FailLogin(failure, slot);
                    Abandon(session);
                    return false;
                }

                // Disconnect() (main thread) may have dropped this session while the login
                // was in flight. Reporting it as connected would leave a live connection
                // that nothing owns and nothing can close.
                if (!IsCurrent(session))
                {
                    PendingLog.Enqueue("Login finished after the connection was dropped; closing it.");
                    CloseSocket(session);
                    return false;
                }

                SlotData = success.SlotData != null
                    ? new Dictionary<string, object>(success.SlotData)
                    : new Dictionary<string, object>();

                // The seed must be in place before JustConnected is raised: the main thread
                // picks the seed's save folder the moment it sees the flag, and with the
                // old order a frame landing in between used the previous connection's seed.
                // JustConnected is volatile, so everything written before it is visible to
                // the main thread once it reads the flag as true.
                try
                {
                    SeedName = session.RoomState?.Seed;
                }
                catch
                {
                    SeedName = null;
                }

                FailureShort = null;
                _failureLong = null;
                FailureUnreachable = false;
                ConsecutiveFailures = 0;
                HadConnection = true;
                IsConnected = true;
                JustConnected = true;

                PendingLog.Enqueue($"Connected to {host}:{port} as '{slot}' (seed {SeedName ?? "unknown"}).");

                var slotNumber = "?";
                try { slotNumber = session.ConnectionInfo.Slot.ToString(); } catch { /* not essential */ }
                ApLog.Info("conn", $"Connected to seed {SeedName ?? "unknown"} as {slot} (slot {slotNumber})");
                return true;
            }
            catch (Exception e)
            {
                PendingLog.Enqueue($"Connection threw: {e.GetType().Name}: {e.Message} @ {e.StackTrace?.Split((char)10)[0].Trim()}");
                ApLog.Error("error", $"Connection threw: {e}");
                FailUnreachable(host, port, null, report);
                Abandon(session);
                return false;
            }
        }

        internal static void Disconnect()
        {
            try
            {
                _session?.Socket?.DisconnectAsync();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[AP] Disconnect threw: {e.Message}");
            }
            finally
            {
                Cleanup();
            }
        }

        private static void Cleanup()
        {
            IsConnected = false;
            JustConnected = false;
            _session = null;
        }

        private static bool IsCurrent(ArchipelagoSession session)
        {
            return session != null && ReferenceEquals(_session, session);
        }

        /// <summary>
        /// Gives up on a session after a failed attempt: clears the shared state if the
        /// session still owns it, and closes its socket. Without the close, a login the
        /// server completes late leaves a second live connection to the same slot.
        /// </summary>
        private static void Abandon(ArchipelagoSession session)
        {
            if (session == null || IsCurrent(session)) Cleanup();
            CloseSocket(session);
        }

        /// <summary>
        /// Closes a session's socket from a pool thread. The library checks the socket with
        /// a ping before closing, which can wait several seconds; that must not hold up
        /// the socket's own event thread or the connect thread.
        /// </summary>
        private static void CloseSocket(ArchipelagoSession session)
        {
            if (session == null) return;

            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    session.Socket?.DisconnectAsync();
                }
                catch (Exception e)
                {
                    PendingLog.Enqueue($"Closing an abandoned connection threw: {e.Message}");
                }
            });
        }

        // ------------------------------------------------------------ background thread

        private static void HandleItemReceived(ArchipelagoSession session, ReceivedItemsHelper helper)
        {
            // Items on an abandoned session mean it logged in after all. The current
            // session replays the same history, so taking these would grant everything
            // twice. Close it instead.
            if (!IsCurrent(session))
            {
                CloseSocket(session);
                return;
            }

            try
            {
                while (helper.Any())
                {
                    PendingItems.Enqueue(new QueuedItem(session, helper.DequeueItem()));
                }
            }
            catch (Exception e)
            {
                PendingLog.Enqueue($"Item receipt threw: {e.Message}");
            }
        }

        private static void HandleMessage(ArchipelagoSession session, LogMessage message)
        {
            if (!IsCurrent(session)) return;

            PendingLog.Enqueue(message.ToString());

            // Live item traffic becomes an on-screen pop-up. Only this player's side of it:
            // other players' items passing between themselves are not ours to announce.
            try
            {
                if (message is ItemSendLogMessage send)
                {
                    var item = send.Item;
                    var itemName = item.ItemName ?? "an item";
                    var location = item.LocationName ?? "a check";
                    var sender = send.Sender.Alias ?? send.Sender.Name;
                    var receiver = send.Receiver.Alias ?? send.Receiver.Name;

                    // Received items pop up from the item queue instead (see Pump): the
                    // server's /send console command produces no message at all.
                    if (!send.IsReceiverTheActivePlayer && send.IsSenderTheActivePlayer)
                    {
                        PendingToasts.Enqueue(new Toast("sent", $"Sent: {itemName} to {receiver} ({location})", itemName, ApOverlay.ClassOf(item.Flags)));
                    }
                }
            }
            catch (Exception e)
            {
                PendingLog.Enqueue($"Pop-up for a message threw: {e.Message}");
            }
        }

        private static void HandleSocketError(Exception exception, string message)
        {
            // The message alone is useless here: websocket-sharp reports every handler
            // fault as "An error has occurred during an OnMessage event", which hides the
            // actual cause (typically a deserialisation failure). Unwrap to the innermost
            // exception and keep the top of the stack.
            if (exception == null)
            {
                PendingLog.Enqueue($"Socket error: {message}");
                ApLog.Error("error", $"Socket error: {message}");
                return;
            }

            var deepest = exception;
            while (deepest.InnerException != null) deepest = deepest.InnerException;

            var frame = "";
            if (!string.IsNullOrEmpty(deepest.StackTrace))
            {
                var lines = deepest.StackTrace.Split('\n');
                if (lines.Length > 0) frame = " @ " + lines[0].Trim();
            }

            PendingLog.Enqueue(
                $"Socket error: {message} | {deepest.GetType().FullName}: {deepest.Message}{frame}");
            ApLog.Error("error", $"Socket error: {message} | {deepest}");
        }

        private static void HandleSocketClosed(ArchipelagoSession session, string reason)
        {
            // An abandoned session closing says nothing about the one in use, so it must
            // not mark that one as dropped.
            if (!IsCurrent(session))
            {
                PendingLog.Enqueue($"An abandoned connection closed: {reason}");
                return;
            }

            var wasUp = IsConnected;
            IsConnected = false;
            if (wasUp) _droppedNotice = true;
            PendingLog.Enqueue($"Disconnected: {reason}");
            if (wasUp)
                ApLog.Warn("conn", $"Connection dropped: {(string.IsNullOrEmpty(reason) ? "no reason given" : reason)}");
            else
                ApLog.Debug("conn", $"Socket closed: {reason}");
        }

        // ------------------------------------------------------------------ main thread

        /// <summary>
        /// Drains queued work. Must only be called from the Unity main thread.
        /// </summary>
        internal static void Pump()
        {
            while (PendingLog.TryDequeue(out var line))
            {
                Plugin.Log.LogInfo($"[AP] {line}");
                ApLog.Debug("conn", line);
            }

            // A failure becomes a pop-up once per distinct failure, not once per retry.
            var serial = _failureSerial;
            if (serial != _failureSerialShown)
            {
                _failureSerialShown = serial;
                var text = _failureLong;
                if (text != null && text != _lastFailureToast)
                {
                    _lastFailureToast = text;
                    ApOverlay.Push("error", text);
                }
            }

            if (_droppedNotice)
            {
                _droppedNotice = false;
                _lastFailureToast = null;
                ApOverlay.Push("error", "Lost the connection to the Archipelago server. Reconnecting...");
            }

            if (IsConnected) _lastFailureToast = null;

            while (PendingToasts.TryDequeue(out var toast))
            {
                ApOverlay.Push(toast.Kind, toast.Text, toast.Item, toast.Class);
            }

            // The item history arrives during login, before JustConnected is set. Leave it
            // queued until ApRuntime.Drain has applied the slot data: drained earlier, it
            // is counted in ItemIndex and then wiped by ApInventory.ApplySlotData's Reset.
            var received = false;
            while (!IsConnecting && !JustConnected && PendingItems.TryDequeue(out var queued))
            {
                // Items still queued from a session that has since been replaced or
                // dropped are skipped: the session in use replays the whole history.
                if (!ReferenceEquals(queued.Session, _session)) continue;

                var item = queued.Item;
                string name;
                try
                {
                    name = item.ItemName ?? $"<id {item.ItemId}>";
                }
                catch
                {
                    name = $"<id {item.ItemId}>";
                }

                Plugin.Log.LogInfo($"[AP] Received item: {name} (flags {(int)item.Flags}, {ApOverlay.ClassOf(item.Flags)})");
                received = true;

                try
                {
                    var sender = item.Player.Alias ?? item.Player.Name;
                    var place = item.LocationName ?? "unknown location";
                    ApLog.Info("items", $"Received {name} from {sender} ({place}) [{ApOverlay.ClassOf(item.Flags)}]");
                }
                catch (Exception e)
                {
                    ApLog.Info("items", $"Received {name} (sender not known: {e.Message})");
                }

                // The history replayed on connect is not news; anything after it is.
                // Traps announce themselves instead (ApTraps).
                if (UnityEngine.Time.unscaledTime - ConnectedAt > 3f && !ApTraps.IsTrap(name))
                {
                    try
                    {
                        string where = item.LocationName;
                        var from = item.Player.Alias ?? item.Player.Name;
                        var ownCheck = _session != null && item.Player.Slot == _session.ConnectionInfo.Slot;
                        ApOverlay.Push("received", ownCheck
                            ? $"Received: {name} (your check: {where})"
                            : $"Received: {name} (from {from})", name, ApOverlay.ClassOf(item.Flags));
                    }
                    catch (Exception e)
                    {
                        ApOverlay.Push("received", $"Received: {name}", name, "filler");
                        Plugin.Log.LogWarning($"[AP] Pop-up details unavailable: {e.Message}");
                    }
                }

                try
                {
                    OnItemReceived?.Invoke(name);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"[AP] Item handler threw for '{name}': {e}");
                }

                ItemIndex++;
            }

            if (received)
            {
                try
                {
                    OnConnected?.Invoke();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"[AP] Inventory-changed handler threw: {e}");
                }
            }
        }

        // ------------------------------------------------------------------ outbound

        internal static void SendLocations(IEnumerable<long> locationIds)
        {
            if (!IsConnected || _session == null) return;

            // Between a login finishing and the main thread applying it (ApRuntime.Drain),
            // the counters still belong to the previous connection, which may be another
            // seed. Nothing is lost by waiting: applying the connect re-sends every check.
            if (JustConnected) return;

            try
            {
                var ids = new List<long>(locationIds);
                if (ids.Count == 0) return;

                _session.Locations.CompleteLocationChecks(ids.ToArray());
                Plugin.Log.LogInfo($"[AP] Sent {ids.Count} location check(s).");
                ApLog.Debug("checks", $"Sent {ids.Count} location check(s) to the server.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Sending locations threw: {e}");
            }
        }

        internal static long? LocationId(string name)
        {
            if (_session == null) return null;

            try
            {
                var id = _session.Locations.GetLocationIdFromName(GameName, name);
                return id < 0 ? (long?)null : id;
            }
            catch
            {
                return null;
            }
        }

        internal static void ReportGoalReached()
        {
            if (!IsConnected || _session == null || JustConnected) return;

            try
            {
                var packet = new Archipelago.MultiClient.Net.Packets.StatusUpdatePacket
                {
                    Status = ArchipelagoClientState.ClientGoal
                };
                _session.Socket.SendPacket(packet);
                Plugin.Log.LogInfo("[AP] Goal reported.");
                ApLog.Info("goal", "Goal sent to the server");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Reporting goal threw: {e}");
            }
        }
    }
}
