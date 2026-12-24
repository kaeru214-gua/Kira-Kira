using System;
using System.Threading.Tasks;
using kirakira.Core.Api.Danmaku;

namespace kirakira.Core.Danmaku
{
    internal interface IBasicDanmakuWriter : IDisposable
    {
        void Disable();
        void EnableWithPath(string path, IRoom room);
        Task WriteAsync(DanmakuModel danmakuModel);
    }
}
