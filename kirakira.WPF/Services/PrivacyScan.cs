using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    internal static class PrivacyScan
    {
        internal static async Task<ClipLayer[]> Locate(string file,double start,double end,CancellationToken ct){
            string script=Path.Combine(AppContext.BaseDirectory,"lib","perform","qr_regions.py");
            if(!File.Exists(ModelDepot.Python)||!File.Exists(script))
                throw new InvalidOperationException("请先在模型管理中安装本机识别运行环境。");
            if(!(start>=0&&end-start>=.5))throw new InvalidOperationException("请选择至少半秒。");
            ct.ThrowIfCancellationRequested();
            var media=MediaProbe.Probe(file);
            if(media==null||media.Height<=0||media.Width<=0)throw new InvalidDataException("无法读取画面尺寸。");
            double scale=Math.Min(1,960d/Math.Max(media.Width,media.Height));
            int w=Math.Max(2,2*(int)Math.Round(scale*media.Width/2)),h=Math.Max(2,2*(int)Math.Round(scale*media.Height/2));
            var decoder=MediaCommand.Create(new[]{
                "-nostdin","-v","error","-threads","1","-ss",ClipLayer.N(start),"-t",ClipLayer.N(end-start),
                "-i",file,"-map","0:v:0","-an","-sn","-filter_threads","1","-vf",$"fps=2,scale={w}:{h}",
                "-pix_fmt","gray","-threads","1","-f","rawvideo","pipe:1"});
            var finder=Cli.Wrap(ModelDepot.Python).WithArguments(new[]{"-I","-B",script,w.ToString(),h.ToString()});
            var result=await (decoder|finder).ExecuteBufferedAsync(ct).ConfigureAwait(false);
            var data=JObject.Parse(result.StandardOutput);
            if((int?)data["samples"]<Math.Max(1,(end-start)*2-2))
                throw new InvalidDataException("未能检查完整选段，请分段检查。");
            if((bool?)data["truncated"]==true)throw new InvalidDataException("疑似区域过多，请缩短选段再检查。");
            var items=new List<ClipLayer>();
            foreach(var r in (JArray)data["regions"]!){
                double x=(double)r[2]!,y=(double)r[3]!,width=(double)r[4]!-x,height=(double)r[5]!-y;
                if(!(width>0&&height>0&&x>=0&&x+width<=w&&y>=0&&y+height<=h))continue;
                items.Add(new ClipLayer{FileName=ClipLayer.MaskId,X=x/w,Y=y/h,Width=width/w,Aspect=width/height,
                    Start=start+Math.Max(0,((int)r[0]!-1)*.5),End=Math.Min(end,start+((int)r[1]!+2)*.5)});
            }
            return items.ToArray();
        }
    }
}
