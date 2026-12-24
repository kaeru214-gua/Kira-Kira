using System;
using System.Threading.Tasks;
using kirakira.Core.Api.Model;

namespace kirakira.Core.Api
{
    internal interface IApiClient : IDisposable
    {
        Task<BilibiliApiResponse<RoomInfo>> GetRoomInfoAsync(int roomid);
        Task<BilibiliApiResponse<RoomPlayInfo>> GetStreamUrlAsync(int roomid, int qn);
    }
}
