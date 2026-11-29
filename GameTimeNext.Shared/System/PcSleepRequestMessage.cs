namespace GameTimeNext.Shared.Base
{
    public class PcSleepRequestMessage : RequestMessageBase
    {
        public PcSleepRequestMessage()
        {
            Request = AvailableRequests.SleepPc;
        }
    }
}
