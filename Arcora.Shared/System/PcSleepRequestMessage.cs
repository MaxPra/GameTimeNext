namespace Arcora.Shared.Base
{
    public class PcSleepRequestMessage : RequestMessageBase
    {
        public PcSleepRequestMessage()
        {
            Request = AvailableRequests.SleepPc;
        }
    }
}
