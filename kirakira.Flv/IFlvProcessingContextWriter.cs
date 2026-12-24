using System;
using System.Threading.Tasks;
using kirakira.Flv.Amf;
using kirakira.Flv.Pipeline;

namespace kirakira.Flv
{
    public interface IFlvProcessingContextWriter : IDisposable
    {
        Action<ScriptTagBody>? BeforeScriptTagWrite { get; set; }
        Action<ScriptTagBody>? BeforeScriptTagRewrite { get; set; }

        event EventHandler<FileClosedEventArgs> FileClosed;

        Task<int> WriteAsync(FlvProcessingContext context);
    }
}
