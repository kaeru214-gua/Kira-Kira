using System;
using System.Threading.Tasks;
using kirakira.Core.Api.Model;

namespace kirakira.Core.Api
{
    internal interface IDanmakuServerApiClient : IDisposable
    {
        long GetUid();
        string? GetBuvid3();
        Task<BilibiliApiResponse<DanmuInfo>> GetDanmakuServerAsync(int roomid);
    }
}
