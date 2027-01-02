using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Globalization;
namespace kirakira.WPF.Services {
 public sealed partial class SongCut {
    static readonly string[] Trio={"贝拉","嘉然","乃琳"};
    static readonly Dictionary<string,string> Actors=new Dictionary<string,string>{
      {"22632424","贝拉"},{"22637261","嘉然"},{"22625027","乃琳"},{"30849777","心宜"},{"30858592","思诺"}};
    internal string Cast="",CastIssue="";
    internal bool ConfirmedTrack;
    internal Dictionary<int,string> Singer=new Dictionary<int,string>();
    internal List<(int begin,int end,string text)> Rows=new List<(int,int,string)>();
    readonly Dictionary<string,HashSet<string>> Support=new Dictionary<string,HashSet<string>>();
    internal void VotePerformer(string msg,string who){
        if(who==""||who=="0"||Regex.IsMatch(msg,"吗|？|不是|希望|想看|上次|下次|想听|没唱|没跳|如果|什么时候|点歌|以前"))return;
        foreach(var n in Trio)
            if(Regex.IsMatch(msg,n+@"(?:的|在|正在|这段|这个|这一句|这句|这首|又|来|也|好|真|太){0,3}(?:唱|跳|舞|开麦|高音|声音|独舞|独唱|歌声)|(?:主唱|领舞|轮到|这句是|这段是)"+n)){
                if(!Support.ContainsKey(n))Support[n]=new HashSet<string>();
                Support[n].Add(who);
            }
    }
    static string Host(string source)=>Actors.TryGetValue(Room(source),out var name)?name:Anchor(source);
    internal static string NormalizeCast(string names){
        var text=(names??"").Trim();
        if(text.Equals("A-SOUL",StringComparison.OrdinalIgnoreCase))return "A-SOUL";
        var set=Trio.Where(n=>text.Contains(n)).ToArray();
        if(set.Length==0)return text;
        if(Regex.Replace(text,@"贝拉|乃琳|嘉然|[、&×+，, /]","")!="")return text;
        return set.Length==3?"A-SOUL":string.Join("、",set);
    }
    static string CaptionTitle(string source,string track,string kind,string cast){
        string name=NormalizeCast(string.IsNullOrWhiteSpace(cast)?Host(source):cast);
        var tag=RecordingGroupTagService.Load(Path.GetDirectoryName(source));
        string eventName="";
        if(name=="A-SOUL" && (tag==null||tag.Members.All(Trio.Contains))){
            var anniversary=Regex.Match((tag?.Label??"")+" "+Path.GetFileName(Path.GetDirectoryName(source)),@"([一二三四五六七八九十\d]+)周年");
            if(anniversary.Success)eventName=anniversary.Value;
        }
        return "【"+name+eventName+"】《"+(track==""?"曲名待确认":track)+"》｜"+(kind=="翻唱"?"演唱":kind=="翻跳"?"舞蹈":kind);
    }
    static string RecordingTitle(string source){
        var folder=Path.GetDirectoryName(source);
        var name=Anchor(source);
        var stamp=Regex.Match(Path.GetFileName(source),@"(?<!\d)(20\d{6}-\d{6})(?!\d)");
        if(!DateTime.TryParseExact(stamp.Value,"yyyyMMdd-HHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
            return "";
        var tag=RecordingGroupTagService.Load(folder);
        int.TryParse(Room(source),out int id);
        var label=tag?.Label??name;
        var title=BiliUploadSettings.FormatVideoTitle(Path.GetFileName(folder),name,id,new DateTimeOffset(time));
        return Regex.Replace("【"+label+"】"+time.ToString("yyyy年MM月dd日")+title,@"【直播录像】|\[直播录像\]|直播录像","").TrimEnd();
    }
    bool Multi(string source){
        var tag=RecordingGroupTagService.Load(Path.GetDirectoryName(source));
        return tag!=null || Regex.IsMatch(Path.GetFileName(source),"团播|双播|多人|联动|团综|周年纪念直播|A-SOUL|谁是卧底",RegexOptions.IgnoreCase)
           || Trio.Any(n=>n!=Host(source)&&Path.GetFileName(source).Contains(n)) || Support.Any(k=>k.Value.Count>=3&&k.Key!=Host(source));
    }
    void MatchCast(string source,string vocal,List<(int begin,int end,string text)> rows,CancellationToken ct){
        Rows=rows;Singer.Clear();
        bool multi=Multi(source);
        Cast=multi?"":Host(source);CastIssue="";
        if(!Trio.Contains(Host(source))){
            if(multi){
                CastIssue="多人表演，请核对表演者";
                if(rows.Count>0&&Kind!="翻跳"&&Kind!="舞蹈"){
                    var lines=rows.Select(r=>new CaptionBook.Cue{Start=r.begin/100d,End=r.end/100d}).ToArray();
                    bool isolated=File.Exists(vocal);
                    SpeakerLibrary.Identify(isolated?vocal:source,isolated?0:Start,lines,false,ct,true);
                    ct.ThrowIfCancellationRequested();
                    for(int i=0;i<lines.Length;i++)if(!string.IsNullOrWhiteSpace(lines[i].Speaker))
                        Singer[rows[i].begin]=lines[i].Speaker;
                    if(Singer.Count>0)Cast=string.Join("、",Singer.Values.Where(n=>n!="合唱").Distinct());
                    if(Singer.ContainsValue("合唱"))CastIssue="有疑似合唱，请试听核对分句";
                }
            }
            return;
        }
        if(!multi)return;
        var tag=RecordingGroupTagService.Load(Path.GetDirectoryName(source));
        var hints=Support.Where(k=>k.Value.Count>=3).Select(k=>k.Key).ToArray();
        if(Kind=="翻跳" || Kind=="舞蹈"){
            Cast=NormalizeCast(string.Join("、",hints));
            CastIssue="多人舞蹈，请核对实际出镜成员";return;
        }
        bool byLine=rows.Count>0;
        var windows=byLine?rows.Select(r=>new[]{r.begin/100d,Math.Min(r.end/100d,r.begin/100d+7)}).ToList():
            Enumerable.Range(0,Math.Max(0,(End-Start)/6)).Select(i=>new[]{6d*i,6d*i+6}).ToList();
        bool separated=File.Exists(vocal);
        var found=Speakers(separated?vocal:source,separated?0:Start,End-Start,windows,ct,true);
        foreach(var pair in found)Singer[pair.Key-(separated?0:100*Start)]=pair.Value;
        var names=Singer.Values.Where(n=>n!="合唱").Distinct().ToArray();
        Cast=NormalizeCast(string.Join("、",names.Length==0?hints:names));
        if(names.Length==0 || names.Any(n=>Singer.Values.Count(a=>a==n)<2) ||
            (tag!=null && (tag.Members.Any(n=>!Trio.Contains(n)) || names.Any(n=>!tag.Members.Contains(n)))) ||
            hints.Except(names).Any() || (byLine && (!separated||rows.Any(r=>!Singer.ContainsKey(r.begin)))) ||
            (!byLine && (found.Count<4||found.Count<.8*windows.Count||names.Except(hints).Any())))
                CastIssue="表演者或分句声纹不确定，请核对";
        if(Singer.ContainsValue("合唱"))CastIssue="有疑似合唱，请试听核对分句";
        if(Kind=="唱跳" && (tag==null || tag.Members.Except(names).Any()))CastIssue="请确认是否还有伴舞";
    }
    internal string RolesText=>string.Join("\n",Rows.Select(r=>Time(r.begin)+" "+(Singer.TryGetValue(r.begin,out var n)?n:"?")+" "+r.text));
    internal void SetRoles(string text,CancellationToken ct){
        var input=text.Replace("\r","").TrimEnd().Split('\n');
        if(input.Length!=Rows.Count)throw new InvalidDataException("请保留所有分句和时间");
        var roles=new Dictionary<int,string>();
        for(int i=0;i<input.Length;i++){
            var row=Rows[i];var fields=input[i].Split(new[]{' '},3);
            if(fields.Length!=3 || fields[0]!=Time(row.begin) || fields[2]!=row.text || (fields[1].Length>24||string.IsNullOrWhiteSpace(fields[1])||fields[1]=="?"||fields[1].Any(char.IsControl)))
                throw new InvalidDataException("第 "+(i+1)+" 行只修改歌手名，请填写不含空格的昵称或合唱");
            roles[row.begin]=fields[1];
        }
        if(!MatchLyrics)throw new InvalidOperationException("请先打开歌词匹配。");
        var old=Singer;
        Singer=roles;
        try{SaveReview(Source,Stem,ReviewLyrics(Room(Source),Rows,Source,ct),ct);}
        catch{Singer=old;throw;}
        Mark("分句已保存，请预览",true);
    }
 }
}
