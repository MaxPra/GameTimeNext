using Arcora.Core.Application.DataManagers;
using Arcora.Core.Application.TableObjects;
using Arcora.Core.Framework.Config;
using Arcora.Core.Framework.Utils;
using DiscordRPC;
using DiscordRPC.Logging;
using System.Globalization;
using System.Text;
using UIX.ViewController.Engine.Utils;

namespace Arcora.Core.Framework.Discord
{
    /// <summary>
    /// Discord Rich Presence while a game is monitored ("Tracking &lt;game&gt; on &lt;platform&gt;", below it the total
    /// playtime of the profile and the elapsed time).
    /// Talks to the local Discord client over its named pipe; the connection only exists while a game is monitored and
    /// the setting is on, closing it removes the activity in Discord. Without a running Discord nothing happens.
    /// </summary>
    public static class FnDiscordPresence
    {
        // Discord rejects longer texts of an activity (UTF-8 bytes)
        private const int MaxTextBytes = 128;

        private static readonly object SyncRoot = new object();

        private static DiscordRpcClient? _client;

        // Game shown while it is monitored, kept also while the setting is off, so switching it on shows it at once
        private static long _pfid;
        private static DateTime _startTime;

        /// <summary>
        /// Shows the monitored game in Discord (if the setting is on). Called when the monitoring starts.
        /// </summary>
        /// <param name="pfid">Profile ID of the monitored game</param>
        /// <param name="startTime">Start of the monitoring (local time), shown as elapsed time</param>
        public static void ShowMonitoring(long pfid, DateTime startTime)
        {
            lock (SyncRoot)
            {
                _pfid = pfid;
                _startTime = startTime;

                Apply();
            }
        }

        /// <summary>
        /// Removes the activity from Discord. Called when the monitoring stops and when the app exits.
        /// </summary>
        public static void Clear()
        {
            lock (SyncRoot)
            {
                _pfid = 0;

                Disconnect();
            }
        }

        /// <summary>
        /// Applies a changed setting: shows the monitored game when it was switched on, removes it when switched off.
        /// </summary>
        public static void Refresh()
        {
            lock (SyncRoot)
            {
                Apply();
            }
        }

        private static void Apply()
        {
            if (_pfid == 0 || !IsEnabled())
            {
                Disconnect();
                return;
            }

            try
            {
                RichPresence presence = new RichPresence
                {
                    Details = Truncate(GetText(_pfid)),
                    State = GetTotalPlaytimeText(_pfid),
                    Timestamps = new Timestamps(_startTime.ToUniversalTime())
                };

                _client ??= Connect();
                _client.SetPresence(presence);
            }
            catch (Exception ex)
            {
                FnLog.AddError(nameof(FnDiscordPresence), "Discord Rich Presence could not be set: " + ex.Message);
                Disconnect();
            }
        }

        private static bool IsEnabled()
        {
            return AppEnvironment.GetAppConfig().AppSettings.DiscordRichPresence
                && !FnString.IsNullEmptyOrWhitespace(AppConfig.Root.DiscordApplicationId);
        }

        /// <summary>
        /// "Tracking &lt;game&gt; on &lt;platform&gt;", without the platform if the profile has none.
        /// </summary>
        private static string GetText(long pfid)
        {
            T1PROFI? t1profi = new TXPROFI().Read(pfid);
            string gameName = t1profi?.GANA ?? string.Empty;
            string platform = FnString.IsNullEmptyOrWhitespace(t1profi?.PLAFO) ? string.Empty : TFCTABD.GetDescription("pF", t1profi!.PLAFO);

            if (FnString.IsNullEmptyOrWhitespace(platform))
                return $"Tracking {gameName}";

            return $"Tracking {gameName} on {platform}";
        }

        /// <summary>
        /// "Profile Total: 13h 15m", the playtime stored before the running session (Discord counts the session itself).
        /// Null (no line) while the game was never played.
        /// </summary>
        private static string? GetTotalPlaytimeText(long pfid)
        {
            string totalPlaytime = FnTime.FormatMinutesAsHoursAndMinutes(TFPROFI.GetTotalGameTimeInMinutes(pfid), FnTime.NoValue);

            if (totalPlaytime == FnTime.NoValue)
                return null;

            return $"Profile Total: {totalPlaytime}";
        }

        private static DiscordRpcClient Connect()
        {
            DiscordRpcClient client = new DiscordRpcClient(AppConfig.Root.DiscordApplicationId)
            {
                Logger = new PresenceLogger()
            };

            client.Initialize();

            return client;
        }

        private static void Disconnect()
        {
            if (_client == null)
                return;

            try
            {
                _client.Dispose();
            }
            catch (Exception ex)
            {
                FnLog.AddWarning(nameof(FnDiscordPresence), "Discord Rich Presence could not be closed: " + ex.Message);
            }

            _client = null;
        }

        private static string Truncate(string text)
        {
            if (Encoding.UTF8.GetByteCount(text) <= MaxTextBytes)
                return text;

            const string ellipsis = "...";
            StringBuilder builder = new StringBuilder();

            foreach (string element in EnumerateTextElements(text))
            {
                if (Encoding.UTF8.GetByteCount(builder + element + ellipsis) > MaxTextBytes)
                    break;

                builder.Append(element);
            }

            return builder + ellipsis;
        }

        private static IEnumerable<string> EnumerateTextElements(string text)
        {
            TextElementEnumerator enumerator = StringInfo.GetTextElementEnumerator(text);

            while (enumerator.MoveNext())
                yield return enumerator.GetTextElement();
        }

        /// <summary>
        /// Writes errors of the Discord library to the log, each message once per connection (it retries on its own
        /// while Discord isn't running, which would fill the log otherwise).
        /// </summary>
        private sealed class PresenceLogger : ILogger
        {
            private readonly HashSet<string> _logged = new HashSet<string>();

            public LogLevel Level { get; set; } = LogLevel.Error;

            public void Trace(string message, params object[] args)
            {
            }

            public void Info(string message, params object[] args)
            {
            }

            public void Warning(string message, params object[] args)
            {
            }

            public void Error(string message, params object[] args)
            {
                string text = args.Length == 0 ? message : string.Format(CultureInfo.InvariantCulture, message, args);

                lock (_logged)
                {
                    if (!_logged.Add(text))
                        return;
                }

                FnLog.AddWarning(nameof(FnDiscordPresence), "Discord Rich Presence: " + text);
            }
        }
    }
}
