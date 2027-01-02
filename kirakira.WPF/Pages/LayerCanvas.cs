#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    // This Canvas lives inside VideoView's overlay HWND. Never use the page size
    // for dragging: only the displayed picture represents coordinates in the MP4.
    public sealed class LayerCanvas : Canvas
    {
        readonly List<VisualLayer> items=new();
        double aspect=16d/9,clock;
        internal Action<string>? Error;
        internal Action<ClipLayer>? Selected;
        internal Action<ClipLayer>? Scaled;
        readonly Border outline=new Border { IsHitTestVisible=false,BorderThickness=new Thickness(2),CornerRadius=new CornerRadius(4),Visibility=Visibility.Collapsed };
        ClipLayer? active;
        internal bool Snap;
        internal ClipLayer? EndEditor;
        static double Align(double p,double size,double span){
            foreach(double target in new[]{0,(1-size)/2,1-size})
                if(Math.Abs(p-target)*span<6)return target;
            return p;
        }
        internal void Highlight(ClipLayer? data){
            active=data;
            var view=items.FirstOrDefault(i=>i.Data==active);
            if(view==null)outline.Visibility=Visibility.Collapsed;
            else view.Place();
        }
        internal static BitmapSource? Thumbnail(ClipLayer data){
            if(data.Caption||data.Zoom)return null;
            if(data.Sound){
                try{
                    var peaks=ClipWave.Peaks(data.FileName,0,Math.Min(10,Math.Max(.1,data.SoundLength)),36,CancellationToken.None);
                    var img=new byte[36*32*4];int top=Math.Max(1,peaks.Max());
                    for(int x=0;x<36;x++){
                        int h=Math.Max(1,peaks[x]*15/top);
                        for(int y=16-h;y<=16+h;y++){
                            int at=4*(36*y+x);img[at]=170;img[at+1]=144;img[at+2]=105;img[at+3]=255;
                        }
                    }
                    var bitmap=BitmapSource.Create(36,32,96,96,PixelFormats.Bgra32,null,img,144);bitmap.Freeze();return bitmap;
                }catch(Exception){return null;}
            }
            using var reader=new FrameReader(data,16d/9);
            return reader.Get(0,CancellationToken.None).source;
        }
        internal void PutAt(ClipLayer data,Point point){
            var r=Picture;
            if(r.Width<1||r.Height<1)return;
            double x=(point.X-r.X)/r.Width,y=(point.Y-r.Y)/r.Height;
            if(data.Sound||data.Zoom)return;
            if(data.Caption){
                data.X=Math.Max(-.4,Math.Min(.4,x-.5));
                data.Y=Math.Max(-.82,Math.Min(.05,y-.9));
            }else{
                data.X=x-data.Width/2;data.Y=y-data.Width*aspect/data.Aspect/2;
                Resize(data,data.Width);
            }
        }
        internal ClipLayer[] Snapshot()=>items.Select(x=>x.Data.Copy()).ToArray();
        internal double Aspect {
            get=>aspect;
            set{if(value>0 && Math.Abs(value-aspect)>.0001){aspect=value;ArrangePicture();}}
        }
        public LayerCanvas()
        {
            ClipToBounds=true;
            outline.SetResourceReference(Border.BorderBrushProperty,"MacAccentBrush");
            SetZIndex(outline,5);Children.Add(outline);
            SizeChanged+=(_,__)=>ArrangePicture();
            Unloaded+=(_,__)=>{foreach(var item in items)item.Stop();};
        }
        internal Rect Picture{
            get{
                double w=Math.Min(ActualWidth,ActualHeight*aspect),h=w/aspect;
                return new Rect((ActualWidth-w)/2,(ActualHeight-h)/2,w,h);
            }
        }
        void ArrangePicture(){
            var r=Picture; Clip=new RectangleGeometry(r);
            foreach(var item in items)item.Place();
        }
        internal void Add(ClipLayer data){
            var item=new VisualLayer(this,data);
            items.Add(item);Children.Add(item.View);item.Place();item.Update(clock);
        }
        internal void Reorder(ClipLayer data,bool front){
            var item=items.FirstOrDefault(x=>x.Data==data);
            if(item==null)return;
            items.Remove(item);
            int index=front?items.Count:0;
            items.Insert(index,item);
            data.StackMove=front?1:-1;
            SetZIndex(item.View,data.DisplayOrder);
            Children.Remove(item.View);
            if(front)Children.Add(item.View);else Children.Insert(0,item.View);
        }
        internal void MoveLayer(int from,int to){
            var part=items[from];
            items.RemoveAt(from);items.Insert(to,part);
            foreach(var current in items){
                if(!current.Data.Mask&&!current.Data.Zoom){
                    current.Data.StackMove=1;
                    SetZIndex(current.View,current.Data.DisplayOrder);
                }
            }
            Children.Remove(part.View);
            if(to==0)Children.Insert(0,part.View);
            else Children.Insert(Children.IndexOf(items[to-1].View)+1,part.View);
        }
        internal void Remove(ClipLayer data){
            var item=items.FirstOrDefault(x=>x.Data==data);
            if(item==null)return;
            item.Stop();items.Remove(item);Children.Remove(item.View);
            if(active==data)Highlight(null);
        }
        internal void ClearLayers(){
            foreach(var item in items)item.Stop();
            items.Clear();Children.Clear();Children.Add(outline);Highlight(null);clock=0;
        }
        internal void ShowTime(double time){
            clock=Math.Max(0,time);
            foreach(var item in items)item.Update(clock);
        }
        internal void Refresh(ClipLayer data){
            foreach(var item in items.Where(x=>x.Data==data)){
                item.Stop();item.Place();item.Update(clock);
            }
        }
        internal void Resize(ClipLayer item,double width){
            item.Width=Math.Min(Math.Min(.95,.95*item.Aspect/aspect),Math.Max(.03,width));
            item.X=Math.Max(0,Math.Min(item.X,1-item.Width));
            item.Y=Math.Max(0,Math.Min(item.Y,1-item.Width*aspect/item.Aspect));
            if(item.ToX.HasValue){
                item.ToX=Math.Max(0,Math.Min(item.ToX.Value,1-item.Width));
                item.ToY=Math.Max(0,Math.Min(item.ToY??0,1-item.Width*aspect/item.Aspect));
            }
            ArrangePicture();
        }

        internal void ScaleAtCenter(ClipLayer data,double width){
            data.PathX=data.PathY=null;
            var w=data.Width;var x=data.X;var y=data.Y;
            Resize(data,width);
            var shift=(w-data.Width)/2;
            data.X=x+shift;data.Y=y+shift*aspect/data.Aspect;
            Resize(data,data.Width);
            Scaled?.Invoke(data);
        }

        sealed class VisualLayer
        {
            readonly LayerCanvas owner;
            internal readonly ClipLayer Data;
            internal readonly Image View=new Image{Stretch=Stretch.Fill,Cursor=Cursors.SizeAll};
            Point origin;
            double initialX,initialY;
            Rect ink=new Rect(0,0,1,1);
            int wanted=-1,shown=-1;
            bool failed;
            CancellationTokenSource? reading;
            FrameReader? pipe;
            internal VisualLayer(LayerCanvas parent,ClipLayer data){
                owner=parent;Data=data;
                SetZIndex(View,Data.DisplayOrder);
                View.MouseLeftButtonDown+=(_,e)=>{
                    if(Data.Pinned){owner.Selected?.Invoke(Data);e.Handled=true;return;}
                    origin=e.GetPosition(owner);
                    initialX=owner.EndEditor==Data?Data.ToX??Data.X:Data.X;
                    initialY=owner.EndEditor==Data?Data.ToY??Data.Y:Data.Y;
                    View.CaptureMouse();owner.Selected?.Invoke(Data);e.Handled=true;
                };
                View.MouseMove+=(_,e)=>{
                    var r=owner.Picture;
                    if(!View.IsMouseCaptured || r.IsEmpty || r.Width<1)return;
                    var delta=e.GetPosition(owner)-origin;
                    double w=Data.Caption?ink.Width:Data.Width;
                    double h=Data.Caption?ink.Height:Data.Width*owner.aspect/Data.Aspect;
                    double x=Data.Caption?ink.X:0,y=Data.Caption?ink.Y:0;
                    double px=initialX+delta.X/r.Width+x,py=initialY+delta.Y/r.Height+y;
                    if(owner.Snap && (Keyboard.Modifiers & ModifierKeys.Shift)==0){
                        px=Align(px,w,r.Width);py=Align(py,h,r.Height);
                    }
                    px=Math.Max(0,Math.Min(1-w,px))-x;py=Math.Max(0,Math.Min(1-h,py))-y;
                    Data.PathX=Data.PathY=null;
                    if(owner.EndEditor==Data){Data.ToX=px;Data.ToY=py;}
                    else {Data.X=px;Data.Y=py;}
                    Place();e.Handled=true;
                };
                View.MouseLeftButtonUp+=(_,e)=>{View.ReleaseMouseCapture();e.Handled=true;};
                View.MouseWheel+=(_,e)=>{
                    if(Data.Caption||Data.Pinned)return;
                    owner.Selected?.Invoke(Data);owner.ScaleAtCenter(Data,Data.Width*(e.Delta>0?1.12:1/1.12));e.Handled=true;
                };
            }
            internal void Place(){
                var r=owner.Picture;
                View.Width=r.Width*(Data.Caption?ink.Width:Data.Width);
                View.Height=Data.Caption?r.Height*ink.Height:View.Width/Data.Aspect;
                double time=owner.EndEditor==Data?Data.End:View.IsMouseCaptured?Data.Start:owner.clock;
                if(Data.Transform){
                    var change=new TransformGroup();
                    double scale=Data.ScaleAt(time);
                    change.Children.Add(new ScaleTransform(scale,scale));
                    change.Children.Add(new RotateTransform(Data.RotateAt(time)));
                    View.RenderTransformOrigin=new Point(.5,.5);View.RenderTransform=change;
                }else View.RenderTransform=Transform.Identity;
                SetLeft(View,r.Left+(Data.AtX(time)+(Data.Caption?ink.X:0))*r.Width);
                SetTop(View,r.Top+(Data.AtY(time)+(Data.Caption?ink.Y:0))*r.Height);
                if(owner.active==Data){
                    owner.outline.Width=View.Width+4;owner.outline.Height=View.Height+4;
                    SetLeft(owner.outline,GetLeft(View)-2);SetTop(owner.outline,GetTop(View)-2);
                    owner.outline.Visibility=View.Source!=null && View.Visibility==Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            internal void Stop(){
                reading?.Cancel(); reading=null;
                pipe?.Dispose(); pipe=null;shown=-1;failed=false;View.Source=null;
            }
            internal void Update(double time){
                if(Data.Sound||Data.Zoom){View.Visibility=Visibility.Collapsed;return;}
                if(!Data.Visible(time)){View.Visibility=Visibility.Hidden;if(owner.active==Data)owner.outline.Visibility=Visibility.Collapsed;return;}
                if(View.Visibility!=Visibility.Visible){View.Visibility=Visibility.Visible;Place();}
                else if(Data.ToX.HasValue)Place();
                if(Data.Mask){
                    if(View.Source==null){
                        var tile=BitmapSource.Create(4,2,96,96,PixelFormats.Gray8,null,new byte[]{70,140,85,120,115,55,150,60},4);
                        tile.Freeze();View.Source=tile;
                        RenderOptions.SetBitmapScalingMode(View,BitmapScalingMode.NearestNeighbor);
                        View.ToolTip="马赛克区域示意 · 导出时将像素化此区域";
                        Place();
                    }
                    return;
                }
                wanted=Data.Caption || Data.Loop>0?(int)((time-Data.Start)*FrameReader.Fps):0;
                if(failed || reading!=null || View.IsMouseCaptured || !owner.IsVisible)return;
                if(Data.Caption && pipe!=null && Math.Abs(pipe.Aspect-owner.aspect)>.001)Stop();
                if(shown!=wanted)Read(wanted);
            }
            async void Read(int index){
                using var job=new CancellationTokenSource();
                reading=job;
                var reader=pipe??=new FrameReader(Data,owner.aspect);
                try{
                    var frame=await Task.Run(()=>reader.Get(index,job.Token),job.Token);
                    if(job.IsCancellationRequested)return;
                    shown=index;
                    if(!View.IsMouseCaptured){
                        ink=frame.bounds;View.Source=frame.source;Place();
                    }else shown=-1;
                    if(!Data.Caption && Data.Loop==0){reader.Dispose();pipe=null;}
                }catch(Exception ex){
                    if(job.IsCancellationRequested)return;
                    failed=true;reader.Dispose();pipe=null;
                    owner.Error?.Invoke("素材预览失败 · "+Data+" · "+ex.Message);
                }finally{if(reading==job)reading=null;}
            }
        }

        // One bounded pipe per animated item. Read only to the playhead, then let
        // backpressure pause FFmpeg. Seeking never buffers a whole video or GIF.
        sealed class FrameReader : IDisposable
        {
            internal const int Fps=15;
            internal readonly double Aspect;
            readonly ClipLayer layer;
            readonly int width,height;
            readonly string temp=Path.Combine(Path.GetTempPath(),"caption-"+Guid.NewGuid().ToString("N")+".ass");
            Process? process;
            int next;
            bool closed;
            readonly object gate=new();
            internal FrameReader(ClipLayer layer,double aspect){
                this.layer=layer.Copy();Aspect=aspect;
                var ratio=layer.Caption?aspect:layer.Aspect;
                double size=layer.Caption?800:400;
                width=(int)Math.Max(2,Math.Round(Math.Min(size,size*ratio)));
                height=(int)Math.Max(2,Math.Round(Math.Min(size,size/ratio)));
            }
            Process Open(int index){
                string size=width+"x"+height;
                double time=index/(double)Fps;
                string input,filter;
                if(layer.Caption){
                    File.WriteAllText(temp,layer.Ass,System.Text.Encoding.UTF8);
                    input="-f lavfi -i color=black@0:s="+size+":r="+Fps+",format=rgba";
                    filter="settb=AVTB,setpts=PTS+"+ClipLayer.N(time)+"/TB,ass="+Path.GetFileName(temp)+":alpha=1,setpts=PTS-STARTPTS";
                }else{
                    input=(layer.VideoOverlay?"-ss "+ClipLayer.N(time%layer.Loop)+" -stream_loop -1 ":layer.Loop>0?"-ignore_loop 1 -stream_loop -1 ":"")+"-i \""+layer.FileName+"\"";
                    filter=(layer.VideoOverlay?"setpts=PTS-STARTPTS,fps="+Fps+",":layer.Loop>0?"trim=start="+ClipLayer.N(time%layer.Loop)+",setpts=PTS-STARTPTS,fps="+Fps+",":"")+"scale="+width+":"+height;
                }
                var psi=new ProcessStartInfo(VideoCompressService.FfmpegPath,
                    "-nostdin -loglevel error -filter_threads 1 -threads 1 "+input+" -an -vf \""+filter+"\" -threads 1 -pix_fmt bgra -f rawvideo pipe:1"){
                    WorkingDirectory=Path.GetTempPath(),UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                var p=Process.Start(psi)??throw new IOException("无法启动素材预览");
                p.BeginErrorReadLine();next=index;return p;
            }
            internal (BitmapSource? source,Rect bounds) Get(int target,CancellationToken ct){
                Stream stream;
                lock(gate){
                    if(closed)throw new OperationCanceledException();
                    if(target<next || target-next>10)ClosePipe();
                    process??=Open(target);stream=process.StandardOutput.BaseStream;
                }
                byte[] pixels=new byte[width*height*4];
                while(next<=target){
                    for(int offset=0;offset<pixels.Length;){
                        ct.ThrowIfCancellationRequested();
                        int n=stream.Read(pixels,offset,pixels.Length-offset);
                        if(n==0)throw new IOException("未能读取图层画面");
                        offset+=n;
                    }
                    next++;
                }
                int l=0,t=0,r=width,b=height;
                if(layer.Caption){
                    l=width;t=height;r=b=0;
                    for(int y=0;y<height;y++)for(int x=0;x<width;x++){
                        if(pixels[(y*width+x)*4+3]<6)continue;
                        l=Math.Min(l,x);r=Math.Max(r,x+1);t=Math.Min(t,y);b=Math.Max(b,y+1);
                    }
                    if(l>=r)return (null,new Rect(0,0,0,0));
                }
                var data=BitmapSource.Create(width,height,96,96,layer.Caption?PixelFormats.Pbgra32:PixelFormats.Bgra32,null,pixels,width*4);
                data.Freeze();
                if(layer.Caption){data=new CroppedBitmap(data,new Int32Rect(l,t,r-l,b-t));data.Freeze();}
                return (data,new Rect((double)l/width,(double)t/height,(double)(r-l)/width,(double)(b-t)/height));
            }
            void ClosePipe(){
                try{if(process!=null && !process.HasExited)process.Kill();}
                catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                process?.Dispose();process=null;
            }
            public void Dispose(){
                lock(gate){closed=true;ClosePipe();}
                if(layer.Caption)try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
