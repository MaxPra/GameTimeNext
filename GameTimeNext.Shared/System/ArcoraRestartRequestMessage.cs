namespace GameTimeNext.Shared.Base
{
    public class ArcoraRestartRequestMessage : RequestMessageBase
    {
        public ArcoraRestartRequestMessage()
        {
            Request = AvailableRequests.RestartArcora;
        }
    }
}
