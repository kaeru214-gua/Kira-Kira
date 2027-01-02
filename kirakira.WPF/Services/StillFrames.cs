using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;

namespace kirakira.WPF.Services
{
    internal static class StillFrames
    {
        internal static Task<string> Capture(string source,string directory,double at,int index,CancellationToken ct)
            => MediaCommand.Background(()=>Save(source,directory,at,index,ct),ct);
        static async Task<string> Save(string source,string directory,double at,int index,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var temp=Path.Combine(directory,Guid.NewGuid().ToString("N")+".png");
            var output=Path.Combine(directory,$"{index:D3} - "+TimeSpan.FromSeconds(at).ToString(@"hh\-mm\-ss\-fff")+".png");
            try{
                await MediaCommand.Create(new[]{"-nostdin","-v","error","-n","-threads","1",
                    "-ss",ClipLayer.N(at),"-i",source,"-map","0:v:0","-frames:v","1","-threads","1","-update","1",temp})
                    .ExecuteAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!File.Exists(temp)||new FileInfo(temp).Length<8)throw new IOException($"第 {index} 张截图没有可用画面。");
                File.Move(temp,output);return output;
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
