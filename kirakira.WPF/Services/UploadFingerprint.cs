using CliWrap;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace kirakira.WPF.Services
{
    // Local comparison only. Store brightness comparisons, never frame images.
    internal static class UploadFingerprint
    {
        const int Cells = 16*9;
        internal static async Task<string> Sample(string file, CancellationToken token)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                var media = MediaProbe.Probe(file);
                if (media==null || media.Height<=0) return "";
                var duration = media.DurationSec;
                if (!(duration > 1)) return "";
                var bits = new byte[3*Cells/8];
                for (int i=0;i<3;i++)
                {
                    using var output = new MemoryStream();
                    var offset = (duration*(.21+.29*i)).ToString("0.000",CultureInfo.InvariantCulture);
                    var run = await MediaCommand.Create(new[]{"-nostdin","-v","error","-threads","1","-ss",offset,"-i",file,
                        "-an","-frames:v","1","-vf","scale=16:9:flags=area,format=gray","-threads","1","-f","rawvideo","pipe:1"})
                        .WithStandardOutputPipe(PipeTarget.ToStream(output)).ExecuteAsync(limit.Token).ConfigureAwait(false);
                    var pixels = output.ToArray();
                    if (run.ExitCode!=0 || pixels.Length!=Cells || pixels.Max()-pixels.Min()<32) return "";
                    var mean=pixels.Average(v=>(double)v);
                    for (int j=0;j<Cells;j++)
                        if (pixels[j]>mean) bits[(i*Cells+j)/8]|=(byte)(1<<(j%8));
                }
                return Math.Round(duration*10).ToString(CultureInfo.InvariantCulture)+"."+Math.Round(20d*media.Width/media.Height).ToString(CultureInfo.InvariantCulture)+"."+Convert.ToBase64String(bits);
            }
            catch(Exception ex)
            {
                token.ThrowIfCancellationRequested();
                Serilog.Log.Debug(ex,"跳过视频相似度抽查");
                return "";
            }
        }

        internal static bool Similar(string first,string second)
        {
            if (string.IsNullOrEmpty(first)||string.IsNullOrEmpty(second)) return false;
            var a=first.Split('.');
            var b=second.Split('.');
            if (a.Length!=3 || b.Length!=3 || a[1]!=b[1] || !int.TryParse(a[0],out var ta) || !int.TryParse(b[0],out var tb)
                || Math.Abs((long)ta-tb)>8 || a[2].Length!=72 || b[2].Length!=72) return false;
            try
            {
                var x=Convert.FromBase64String(a[2]);
                var y=Convert.FromBase64String(b[2]);
                if(x.Length!=54||y.Length!=54)return false;
                for(int i=0;i<3;i++)
                {
                    int changed=0;
                    for(int j=i*18;j<(i+1)*18;j++)
                        for(int diff=x[j]^y[j];diff!=0;diff&=diff-1)changed++;
                    if(changed>9)return false;
                }
                return true;
            }
            catch(FormatException){return false;}
        }
    }
}
