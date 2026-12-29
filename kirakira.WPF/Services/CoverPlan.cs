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
    internal sealed class CoverPlan
    {
        internal static readonly string[] Choices={"原有自动封面","大字海报","左右分栏","透明相框 PNG","自定义底图"};
        internal static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"CoverTemplates");
        static string Config(bool song)=>Path.Combine(Root,song?"song.json":"record.json");
        public int Mode {get;set;}
        public int Align {get;set;}
        public string Asset {get;set;}="";
        public string Head {get;set;}="{标题}";
        public string Byline {get;set;}="{主播}  ·  {日期}";
        public string Accent {get;set;}="#FFCB62";
        [JsonIgnore] internal string Artwork=>string.IsNullOrEmpty(Asset)?"":Path.Combine(Root,Path.GetFileName(Asset));
        internal static CoverPlan Load(bool song){
            if(!File.Exists(Config(song)))return new CoverPlan();
            var plan=JsonConvert.DeserializeObject<CoverPlan>(File.ReadAllText(Config(song)));
            if(plan==null || plan.Mode<0 || plan.Mode>=Choices.Length || plan.Align<0 || plan.Align>3)
                throw new InvalidDataException("封面设置损坏，请重新保存模板。");
            return plan;
        }
        internal void Save(bool song,string file){
            Directory.CreateDirectory(Root);
            if(Mode>=3 && !File.Exists(file))throw new IOException("请先导入模板图片。");
            if(Mode>=3 && file!=Artwork){
                var asset=Guid.NewGuid().ToString("N")+".png";
                using var bitmap=ReadImage(file);
                bitmap.Save(Path.Combine(Root,asset),ImageFormat.Png);
                Asset=asset;
            }
            kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(Config(song),JsonConvert.SerializeObject(this));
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
        static void Fit(Graphics g,string value,RectangleF area,float max,Color color,bool right){
            if(string.IsNullOrWhiteSpace(value))return;
            using var format=new StringFormat{Alignment=right?StringAlignment.Far:StringAlignment.Near,
                LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.LineLimit};
            using var ink=new SolidBrush(color);
            using var shadow=new SolidBrush(Color.FromArgb(130,0,0,0));
            for(float px=max;px>=24;px-=2){
                using var font=new Font("Microsoft YaHei",px,FontStyle.Bold,GraphicsUnit.Pixel);
                if(px>24 && g.MeasureString(value,font,(int)area.Width,format).Height>area.Height)continue;
                var offset=area;offset.Offset(2,3);
                g.DrawString(value,font,shadow,offset,format);
                g.DrawString(value,font,ink,area,format);
                break;
            }
        }
        internal Bitmap Render(string frame,string artwork,string title,string name,string date,string room){
            const int w=1280,h=720;
            var rect=new Rectangle(0,0,w,h);
            bool right=Align%2==1,top=Align>=2;
            var accent=ColorTranslator.FromHtml(Accent);
            string Expand(string s)=>System.Text.RegularExpressions.Regex.Replace(s??"",@"\{(标题|主播|日期|房间号)\}",
                m=>m.Groups[1].Value switch{"标题"=>title,"主播"=>name,"日期"=>date,_=>room});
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
                var heading=Expand(Head).Trim();
                var byline=Expand(Byline).Trim();
                bool text=heading!="" || byline!="";
                using var highlight=new SolidBrush(accent);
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
                    if(split || Mode==1)g.FillRectangle(highlight,right?x-90:x,y,90,10);
                    int left=right?x-span:x;
                    Fit(g,byline,new RectangleF(left,y+24,span,60),split?32:38,accent,right);
                    Fit(g,heading,new RectangleF(left,y+87,span,split?196:194),split?72:84,Color.White,right);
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
                foreach(var jpg in Directory.EnumerateFiles(folder,"*.jpg"))File.Delete(jpg);
                Directory.Delete(folder,false);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        internal static string Scratch()=>Path.Combine(Path.GetTempPath(),"kirakira-cover-"+Guid.NewGuid().ToString("N"));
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
