using GameTimeNext.Shared.Base;
using RemoteMonitoring.Base;

namespace RemoteMonitoring.ApiServices
{
    public class SystemApiService : ApiServiceBase
    {
        public SystemApiService(SocketClient socket) : base(socket)
        {
        }

        #region Methods PUBLIC
        public async Task<bool> SendLog(LogRequestMessage requestMessage)
        {
            TryResult<bool> result = await TryRequestAsync<bool>(requestMessage);
            return result.Success ? result.Value : false;
        }

        /// <summary>
        /// Current pairing code of arcora, null if it did not answer.
        /// </summary>
        public async Task<string?> GetPairingCode()
        {
            TryResult<string> result = await TryRequestAsync<string>(new PairingCodeRequestMessage());
            return result.Value;
        }

        // Quick actions: true = accepted (runs right after the answer), false = refused because a game is monitored,
        // null = arcora did not answer

        public Task<bool?> RequestArcoraRestart() => RequestQuickActionAsync(new ArcoraRestartRequestMessage());

        public Task<bool?> RequestArcoraShutdown() => RequestQuickActionAsync(new ArcoraShutdownRequestMessage());

        public Task<bool?> RequestPcSleep() => RequestQuickActionAsync(new PcSleepRequestMessage());

        public Task<bool?> RequestPcShutdown() => RequestQuickActionAsync(new PcShutdownRequestMessage());
        #endregion

        #region Methods PRIVATE
        private async Task<bool?> RequestQuickActionAsync(RequestMessageBase requestMessage)
        {
            TryResult<bool> result = await TryRequestAsync<bool>(requestMessage);
            return result.Success ? result.Value : null;
        }
        #endregion
    }
}
