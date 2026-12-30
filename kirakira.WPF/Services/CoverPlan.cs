#nullable enable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;

namespace kirakira.WPF.Services
{
    internal enum CoverScope { Recording, Song, Duo, Group, Clip }

    public sealed partial class SongCut
    {
        // CDN images may be AVIF/WebP even if the recorder saved them as cover.jpg.
        // Only decode the still; never rewrite it or draw a title over it.
        internal static string? RecordingCover(string folder,string scratch,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path=Core.FolderCover.Find(folder);
            if(path==null)return null;
            using(var stream=File.OpenRead(path)){
                var header=new byte[12];
                int count=stream.Read(header,0,header.Length);
                if(count>=3 && header[0]==0xff && header[1]==0xd8 && header[2]==0xff)return path;
                if(count>=8 && header[0]==0x89 && header[1]=='P' && header[2]=='N' && header[3]=='G')return path;
            }
            Directory.CreateDirectory(scratch);
            var copy=Guid.NewGuid().ToString("N")+".png";
            Run(scratch,"-protocol_whitelist file -i \""+Path.GetFullPath(path)+"\" -an -frames:v 1 -pix_fmt rgb24 "+copy,
                output=>output.CopyTo(Stream.Null),token);
            var result=Path.Combine(scratch,copy);
            if(!File.Exists(result))throw new InvalidDataException("无法读取本场 cover，请检查原图或手动选择封面。");
            return result;
        }
    }

    internal sealed class CoverMatch
    {
        internal CoverScope Scope;
        internal string Name="",Members="",Title="",Date="",Room="",Clock="";
        internal bool IsGroup;
        internal string Kind=>Scope==CoverScope.Clip?"日常切片":Scope==CoverScope.Group?"团播":Scope==CoverScope.Duo?"双播":Scope==CoverScope.Song?"歌舞切片":"单播";
        internal static CoverMatch For(string video,string title,string name,DateTimeOffset date,string room){
            var folder=Path.GetDirectoryName(video)??"";
            // The saved programme tag wins even when a group broadcast was
            // recorded in a member's room, or the weekly schedule has changed.
            var tag=RecordingGroupTagService.Load(folder)??RecordingGroupTagService.Detect(name,title,date);
            var scope=tag?.Kind=="团播"?CoverScope.Group:tag?.Kind=="双播"?CoverScope.Duo:CoverScope.Recording;
            return new CoverMatch{
                IsGroup=scope==CoverScope.Group||scope==CoverScope.Duo,Scope=scope,Name=tag?.Label??name,Room=room,
                Members=tag==null?name:string.Join("、",tag.Members.Distinct()),
                Title=string.IsNullOrWhiteSpace(tag?.Title)?title:tag!.Title,
                Clock=(tag!=null && tag.Start!=default?tag.Start:date).ToString("HH:mm"),
                Date=(tag!=null && tag.Start!=default?tag.Start:date).ToString("yyyy.MM.dd")
            };
        }
        internal static CoverMatch Song(string path,string track,string cast){
            string who=string.IsNullOrWhiteSpace(cast)?SongCut.Anchor(path):cast;
            return new CoverMatch{Scope=CoverScope.Song,Title=track,Name=who,Members=who,Room=SongCut.Room(path),
                Clock=File.GetCreationTime(path).ToString("HH:mm"),IsGroup=who.IndexOfAny(new[]{'、','&','＆',',','，','/'})>=0,Date=File.GetCreationTime(path).ToString("yyyy.MM.dd")};
        }
        internal static CoverMatch Preview(string video){
            string folder=Path.GetDirectoryName(video)??"";
            return For(video,Path.GetFileName(folder),SongCut.Anchor(video),File.GetCreationTime(video),SongCut.Room(video));
        }
    }

    internal sealed class CoverPlan
    {
        internal static readonly string[] Choices={"原有自动封面","大字海报","左右分栏","透明相框 PNG","自定义底图"};
        internal static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"CoverTemplates");
        static string Config(CoverScope scope)=>Path.Combine(Root,scope switch{
            CoverScope.Clip=>"clip.json",CoverScope.Song=>"song.json",CoverScope.Duo=>"duo.json",CoverScope.Group=>"group.json",_=>"record.json"});
        internal static CoverPlan Default(CoverScope scope)=>scope switch{
            CoverScope.Group=>new CoverPlan{Mode=2,Head="{标题}",Byline="{主播}  ·  {日期} {时间}",Accent="#FC966E"},
            CoverScope.Song=>new CoverPlan{Mode=1,Accent="#FF99B3",Byline="{主播}  ·  {日期}"},
            CoverScope.Clip=>new CoverPlan{Mode=1,Accent="#6DFFE5",Byline="{主播}  ·  {日期}"},
            CoverScope.Duo=>new CoverPlan{Mode=1,Byline="{主播} · {日期}",Accent="#6DFFE5"},
            _=>new CoverPlan{Mode=1}
        };
        internal string Members="",Kind="",Clock="";
        internal bool IsGroup;
        internal void Bind(CoverMatch context){
            Members=context.Members;Kind=context.Kind;IsGroup=context.IsGroup;Clock=context.Clock;
        }
        public bool FanColor {get;set;}=true;
        public int WaitSeconds {get;set;}=60;
        public int Mode {get;set;}
        public int Align {get;set;}
        public string Asset {get;set;}="";
        public string Head {get;set;}="{标题}";
        public string Byline {get;set;}="{主播}  ·  {日期}";
        public string Accent {get;set;}="#FFCB62";
        [JsonIgnore] internal string Artwork=>string.IsNullOrEmpty(Asset)?"":Path.Combine(Root,Path.GetFileName(Asset));
        internal static string? SupportColor(string room,string name,bool group){
            if(name.StartsWith("A-SOUL",StringComparison.OrdinalIgnoreCase))return "#FC966E";
            if(group)return null;
            if(SongCut.Themes.TryGetValue(room,out var color))return "#"+color;
            return name switch{
                "贝拉" or "贝拉kira" or "贝拉Kira"=>"#DB7D74","嘉然" or "嘉然今天吃什么"=>"#E799B0",
                "乃琳" or "乃琳Queen"=>"#576690",_=>null};
        }
        internal static CoverPlan Load(CoverScope scope){
            var config=Config(scope);
            if(!File.Exists(config))return Default(scope);
            var plan=JsonConvert.DeserializeObject<CoverPlan>(File.ReadAllText(config));
            if(plan==null || plan.Mode<0 || plan.Mode>=Choices.Length || plan.Align<0 || plan.Align>3)
                throw new InvalidDataException("封面设置损坏，请重新保存模板。");
            return plan;
        }
        internal void Save(CoverScope scope,string file){
            var config=Config(scope);
            Directory.CreateDirectory(Root);
            if(Mode>=3 && !File.Exists(file))throw new IOException("请先导入模板图片。");
            if(Mode>=3 && file!=Artwork){
                var asset=Guid.NewGuid().ToString("N")+".png";
                using var bitmap=ReadImage(file);
                bitmap.Save(Path.Combine(Root,asset),ImageFormat.Png);
                Asset=asset;
            }
            kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(config,JsonConvert.SerializeObject(this));
        }
        internal static bool Transparent(string path){
            using var bitmap=ReadImage(path);
            for(int x=0;x<bitmap.Width;x+=Math.Max(1,bitmap.Width/80))
                for(int y=0;y<bitmap.Height;y+=Math.Max(1,bitmap.Height/45))
                    if(bitmap.GetPixel(x,y).A<245)return true;
            return false;
        }
        static Bitmap ReadImage(string path){
            if(new FileInfo(path).Length>32*1024*1024)throw new InvalidDataException("请选择小于 32 MB 的图片。");
            using var image=Image.FromFile(path);
            if((long)image.Width*image.Height>40000000)throw new InvalidDataException("图片尺寸过大，请导入 16:9 的模板。");
            return new Bitmap(image);
        }
        static void Fill(Graphics g,Image image,Rectangle rect){
            double f=Math.Max(rect.Width/(double)image.Width,rect.Height/(double)image.Height);
            float w=(float)(rect.Width/f),h=(float)(rect.Height/f);
            g.DrawImage(image,rect,(image.Width-w)/2,(image.Height-h)/2,w,h,GraphicsUnit.Pixel);
        }
        static void Fit(Graphics g,string value,RectangleF area,float max,Color color,bool right,CharacterRange[] names){
            if(string.IsNullOrWhiteSpace(value))return;
            using var format=new StringFormat{Alignment=right?StringAlignment.Far:StringAlignment.Near,
                LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.LineLimit};
            using var ink=new SolidBrush(color);
            if(names.Length>0)format.SetMeasurableCharacterRanges(names);
            using var shadow=new SolidBrush(Color.FromArgb(130,0,0,0));
            for(float px=max;px>=24;px-=2){
                using var font=new Font("Microsoft YaHei",px,FontStyle.Bold,GraphicsUnit.Pixel);
                if(max>50 && value.Length<=9 && px>40 && g.MeasureString(value,font).Width>area.Width)continue;
                if(px>24 && max<=50 && g.MeasureString(value,font).Width>area.Width)continue;
                if(px>24 && g.MeasureString(value,font,(int)area.Width,format).Height>area.Height)continue;
                var offset=area;offset.Offset(2,3);
                g.DrawString(value,font,shadow,offset,format);
                g.DrawString(value,font,Brushes.White,area,format);
                if(names.Length>0){
                    foreach(var region in g.MeasureCharacterRanges(value,font,area,format)){
                        using(region){
                            var saved=g.Save();
                            g.SetClip(region,CombineMode.Intersect);
                            g.DrawString(value,font,ink,area,format);
                            g.Restore(saved);
                        }
                    }
                }
                break;
            }
        }
        internal Bitmap Render(string frame,string artwork,string title,string name,string date,string room){
            const int w=1280,h=720;
            var rect=new Rectangle(0,0,w,h);
            bool right=Align%2==1,top=Align>=2;
            var accent=ColorTranslator.FromHtml(Accent);
            // Track placeholders rather than searching the expanded title for a matching name.
            string Expand(string s,out CharacterRange[] ranges){
                var spans=new System.Collections.Generic.List<CharacterRange>();
                int shift=0;
                var value=System.Text.RegularExpressions.Regex.Replace((s??"").Trim(),@"\{(标题|主播|成员|场次|日期|时间|房间号)\}",m=>{
                    var v=m.Groups[1].Value switch{"标题"=>title,"时间"=>Clock,"主播"=>name,"成员"=>Members.Length==0?name:Members,"场次"=>Kind,"日期"=>date,_=>room};
                    if(m.Value=="{主播}" && v.Length>0 && spans.Count<32)spans.Add(new CharacterRange(m.Index+shift,v.Length));
                    shift+=v.Length-m.Length;
                    return v;
                });
                ranges=spans.ToArray();return value;
            }
            var ink=FanColor?ColorTranslator.FromHtml(SupportColor(room,name,IsGroup||Kind=="团播"||Kind=="双播")??Accent):accent;
            using var background=Mode==4?ReadImage(artwork):File.Exists(frame)?ReadImage(frame):null;
            using var overlay=Mode==3?ReadImage(artwork):null;
            if(overlay!=null){
                bool transparent=false;
                for(int x=0;x<overlay.Width && !transparent;x+=Math.Max(1,overlay.Width/80))
                    for(int y=0;y<overlay.Height;y+=Math.Max(1,overlay.Height/45))
                        if(overlay.GetPixel(x,y).A<245){transparent=true;break;}
                if(!transparent)throw new InvalidDataException("相框需有透明区域。普通图片请选「自定义底图」。");
            }
            var result=new Bitmap(w,h,PixelFormat.Format24bppRgb);
            try{
                using var g=Graphics.FromImage(result);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                using var demo=new LinearGradientBrush(rect,Color.FromArgb(34,45,86),Color.FromArgb(190,105,128),25f);
                g.FillRectangle(demo,rect);
                if(background!=null)Fill(g,background,rect);
                bool split=Mode==2;
                var heading=Expand(Head,out var headNames);
                var byline=Expand(Byline,out var subNames);
                bool text=heading!="" || byline!="";
                bool song=Kind=="歌舞切片",clip=Kind=="日常切片"&&Mode==1;
                using var highlight=new SolidBrush(Kind=="团播"?ink:accent);
                if(split){
                    using var dim=new SolidBrush(Color.FromArgb(185,21,25,43));
                    g.FillRectangle(dim,rect);
                    using var navy=new SolidBrush(Color.FromArgb(21,25,43));
                    Point P(int x,int y)=>new Point(right?w-x:x,y);
                    g.FillPolygon(navy,new[]{P(0,0),P(660,0),P(542,h),P(0,h)});
                    g.FillPolygon(highlight,new[]{P(660,0),P(671,0),P(553,h),P(542,h)});
                    if(background!=null){
                        var photo=new Rectangle(right?42:518,157,720,405);
                        g.FillRectangle(Brushes.White,photo.X-5,photo.Y-5,photo.Width+10,photo.Height+10);
                        Fill(g,background,photo);
                    }
                }else if(text){
                    using var fade=new LinearGradientBrush(rect,Color.FromArgb(0,14,12,31),Color.FromArgb(232,14,12,31),top?270f:90f);
                    fade.Blend=new Blend{Positions=new[]{0f,.36f,1f},Factors=new[]{0f,.04f,1f}};
                    g.FillRectangle(fade,rect);
                }
                if(overlay!=null)g.DrawImage(overlay,rect);
                if(text){
                    int x=right?w-64:64,span=split?423:1152;
                    int y=top?68:split?255:365;
                    if(clip){
                        g.FillPolygon(highlight,new[]{new Point(x,y+24),new Point(x+12,y+24),new Point(x-4,y+83),new Point(x-16,y+83)});
                        x+=right?-28:28;span-=28;
                    }else if(!song&&(split||Mode==1))g.FillRectangle(highlight,right?x-90:x,y,90,10);
                    int left=right?x-span:x;
                    Fit(g,byline,new RectangleF(left,y+24,span,60),split?32:38,ink,right,subNames);
                    Fit(g,heading,new RectangleF(left,y+79,span,split?183:194),split?72:song?104:clip?92:84,ink,right,headNames);
                }
                return result;
            }catch{result.Dispose();throw;}
        }

        // Isolate frame selection from existing cover.jpg and from the recording
        // cleanup routine. A user-selected still is never rewritten.
        internal static string Extract(string video,string scratch,CancellationToken token){
            Directory.CreateDirectory(scratch);
            var frame=SongCut.MakeCover(video,scratch,"","","",true,token);
            if(frame==null)throw new IOException("无法抽取封面，请换一个可播放的视频。");
            return frame;
        }
        internal static void Clean(string folder){
            try{
                if(!Directory.Exists(folder))return;
                foreach(var path in Directory.EnumerateFiles(folder)){
                    var ext=Path.GetExtension(path).ToLowerInvariant();
                    if(ext==".jpg"||((ext==".png"||ext==".webp"||ext==".jpeg"||ext=="")&&Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out _)))
                        File.Delete(path);
                }
                Directory.Delete(folder,false);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        internal static string Scratch()=>Path.Combine(Path.GetTempPath(),"kirakira-cover-"+Guid.NewGuid().ToString("N"));
        internal string Generate(string video,string scratch,CoverMatch match,CancellationToken token){
            Bind(match);
            return Mode==0?Extract(video,scratch,token):Make(video,scratch,match.Title,match.Name,match.Date,match.Room,token);
        }
        internal string Make(string video,string scratch,string title,string name,string date,string room,CancellationToken token){
            Directory.CreateDirectory(scratch);
            var frame=Mode==4?"":Extract(video,scratch,token);
            token.ThrowIfCancellationRequested();
            using var result=Render(frame,Artwork,title,name,date,room);
            var path=Path.Combine(scratch,"result.jpg");
            result.Save(path,ImageFormat.Jpeg);
            return path;
        }
    }
}
