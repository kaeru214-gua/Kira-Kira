using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace kirakira.WPF.Services
{
    // Preserve Unicode, including variation selectors, flags, modifiers and ZWJ sequences.
    public static class EmojiText
    {
        public static readonly DependencyProperty ChatProperty = DependencyProperty.RegisterAttached(
            "Chat",typeof(object),typeof(EmojiText),new PropertyMetadata(null,Changed));
        public static object GetChat(DependencyObject owner)=>owner.GetValue(ChatProperty);
        public static void SetChat(DependencyObject owner,object value)=>owner.SetValue(ChatProperty,value);
        static void AddBadge(TextBlock block,string label,string hint,Color color)
        {
            var badge=new Border
            {
                Background=new SolidColorBrush(color), CornerRadius=new CornerRadius(4),
                Padding=new Thickness(4,1,4,1), Margin=new Thickness(0,0,4,0),
                ToolTip=hint+" · "+label,
                Child=new TextBlock { Text=label, Foreground=Brushes.White, FontSize=11,
                    FontWeight=FontWeights.SemiBold, MaxWidth=100, TextTrimming=TextTrimming.CharacterEllipsis }
            };
            block.Inlines.Add(new InlineUIContainer(badge){BaselineAlignment=BaselineAlignment.Center});
        }

        static void Changed(DependencyObject owner,DependencyPropertyChangedEventArgs e)
        {
            var block=(TextBlock)owner;
            block.Inlines.Clear();
            if(e.NewValue is not Controls.NativeLiveWindow.ChatEntry entry)return;
            // Inline SC cards have a separate sender and amount header.
            if(entry.IsSuperChat){Append(block,entry.Text);return;}
            if(entry.UserLevel>0)
                AddBadge(block,"UL " + entry.UserLevel,"直播用户等级",Color.FromRgb(56,95,153));
            if(entry.MedalName.Length>0)
            {
                var color=entry.MedalLevel>=30 ? Color.FromRgb(161,65,106)
                    : entry.MedalLevel>=20 ? Color.FromRgb(105,76,174) : Color.FromRgb(15,116,131);
                AddBadge(block,entry.MedalName+(entry.MedalLevel>0 ? " "+entry.MedalLevel : ""),"粉丝勋章",color);
            }
            var user=new Run(entry.User+"："){FontWeight=FontWeights.SemiBold};
            user.SetResourceReference(TextElement.ForegroundProperty,"MacAccentBrush");
            block.Inlines.Add(user);
            if(entry.Picture==null){Append(block,entry.Text);return;}
            var text=entry.Text.Trim();
            var tag=System.Text.RegularExpressions.Regex.Match(text,@"(?:\[[^\[\]]{1,40}\]|【[^】]{1,40}】)$");
            if(tag.Success)text=text.Substring(0,tag.Index);
            if(text.Length>0)Append(block,text);
            var icon=new System.Windows.Controls.Image{Width=text.Length==0?38:25,Height=text.Length==0?38:25,Margin=new Thickness(2,0,0,0)};
            try{
                var image=new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit();image.DecodePixelWidth=80;image.UriSource=entry.Picture;image.EndInit();
                icon.Source=image;
                block.Inlines.Add(new InlineUIContainer(icon){BaselineAlignment=BaselineAlignment.Center});
            }catch{if(tag.Success)Append(block,tag.Value);}
        }
        // WPF shapes the original Unicode sequence, but does not paint COLR layers.
        // Read the default palette from the installed font only, without an image service.
        sealed class Palette
        {
            readonly GlyphTypeface face;
            readonly byte[] data;
            readonly int bases, layers, count, colors;
            int U16(int p)=>data[p]*256+data[p+1];
            int U32(int p)=>checked(U16(p)*65536+U16(p+2));
            int Table(string tag)
            {
                for(int i=0;i<U16(4);i++){
                    int p=12+i*16;
                    if(System.Text.Encoding.ASCII.GetString(data,p,4)==tag)return U32(p+8);
                }
                throw new System.IO.InvalidDataException();
            }
            readonly Typeface type=new Typeface("Segoe UI Emoji");
            public Palette()
            {
                if(!type.TryGetGlyphTypeface(out face))throw new InvalidOperationException();
                using var stream=face.GetFontStream();
                using var memory=new System.IO.MemoryStream();
                stream.CopyTo(memory);
                data=memory.ToArray();
                int colr=Table("COLR"),cpal=Table("CPAL");
                bases=colr+U32(colr+4);layers=colr+U32(colr+8);count=U16(colr+2);
                colors=cpal+U32(cpal+8)+U16(cpal+12)*4;
            }
            public ImageSource Render(string text)
            {
                var shape=new DrawingGroup();
                using(var dc=shape.Open()){
                    var line=new FormattedText(text,System.Globalization.CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,type,64,Brushes.Black,1);
                    dc.DrawText(line,new Point());
                }
                var group=new DrawingGroup();
                System.Collections.Generic.IEnumerable<GlyphRunDrawing> Runs(DrawingGroup group)
                {
                    foreach(var child in group.Children)
                    {
                        if(child is GlyphRunDrawing item) yield return item;
                        else if(child is DrawingGroup nested)
                            foreach(var part in Runs(nested)) yield return part;
                    }
                }
                using(var dc=group.Open())
                foreach(var drawing in Runs(shape))
                {
                    var run=drawing.GlyphRun;
                    if(run.GlyphTypeface.FontUri!=face.FontUri)return null;
                    double pen=run.BaselineOrigin.X;
                    for(int slot=0;slot<run.GlyphIndices.Count;slot++)
                    {
                        int glyph=run.GlyphIndices[slot];
                        var offset=run.GlyphOffsets==null ? new Point() : run.GlyphOffsets[slot];
                        double x=pen+offset.X;
                        pen+=run.AdvanceWidths[slot];
                        if(glyph==3)continue;
                        int lo=0,hi=count;
                        while(lo<hi){
                            int mid=(lo+hi)/2;
                            if(U16(bases+mid*6)<glyph)lo=mid+1;else hi=mid;
                        }
                        int record=bases+lo*6;
                        if(lo==count || U16(record)!=glyph)return null;
                        dc.PushTransform(new TranslateTransform(x,run.BaselineOrigin.Y-offset.Y));
                        for(int i=0;i<U16(record+4);i++){
                            int layer=layers+(U16(record+2)+i)*4;
                            int index=U16(layer+2),p=colors+4*index;
                            var color=index==65535?Colors.Black:Color.FromArgb(data[p+3],data[p+2],data[p+1],data[p]);
                            dc.DrawGeometry(new SolidColorBrush(color),null,face.GetGlyphOutline((ushort)U16(layer),64,64));
                        }
                        dc.Pop();
                    }
                }
                if(group.Bounds.IsEmpty)return null;
                var image=new DrawingImage(group);image.Freeze();return image;
            }
        }
        static readonly Lazy<Palette> palette=new Lazy<Palette>(()=>new Palette());
        static readonly System.Collections.Generic.Dictionary<string,ImageSource> pictures=new();
        static readonly Lazy<System.IO.Compression.ZipArchive> fallback=new Lazy<System.IO.Compression.ZipArchive>(()=>
            new System.IO.Compression.ZipArchive(typeof(EmojiText).Assembly.GetManifestResourceStream("kirakira.EmojiFallback.zip"),
                System.IO.Compression.ZipArchiveMode.Read));
        static ImageSource OfflineEmoji(string text)
        {
            var codes=new System.Collections.Generic.List<string>();
            for(int i=0;i<text.Length;i++){
                int cp=char.ConvertToUtf32(text,i);
                if(cp>65535)i++;
                codes.Add(cp.ToString("x"));
            }
            var pack=fallback.Value;
            var entry=pack.GetEntry(string.Join("-",codes)+".png");
            if(entry==null){
                codes.RemoveAll(c=>c=="fe0f");
                entry=pack.GetEntry(string.Join("-",codes)+".png");
            }
            if(entry==null)return null;
            using var stream=entry.Open();
            using var buffer=new System.IO.MemoryStream();
            stream.CopyTo(buffer);
            buffer.Position=0;
            var bitmap=System.Windows.Media.Imaging.BitmapFrame.Create(buffer,
                System.Windows.Media.Imaging.BitmapCreateOptions.None,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            bitmap.Freeze();return bitmap;
        }

        static void AddEmoji(TextBlock block,string text)
        {
            if(!pictures.TryGetValue(text,out var source)){
                try { source=palette.Value.Render(text); }
                catch(Exception){source=null;}
                if(source==null){
                    try { source=OfflineEmoji(text); }
                    catch(Exception){source=null;}
                }
                if(pictures.Count>=384)pictures.Clear();
                pictures[text]=source;
            }
            if(source==null){
                block.Inlines.Add(new Run(text){FontFamily=EmojiFont,FontWeight=FontWeights.Normal,FontStyle=FontStyles.Normal});
                return;
            }
            double size=block.FontSize*1.12;
            var image=new Image{Source=source,Width=size,Height=size,Stretch=Stretch.Uniform,IsHitTestVisible=false};
            System.Windows.Automation.AutomationProperties.SetName(image,text);
            block.Inlines.Add(new InlineUIContainer(image){BaselineAlignment=BaselineAlignment.Center});
        }
        static readonly FontFamily EmojiFont = new FontFamily("Segoe UI Emoji, Segoe UI Symbol, Microsoft YaHei UI");
        static bool Emoji(int c) => c>=0x1f000 && c<=0x1faff || c>=0x2600 && c<=0x27bf ||
            c>=0x2300 && c<=0x23ff || c>=0x2b00 && c<=0x2bff || c==0x3030 || c==0x3297 || c==0x3299;
        public static void Append(TextBlock b,string text)
        {
            if(string.IsNullOrEmpty(text))return;
            int start=0;
            for(int i=0;i<text.Length;)
            {
                int cp=char.IsSurrogatePair(text,i)?char.ConvertToUtf32(text,i):text[i];
                int len=cp>65535?2:1;
                bool emoji=Emoji(cp) || i+len<text.Length && (text[i+len]=='\ufe0f'||text[i+len]=='\u20e3');
                if(!emoji){i+=len;continue;}
                if(i>start)b.Inlines.Add(new Run(text.Substring(start,i-start)));
                start=i;
                i+=len;
                while(i<text.Length)
                {
                    cp=char.IsSurrogatePair(text,i)?char.ConvertToUtf32(text,i):text[i];
                    if(cp>=0x1f1e6 && cp<=0x1f1ff && i==start+2 && char.IsSurrogatePair(text,start) &&
                       char.ConvertToUtf32(text,start)>=0x1f1e6 && char.ConvertToUtf32(text,start)<=0x1f1ff) { i+=2;continue; }
                    if(!(cp>=0x1f3fb && cp<=0x1f3ff) && cp!=0x200d && cp!=0xfe0f && cp!=0xfe0e && cp!=0x20e3 &&
                       !(cp>=0xe0020 && cp<=0xe007f) && text[i-1]!='\u200d')break;
                    i+=cp>65535?2:1;
                }
                AddEmoji(b,text.Substring(start,i-start));
                start=i;
            }
            if(start<text.Length)b.Inlines.Add(new Run(text.Substring(start)));
        }
    }
}
