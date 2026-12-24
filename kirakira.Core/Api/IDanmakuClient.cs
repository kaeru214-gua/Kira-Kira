using System;
using System.Threading;
using System.Threading.Tasks;
using kirakira.Core.Api.Danmaku;
using kirakira.Core.Config;

namespace kirakira.Core.Api
{
    internal interface IDanmakuClient : IDisposable
    {
        bool Connected { get; }

        event EventHandler<StatusChangedEventArgs>? StatusChanged;
        event EventHandler<DanmakuReceivedEventArgs>? DanmakuReceived;

        Func<string, string?>? BeforeHandshake { get; set; }

        Task ConnectAsync(int roomid, DanmakuTransportMode transportMode, string? bindAddress, AllowedAddressFamily allowedAddressFamily, CancellationToken cancellationToken);
        Task DisconnectAsync();
    }
}
