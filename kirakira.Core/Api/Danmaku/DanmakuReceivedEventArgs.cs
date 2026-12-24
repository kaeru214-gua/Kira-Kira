using System;

namespace kirakira.Core.Api.Danmaku
{
    internal class DanmakuReceivedEventArgs : EventArgs
    {
        public readonly DanmakuModel Danmaku;

        public DanmakuReceivedEventArgs(DanmakuModel danmaku)
        {
            this.Danmaku = danmaku ?? throw new ArgumentNullException(nameof(danmaku));
        }
    }
}
