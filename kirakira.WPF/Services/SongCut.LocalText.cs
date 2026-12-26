using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Collections.Generic;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static bool Snsd(string artist)=>new[]{"girlsgeneration","소녀시대","少女时代","snsd"}.Select(Clean).Contains(Clean(artist));
        internal static bool StarTitle(string title)
        {
            var key=Clean(title);
            return key=="星之所在" || key=="星の在り処" || key=="星の在り处" ||
                key=="星の在処" || key=="星の在处" || key=="星のありか" || key=="星の在りか" ||
                key=="hoshinoarika" || key=="星の在り処星之所在" || key=="星之所在星の在り処";
        }
        static bool SameTitle(string left,string right)
        {
            var a=Clean(left);var b=Clean(right);
            if(a.Length==0||b.Length==0)return false;
            if(a==b||StarTitle(left)&&StarTitle(right))return true;
            bool Variant(string raw,string expected){
                if(Regex.IsMatch(raw,@"(?i)\b(?:bgm|karaoke|instrumental|piano|guitar|remix|acoustic)\b|口琴|伴奏|纯音乐|オルゴール"))return false;
                foreach(var part in Regex.Split(raw,@"[（()）【】\[\]]")){
                    if(Regex.IsMatch(part,@"(?i)^(live|ver\.?|version|edit|cover|official)$"))continue;
                    if(Clean(part)==expected)return true;
                }
                return false;
            }
            return Variant(left,b)||Variant(right,a);
        }
        static bool SameRelease(string a,string singer,string b,string other){
            bool group=Snsd(singer)&&Snsd(other);
            if(!group && !SameArtist(singer,other))return false;
            if(SameTitle(a,b))return true;
            bool Genie(string name)=>new[]{"genie","说出你的愿望","说出你的愿望吧","소원을말해봐","소원을말해봐genie","genie소원을말해봐"}.Select(Clean).Contains(Clean(name));
            return group && Genie(a) && Genie(b);
        }
        string[] EmbeddedText(string dir,CancellationToken ct){
            if(!Directory.Exists(dir)||string.IsNullOrWhiteSpace(Artist))return Array.Empty<string>();
            try{
                var paths=Directory.EnumerateFiles(dir).Where(p=>Regex.IsMatch(p,@"(?i)\.(mp3|flac|m4a|ogg|opus|mp4|lrc)$"))
                    .Where(p=>{
                        var names=Path.GetFileNameWithoutExtension(p).Split(new[]{" - "},StringSplitOptions.None);
                        return names.Length==2 && SameRelease(Track,Artist,names[1],names[0]);
                    }).OrderByDescending(p=>Path.GetExtension(p).ToLowerInvariant()==".lrc").Take(10);
                foreach(var path in paths){
                    ct.ThrowIfCancellationRequested();
                    try{
                        string raw;
                        if(Path.GetExtension(path).ToLowerInvariant()==".lrc"){
                            if(new FileInfo(path).Length>1000000)continue;
                            raw=File.ReadAllText(path);
                        }else{
                            using(var bytes=new MemoryStream()){
                                Run(dir,$"-i \"{path}\" -map_metadata 0 -f ffmetadata pipe:1",s=>{
                                    var block=new byte[8192];int n;
                                    while((n=s.Read(block,0,block.Length))>0){
                                        if(bytes.Length+n>2000000)throw new IOException();
                                        bytes.Write(block,0,n);
                                    }
                                },ct);
                                var tags=Encoding.UTF8.GetString(bytes.ToArray()).Replace("\r","").Replace("\\\n","\u0001").Split('\n');
                                string Value(string field)=>tags.FirstOrDefault(x=>Regex.IsMatch(x,"(?i)^"+field+"="))?.Split(new[]{'='},2)[1].Replace('\u0001','\n')??"";
                                var title=Value("title");var artist=Value("artist");
                                if(!SameRelease(Track,Artist,title==""?Track:title,artist==""?Artist:artist))continue;
                                raw=Value(@"(?:lyrics(?:-[a-z]+)?|unsyncedlyrics|syncedlyrics|uslt)");
                            }
                        }
                        if(TextLines(raw).Length>=2)return raw.Replace("\r","").Split('\n');
                    }catch(IOException) when(!ct.IsCancellationRequested){}
                }
            }catch(Exception ex) when(!ct.IsCancellationRequested){Serilog.Log.Debug(ex,"Local lyric metadata unavailable");}
            return Array.Empty<string>();
        }
        // Two ASR tracks are correlated. Their agreement produces a draft only.
        void LiveDraft(string mix,string voice,CancellationToken ct){
            if(draftRows.Count!=0||singingActivity==null)return;
            int Cs(string t)=>(int)Math.Round(TimeSpan.Parse(t.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalMilliseconds/10);
            var cues=new List<(int a,int b,string text)>[2];
            for(int k=0;k<2;k++){
                cues[k]=new List<(int,int,string)>();
                foreach(Match m in Regex.Matches((k==0?mix:voice).Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)")){
                    string text=m.Groups[3].Value.Trim();
                    int a=Cs(m.Groups[1].Value),b=Math.Min(Cs(m.Groups[2].Value),(End-Start)*100);
                    if(b-a>=30 && b-a<=1200 && Clean(text).Length>=4 && text.Length<=120)cues[k].Add((a,b,text));
                }
            }
            var all=cues.SelectMany(x=>x).Select(x=>x.text).ToArray();
            var keys=Readings(all,LanguageOf(all),ct);
            for(int i=0;i<cues[0].Count;i++){
                ct.ThrowIfCancellationRequested();
                var row=cues[0][i];
                string nearby=string.Concat(cues[1].Select((x,j)=>Math.Min(row.b,x.b)-Math.Max(row.a,x.a)>=20?keys[cues[0].Count+j]:""));
                if(Similar(keys[i],nearby)<.8)continue;
                int a=row.a/4,b=Math.Min(row.b/4,singingActivity.Length);
                while(a<b&&!singingActivity[a])a++;
                while(b>a&&!singingActivity[b-1])b--;
                if(b-a>=8 && singingActivity.Skip(a).Take(b-a).Count(x=>x)>=(b-a)/3)
                    draftRows.Add((a*4,b*4,row.text));
            }
        }
    }
}
