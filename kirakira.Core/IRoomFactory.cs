using kirakira.Core.Config.V3;

namespace kirakira.Core
{
    internal interface IRoomFactory
    {
        IRoom CreateRoom(RoomConfig roomConfig, int initDelayFactor);
    }
}
