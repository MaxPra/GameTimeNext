namespace Arcora.Shared.Base
{
    public class PcShutdownRequestMessage : RequestMessageBase
    {
        public PcShutdownRequestMessage()
        {
            Request = AvailableRequests.ShutdownPc;
        }
    }
}
