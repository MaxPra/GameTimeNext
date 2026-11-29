using GameTimeNext.Core.Application.Profiles.Batch;
using GameTimeNext.Core.Application.TimeMonitoring;
using GameTimeNext.Core.Framework;
using GameTimeNext.Core.Framework.Utils;
using GameTimeNext.Shared;
using GameTimeNext.Shared.Base;
using GameTimeNext.Shared.Profiles;
using GameTimeNext.Shared.Profiles.Monitoring;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using UIX.ViewController.Engine.Runnables;
using UIX.ViewController.Engine.Utils;

namespace GameTimeNext.Core.Application.General.BackgroundProcesses
{
    public class RemoteMonitoringSocketServer : UIXBackgroundProcess
    {
        private static readonly AvailableRequests[] _UNLOGGED_REQUESTS = [AvailableRequests.Ping, AvailableRequests.Log, AvailableRequests.PairingCode];

        // Time for the answer of a quick action to reach the phone before arcora or the PC goes down
        private static readonly TimeSpan _SYSTEM_ACTION_DELAY = TimeSpan.FromSeconds(1.5);

        private TcpListener? _listener;

        public int Port { get; set; }

        private ProfilesBatchApp _profilesBatchApp = null!;

        public override void Init()
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Start();

            InitBatchApps();
        }

        private void InitBatchApps()
        {
            _profilesBatchApp = GetApplication<ProfilesBatchApp>();
            _profilesBatchApp.Start(this);
        }

        public override async Task LogicAsync()
        {
            if (_listener is null) return;

            try
            {
                var client = await _listener.AcceptTcpClientAsync(Cts!.Token);
                _ = Task.Run(async () => await HandleClient(client));
            }
            catch (OperationCanceledException)
            {
                // expected on shutdown
            }
            catch (Exception ex)
            {
                FnLog.AddError(this, "Error in LogicAsync", ex);
            }
        }

        protected override void OnStop()
        {
            _listener?.Stop();
        }

        protected override void InitializeAppInfo()
        {
            ReadFromAppProperties(nameof(RemoteMonitoringSocketServer));
        }

        protected override void InitializeInfos()
        {
        }

        public override void InitializeApplicationOutput()
        {
        }

        private async Task HandleClient(TcpClient client)
        {
            CancellationToken token = Cts!.Token;

            try
            {
                using (client)
                {
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    using var writer = new StreamWriter(stream, Encoding.UTF8)
                    {
                        AutoFlush = true
                    };

                    FnLog.AddInfo(this, "Client connected.");

                    while (!token.IsCancellationRequested)
                    {
                        string? message = await reader.ReadLineAsync(token);

                        if (message == null)
                            break;

                        await HandleRequest(writer, message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                FnLog.AddInfo(this, "Client disconnected by server.");
                // Server stopped: the connection is closed with the client
            }
            catch (IOException)
            {
                FnLog.AddInfo(this, "Client disconnected by user.");
                // Connection closed by the client (e.g. the Blazor process was ended)
            }
        }

        private async Task HandleRequest(StreamWriter writer, string requestMessage)
        {
            // The web app's timeout runs from about now; changes check their deadline against it
            long receivedAt = Stopwatch.GetTimestamp();

            try
            {
                using JsonDocument document = JsonDocument.Parse(requestMessage);
                AvailableRequests request = document.RootElement.GetProperty(nameof(RequestMessageBase.Request)).Deserialize<AvailableRequests>();

                if (CFRemoteMonitoring.IsExtendedLoggingEnabled() && !_UNLOGGED_REQUESTS.Contains(request))
                    FnLog.AddInfo(this, $"Received: {request.ToString()}");

                switch (request)
                {
                    // System
                    case AvailableRequests.Ping:
                        await SendResponse(writer, "Pong");
                        return;
                    case AvailableRequests.Log:
                        WriteForwardedLog(JsonSerializer.Deserialize<LogRequestMessage>(requestMessage)!);
                        await SendResponse(writer, true);
                        return;
                    case AvailableRequests.PairingCode:
                        await SendResponse(writer, CFRemoteMonitoring.GetPairingCode());
                        return;
                    case AvailableRequests.RestartArcora:
                    case AvailableRequests.ShutdownArcora:
                    case AvailableRequests.SleepPc:
                    case AvailableRequests.ShutdownPc:
                        {
                            bool accepted = AcceptSystemAction(request);
                            await SendResponse(writer, accepted);

                            if (accepted)
                                RunSystemActionAfterAnswer(request);
                            return;
                        }

                    // Profiles
                    case AvailableRequests.Profiles:
                        await SendResponse(writer, _profilesBatchApp.GetProfiles());
                        return;
                    case AvailableRequests.Profile:
                        {
                            ProfileRequestMessage reqMsg = JsonSerializer.Deserialize<ProfileRequestMessage>(requestMessage)!;
                            await SendResponse(writer, _profilesBatchApp.GetProfile(reqMsg.PFID));
                            return;
                        }
                    case AvailableRequests.StartMonitoring:
                        {
                            StartMonitoringRequestMessage reqMsg = JsonSerializer.Deserialize<StartMonitoringRequestMessage>(requestMessage)!;
                            await SendResponse(writer, _profilesBatchApp.StartMonitoring(reqMsg.PFID, reqMsg.CreatePlaythrough, receivedAt));
                            return;
                        }
                    case AvailableRequests.StopMonitoring:
                        await SendResponse(writer, _profilesBatchApp.StopMonitoring(receivedAt));
                        return;
                    case AvailableRequests.MonitoringState:
                        await SendResponse(writer, _profilesBatchApp.GetMonitoringState());
                        return;

                    default:
                        FnLog.AddWarning(this, $"Request {request} is not supported.");
                        await SendResponse(writer, null);
                        return;
                }
            }
            catch (Exception ex)
            {
                FnLog.AddError(this, $"Handling the request failed: {requestMessage}", ex);
                await SendResponse(writer, null);
            }
        }

        /// <summary>
        /// Quick action of the phone (restart / quit arcora, sleep / shut down the PC): refused while a game is
        /// monitored, the session would be lost or keep counting while the PC sleeps. Always logged.
        /// </summary>
        private bool AcceptSystemAction(AvailableRequests request)
        {
            if (CFGameTimeMonitoring.IsMonitoring)
            {
                FnLog.AddInfo(this, $"Quick action {request} of the phone refused: a game is being monitored.");
                return false;
            }

            FnLog.AddInfo(this, $"Quick action {request} of the phone accepted.");
            return true;
        }

        /// <summary>
        /// Runs the accepted quick action once the answer is on its way: ending arcora also ends the web app, and the PC
        /// going down takes the connection, so the phone would never get the answer otherwise.
        /// </summary>
        private void RunSystemActionAfterAnswer(AvailableRequests request)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(_SYSTEM_ACTION_DELAY);

                try
                {
                    switch (request)
                    {
                        case AvailableRequests.RestartArcora:
                            CallDispatcher.Invoke(AppEnvironment.RestartGTNApplication);
                            break;
                        case AvailableRequests.ShutdownArcora:
                            CallDispatcher.Invoke(AppEnvironment.ShutdownGTNApplication);
                            break;
                        case AvailableRequests.SleepPc:
                            // Blocks until the PC wakes up again; the web app reconnects by itself then
                            FnSystemPower.Sleep();
                            break;
                        case AvailableRequests.ShutdownPc:
                            // arcora closes itself first (backup, database), the PC follows at the end of OnExit
                            CallDispatcher.Invoke(AppEnvironment.ShutdownGTNAndPc);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    FnLog.AddError(this, $"Quick action {request} of the phone failed.", ex);
                }
            });
        }

        /// <summary>
        /// Writes an entry of the remote monitoring as it was logged there (time, source, caller), not as an entry of this
        /// process, so it goes to the log provider directly instead of through FnLog.Add*.
        /// </summary>
        private static void WriteForwardedLog(LogRequestMessage logMsg)
        {
            FnLog.LogProvider?.Write(new UIXLogEntry
            {
                Timestamp = logMsg.Timestamp,
                LogType = logMsg.LogType switch
                {
                    LogType.Warning => UIXLogType.Warning,
                    LogType.Error => UIXLogType.Error,
                    _ => UIXLogType.Info
                },
                Source = $"RemoteMonitoring.{logMsg.Source}",
                Message = logMsg.Message,
                Exception = logMsg.Exception is null ? null : new ForwardedException(logMsg.Exception),
                Caller = logMsg.Caller,
                StackTrace = logMsg.StackTrace
            });
        }

        private async Task SendResponse(StreamWriter writer, object? response)
        {
            string serialized = JsonSerializer.Serialize(response);
            writer.WriteLine(serialized);
        }

        public static bool IsRequestExpired(UIXApplication app, long receivedAt)
        {
            TimeSpan age = Stopwatch.GetElapsedTime(receivedAt);
            if (age < SocketTimeouts.ChangeDeadline)
                return false;

            FnLog.AddWarning(app, string.Create(CultureInfo.InvariantCulture, $"Start of the monitoring not carried out: the request waited {age.TotalSeconds:0.0} s, the phone has given up by now."));
            return true;
        }
    }
}
