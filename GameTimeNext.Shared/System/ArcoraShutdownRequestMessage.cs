namespace GameTimeNext.Shared.Base
{
    public class ArcoraShutdownRequestMessage : RequestMessageBase
    {
        public ArcoraShutdownRequestMessage()
        {
            Request = AvailableRequests.ShutdownArcora;
        }
    }
}
