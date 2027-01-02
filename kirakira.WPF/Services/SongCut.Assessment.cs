using System;
using System.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace kirakira.WPF.Services {
 public sealed partial class SongCut {
    internal int TitleGrade,TimingGrade;
    internal string ModelPath="";
    internal static bool DetailModel(int ram,bool recording,bool lightAvailable,bool heavyAvailable,
        double cost,int duration,int matches,int total){
        if(!heavyAvailable||ram<3000||total<1||matches>=total)return false;
        if(!lightAvailable)return true;
        if(recording||ram<3800)return false;
        return cost<=Math.Max(18,duration*.65)||matches*4<total;
    }
    internal string ReviewedTrack="",PerformanceVersion="";
    internal bool WordSweep;
    string ReviewLyrics(string room,List<(int begin,int end,string text)> lines,string file,CancellationToken ct)
        =>WordSweep?ColoredLyrics(room,lines,file,ct):StaffLyrics(room,lines,file,ct);
        string ColoredLyrics(string room,List<(int begin,int end,string text)> lines,string file,CancellationToken ct)
        {
            if(lines.Count==0)return "";
            var template=StylePath(room);
            var header=File.ReadAllLines(template).TakeWhile(x=>!x.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(!header.Any(x=>x.StartsWith("Style: Song,")))throw new InvalidDataException("请保留 Song 字幕样式");
            var output=new StringBuilder(string.Join("\n",header)+"\n");
            foreach(var row in lines){
                ct.ThrowIfCancellationRequested();
                if(row.end<=row.begin)continue;
                var text=SafeText(row.text);
                int ms=(row.end-row.begin)*10;
                string color="FFAA47";
                if(Singer.TryGetValue(row.begin,out string singer)){
                    color=singer=="合唱"?"69DBFF":singer=="贝拉"?"FFBFA7":singer=="嘉然"?"AA89FF":singer=="乃琳"?"EBD38F":
                        new[]{"8CDFFA","EDBD9D","ACE6A3","C6A9FF","FAD2AA"}[singer.Sum(ch=>(int)ch)%5];
                }
                string effect=WordSweep?@"{\an2\pos(960,990)\fsp0\1c&H"+color+@"&\2c&HFFFFFF&}"+CaptionBook.Paint(row.text,row.end-row.begin,true,0,null):
                    @"{\an2\pos(960,990)\fsp0\1c&H"+color+@"&\t(0,"+ms+@",\1c&HFFFFFF&)}"+text;
                output.AppendLine($"Dialogue: 0,{Time(row.begin)},{Time(row.end)},Song,,0,0,0,,"+effect);
            }
            return output.ToString();
        }
    internal static string Ratio(int good,int all)=>all<=0?"未核对":$"{good}/{all}（{100d*good/all:0.#}%）";
    internal static string SummaryOf(SongCut[] cards){
        var names=cards.Where(x=>x.TitleGrade!=0&&x.Track==x.ReviewedTrack).ToArray();
        var clocks=cards.Where(x=>x.TimingGrade!=0&&x.Rows.Count>0).ToArray();
        int rows=cards.Sum(c=>c.Rows.Count),missing=cards.Sum(c=>Math.Max(c.MissingLines.Count,c.Unmatched));
        return $"共 {cards.Length} 段 · 未知曲名 {cards.Count(x=>string.IsNullOrWhiteSpace(x.Track))} · 待复核 {cards.Count(x=>x.Pending)}\n"+
            "歌词按行覆盖 "+Ratio(rows,rows+missing)+" · 缺 "+missing+" 行\n人工核对曲名正确 "+Ratio(names.Count(x=>x.TitleGrade==1),names.Length)+
            " · 整段对时通过 "+Ratio(clocks.Count(x=>x.TimingGrade==1),clocks.Length);
    }
    internal string Assessment=>SummaryOf(new[]{this})+"\n"+Quality+" · "+(PerformanceVersion==""?"版本未定":PerformanceVersion)+"\n"+Measurement+"\n"+Note+" · "+Recognition;
    internal static string Drift(int[] differences){
        if(differences.Length<6)return "";
        int k=differences.Length/3;
        int Median(IEnumerable<int> values)=>values.OrderBy(x=>x).ElementAt(k/2);
        int a=Median(differences.Take(k)),b=Median(differences.Skip(k).Take(k)),c=Median(differences.Skip(differences.Length-k));
        return Math.Abs(c-a)>=35&&(b-a)*(c-b)>0?$"疑似渐进偏移，末段与开头相差 {(c-a)/100d:+0.00;-0.00} 秒，建议试听并校准首尾。":"";
    }
    internal async Task<string> EstimateDrift(CancellationToken ct){
        if(Rows.Count<6||!File.Exists(Saved))return "";
        var starts=Rows.Select(r=>r.begin).ToArray();
        int span=End-Start;
        if(span<=0||span>1800)return "";
        string file=Saved;
        return await Task.Run(()=>{
            var peaks=ClipWave.Peaks(file,0,span,span*50,ct);
            var diffs=new List<int>();
            foreach(int t in starts){
                int pos=t/2;
                if(pos<42||pos>=peaks.Length-41)continue;
                int i=Enumerable.Range(pos-40,81).OrderByDescending(j=>peaks[j]-peaks[j-1]).First();
                if(peaks[i]>0&&peaks[i]>peaks[i-1]*1.6)diffs.Add(i*2-t);
            }
            return Drift(diffs.ToArray());
        },ct);
    }
    internal async Task<SongCut> ListenRange(string key,int from,int until,CancellationToken ct){
        if(from<Start||until>End||until-from<10)throw new InvalidDataException("请在本段内选择至少 10 秒。");
        var copy=AnalysisCopy(out var file);
        int origin=copy.Start;
        copy.Start=origin+from-Start;copy.End=origin+until-Start;
        copy.freshLookup=true;
        await RecognitionGate.WaitAsync(ct).ConfigureAwait(false);
        try{await copy.Enrich(file,key,ct,true).ConfigureAwait(false);}
        finally{RecognitionGate.Release();}
        return copy;
    }
    internal void ChangeSweep(bool on,CancellationToken ct){
        if(!CanAdjust||!MatchLyrics)throw new InvalidOperationException("请启用歌词匹配并先完成逐句对齐。");
        var before=WordSweep;
        WordSweep=on;
        try{
            var text=ReviewLyrics(Room(Source),Rows,Source,ct);
            if(string.IsNullOrWhiteSpace(text))throw new InvalidDataException("没有可用的字幕行。");
            SaveReview(Source,Stem,text,ct);
        }catch{WordSweep=before;throw;}
        PersistCard();
    }
 }
}
