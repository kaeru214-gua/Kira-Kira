#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace kirakira.WPF.Services
{
    // Normalized horizontal centers on the source timeline, independent of the overlay tracks.
    internal sealed class CameraPath
    {
        const int W=192,H=108,Pixels=W*H,Bytes=Pixels*3,Rate=5;
        public int Recoveries;
        // Source-time intervals requiring review, in start/end pairs.
        public double[] Gaps=Array.Empty<double>();
        public double Start,End;
        public double? LostBefore,LostAfter;
        public double[] Centers=Array.Empty<double>();

        public void Validate(double duration){
            if(Gaps==null||Gaps.Length%2!=0||Gaps.Length>2*(Centers?.Length??0))
                throw new InvalidDataException("镜头检查点无效。");
            for(int i=0;i<Gaps.Length;i++)
                if(!(Gaps[i]>=(i>0?Gaps[i-1]:Start)&&Gaps[i]<=End))
                    throw new InvalidDataException("镜头检查点超出选段。");
            if(!(Start>=0 && End>=Start+.499999 && End<=duration+.000001 && Recoveries>=0)
                || Centers==null||Centers.Length<2||Centers.Length>Math.Ceiling((End-Start)*Rate)+1||Centers.Any(x=>!(x>=0&&x<=1))
                || new[]{LostBefore,LostAfter}.Any(t=>t.HasValue&&!(t.Value>=Start&&t.Value<=End)))
                throw new InvalidDataException("镜头轨迹无效，请重新框选人物。");
        }
        // Older projects used a reduced evenly spaced curve. Preserve that timing.
        double CurveEnd=>Centers.Length==(int)Math.Ceiling((End-Start)*Rate-1e-6)?Start+Centers.Length/(double)Rate:End;
        public ClipLayer AsLayer()=>new ClipLayer{Start=Start,End=CurveEnd,Width=0,PathX=Centers};

        // A window is decoded on demand in either direction. Only the center samples
        // survive between windows. Keep the adjacent frame for cut detection.
        sealed class Window
        {
            const int Capacity=100;
            readonly string path;
            readonly double start;
            readonly int count;
            readonly CancellationToken token;
            readonly byte[] data,previous=new byte[Bytes];
            int first=-1,size,last=-1;
            public Window(string path,double start,int count,CancellationToken token){
                this.path=path;this.start=start;this.count=count;this.token=token;
                data=new byte[Math.Min(Capacity,count)*Bytes];
            }
            public byte[] Data=>data;
            public int Get(int index,out int change){
                token.ThrowIfCancellationRequested();
                if(first<0||index<first||index>=first+size){
                    first=Math.Min(count-2,index/Capacity*Capacity);
                    size=Math.Min(count-first,Capacity);
                    Read();
                }
                int offset=(index-first)*Bytes;
                int delta=0;
                for(int j=0;j<Pixels;j+=8){
                    byte value=data[offset+j];
                    delta+=Math.Abs(value-previous[j]);
                    previous[j]=value;
                }
                change=Math.Abs(index-last)==1?delta:0;
                last=index;
                return offset;
            }
            void Read(){
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                using var decoder=new Process{StartInfo=new ProcessStartInfo(VideoCompressService.FfmpegPath,
                    "-nostdin -v error -threads 2 -ss "+ClipLayer.N(start+first/(double)Rate)+" -i \""+path+"\" -an -sn -dn "+
                    "-vf fps=5:round=up,scale=192:108:flags=area,format=yuv444p -frames:v "+size+" -f rawvideo pipe:1"){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true}};
                decoder.Start();
                using var cancel=timeout.Token.Register(()=>{try{if(!decoder.HasExited)decoder.Kill();}catch(Exception){}});
                decoder.BeginErrorReadLine();
                int got=0,read,length=size*Bytes;
                using(var stream=decoder.StandardOutput.BaseStream){
                    while(got<length&&(read=stream.Read(data,got,length-got))>0)got+=read;
                }
                decoder.WaitForExit();
                token.ThrowIfCancellationRequested();
                if(timeout.IsCancellationRequested)throw new InvalidDataException("读取视频超时，请检查源文件。");
                if(got==length-Bytes&&first+size==count&&size>1&&decoder.ExitCode==0)
                    Buffer.BlockCopy(data,got-Bytes,data,got,Bytes);
                else if(got!=length||decoder.ExitCode!=0)
                    throw new InvalidDataException("视频在 "+ClipLayer.N(start+first/(double)Rate)+" 秒附近读取不完整。");
            }
        }

        // Compare a coarse colour layout, not individual pixels, across changes
        // in apparent size, posture and lighting. Integral images bound the scan cost.
        sealed class Appearance
        {
            const int Stride=W+1,Plane=Stride*(H+1),Cells=4;
            readonly int[] sums=new int[3*Plane];
            readonly int[] expected=new int[3*Cells*Cells];
            public void Prepare(byte[] frame,int offset){
                for(int c=0;c<3;c++)
                for(int v=0;v<H;v++){
                    int row=c*Plane+(v+1)*Stride;
                    int running=0;
                    for(int u=1;u<=W;u++){
                        running+=frame[offset++];
                        sums[row+u]=sums[row+u-Stride]+running;
                    }
                }
            }
            public double Compare(int x,int y,int width,int height,bool save=false){
                int error=0,idx=0;
                for(int v=0;v<Cells;v++){
                    int top=y+v*height/Cells,bottom=y+(v+1)*height/Cells;
                    for(int u=0;u<Cells;u++){
                        int left=x+u*width/Cells,right=x+(u+1)*width/Cells;
                        int span=right-left,area=span*(bottom-top);
                        int weight=(v==1||v==2)&&(u==1||u==2)?2:1;
                        for(int c=0;c<3;c++){
                            int a=c*Plane+Stride*top+left,b=c*Plane+Stride*bottom+left;
                            int mean=(sums[b+span]-sums[b]-sums[a+span]+sums[a])/area;
                            if(save)expected[idx]=mean;
                            error+=weight*(c==0?2:5)*Math.Abs(mean-expected[idx++]);
                        }
                    }
                }
                return error/60d;
            }
        }

        // Balanced decisions avoid both very deep expression trees and scanning every
        // past key on every frame. t is relative to the exported interval.
        public string Expression(double from,double until){
            double rate=Centers.Length/(CurveEnd-Start);
            int Index(double t)=>Math.Max(0,Math.Min(Centers.Length-1,(int)Math.Floor((t-Start)*rate)));
            string Time(int i)=>ClipLayer.N(Start-from+i/rate);
            string Part(int i,int last){
                if(i==last){
                    string a=ClipLayer.N(Centers[i]);
                    if(i+1==Centers.Length||Centers[i]==Centers[i+1])return a;
                    return "("+a+"+("+ClipLayer.N(Centers[i+1]-Centers[i])+")*clip((t-("+Time(i)+"))*"+ClipLayer.N(rate)+",0,1))";
                }
                int mid=i+(last-i+1)/2;
                string left=Part(i,mid-1),right=Part(mid,last);
                return left==right?left:"if(lt(t,"+Time(mid)+"),"+left+","+right+")";
            }
            return Part(Index(from),Index(until));
        }

        // Re-track only the tail. Never mutate the old path held by undo or an export.
        public CameraPath ReplaceTail(CameraPath tail){
            if(!(Start<=tail.Start&&tail.Start<End&&tail.End==End))
                throw new InvalidDataException("补跟位置已超出原跟踪范围。");
            int n=(int)Math.Ceiling((End-Start)*Rate-1e-6);
            var curve=AsLayer();
            var next=tail.AsLayer();
            var values=new double[n];
            for(int i=0;i<n;i++){
                double t=Start+i/(double)Rate;
                values[i]=Math.Round((t<tail.Start?curve:next).AtX(t),6);
            }
            var gaps=new List<double>();
            for(int i=0;i<Gaps.Length&&Gaps[i]<tail.Start;i+=2){
                gaps.Add(Gaps[i]);gaps.Add(Math.Min(tail.Start,Gaps[i+1]));
            }
            int prior=gaps.Count/2;
            gaps.AddRange(tail.Gaps);
            var result=new CameraPath{Start=Start,End=End,Centers=values,Gaps=gaps.ToArray(),
                LostAfter=gaps.Count>0?gaps[0]:(double?)null,
                Recoveries=prior+tail.Recoveries};
            result.Validate(End);
            return result;
        }

        public static CameraPath Track(string path,double start,double end,double seed,
            double x,double y,double width,double height,CancellationToken token)
            =>Analyze(path,start,end,seed,x,y,width,height,token,null);

        public static CameraPath Analyze(string path,double start,double end,double seed,
            double x,double y,double width,double height,CancellationToken token,IProgress<int>? progress){
            double span=end-start;
            if(!(start>=0 && span>=.499999 && span*Rate<int.MaxValue && seed>=start && seed<=end))
                throw new InvalidDataException("请先选择至少 0.5 秒的视频。");
            if(!(x>=0&&y>=0&&width>0&&height>0&&x+width<=1.000001&&y+height<=1.000001))
                throw new InvalidDataException("请在原画范围内框选人物。");
            int w=Math.Min(36,(int)Math.Round(width*W)),h=Math.Min(34,(int)Math.Round(height*H));
            if(w<6||h<6)throw new InvalidDataException("框选范围太小，请框住人物的脸和发型。");
            int ox=Math.Max(0,Math.Min(W-w,(int)Math.Round((x+width/2)*W-w*.5)));
            int oy=Math.Max(0,Math.Min(H-h,(int)Math.Round((y+height/2)*H-h*.5)));
            int count=Math.Max(2,(int)Math.Ceiling(span*Rate-1e-6));
            token.ThrowIfCancellationRequested();
            var window=new Window(path,start,count,token);
            var frames=window.Data;
            int anchor=Math.Min(count-1,(int)Math.Round((seed-start)*Rate));
            var result=new CameraPath{Start=start,End=end};
            var raw=new double[count];
            var frozen=new bool[count];
            raw[anchor]=x+width/2;

            // Compare a fixed sample grid at multiple apparent head sizes. The central
            // area gets most of the weight so a moving background has less influence.
            int cols=Math.Min(14,w),rows=Math.Min(14,h),samples=cols*rows;
            var offsets=new int[samples];
            var weights=new int[samples];
            for(int j=0;j<rows;j++)for(int k=0;k<cols;k++)
                weights[j*cols+k]=j>rows/5&&j<rows-rows/5&&k>cols/5&&k<cols-cols/5?3:1;
            int total=weights.Sum();
            void Grid(int ww,int hh){
                for(int j=0;j<rows;j++)for(int k=0;k<cols;k++)
                    offsets[j*cols+k]=(2*j+1)*hh/(2*rows)*W+(2*k+1)*ww/(2*cols);
            }
            var patch=new byte[3*samples];
            void ReadPatch(int frame,int a,int b,byte[] dest){
                int startAt=frame+b*W+a;
                for(int c=0;c<3;c++)
                for(int j=0;j<samples;j++)dest[c*samples+j]=frames[startAt+Pixels*c+offsets[j]];
            }
            Grid(w,h);
            ReadPatch(window.Get(anchor,out _),ox,oy,patch);
            double mean=patch.Take(samples).Average(v=>(double)v);
            double contrast=patch.Take(samples).Average(v=>Math.Abs(v-mean));
            if(contrast<9)throw new InvalidDataException("选区细节不足，请对准脸和头发，避开纯色背景。");
            var signature=new Appearance();
            signature.Prepare(frames,window.Get(anchor,out _));
            signature.Compare(ox,oy,w,h,true);
            int done=1,lastProgress=-1;
            double? Walk(int step){
                if(anchor+step<0||anchor+step>=count)return null;
                window.Get(anchor,out _);
                double? loss=null;
                int missing=0;
                double pendingX=-1,pendingY=-1;
                var recent=(byte[])patch.Clone();
                double cx=ox+w*.5,cy=oy+h*.5,scale=1;
                var candidates=new List<(double x,double y,double cost)>();
                for(int i=anchor+step;i>=0&&i<count;i+=step){
                    token.ThrowIfCancellationRequested();
                    int percent=(int)(++done*100L/count);
                    if(lastProgress!=percent){progress?.Report(percent);lastProgress=percent;}
                    int offset=window.Get(i,out int change);
                    bool seeking=missing>0;
                    if(seeking&&pendingX<0&&++missing%3!=0){
                        frozen[i]=true;raw[i]=raw[i-step];continue;
                    }
                    if(seeking)signature.Prepare(frames,offset);
                    candidates.Clear();
                    double best=double.MaxValue,nextScale=scale;
                    int bx=0,by=0,bw=0,bh=0;
                    void Search(double size,int a,int b,int dx,int dy,int stride){
                        int ww=(int)Math.Round(w*size),hh=(int)Math.Round(h*size);
                        if(ww<5||hh<5||size<.32||size>2.3)return;
                        Grid(ww,hh);
                        for(int v=Math.Max(0,b-dy);v<=Math.Min(H-hh,b+dy);v+=stride)
                        for(int u=Math.Max(0,a-dx);u<=Math.Min(W-ww,a+dx);u+=stride){
                            int at=offset+v*W+u;
                            double cX=u+ww*.5,cY=v+hh*.5;
                            double score;
                            if(seeking)score=signature.Compare(u,v,ww,hh);
                            else{
                                int cost=0;
                                int limit=(int)(Math.Min(63,best+7)*12*total);
                                for(int s=0;s<samples;s++){
                                    int val=frames[at+offsets[s]];
                                    cost+=4*weights[s]*(2*Math.Abs(val-recent[s])+Math.Abs(val-patch[s]));
                                    if(cost>limit)break;
                                }
                                if(cost>limit)continue;
                                for(int j=1;j<=2;j++)
                                for(int s=0;s<samples;s++){
                                    int val=frames[at+j*Pixels+offsets[s]],k=j*samples+s;
                                    cost+=weights[s]*(Math.Abs(val-recent[k])+2*Math.Abs(val-patch[k]));
                                }
                                score=cost/(12d*total)+Math.Abs(size/scale-1)*8+.08*(Math.Abs(cx-cX)+Math.Abs(cy-cY));
                            }
                            if(score>best+6)continue;
                            candidates.Add((cX,cY,score));
                            if(score<best){best=score;bx=u;by=v;bw=ww;bh=hh;nextScale=size;}
                        }
                    }
                    if(seeking){
                        // Require agreement with the original selection in two samples
                        // before panning to a target after a cut or disappearance.
                        foreach(double factor in new[]{1,.72,1.35,.5,.4,1.85})
                            Search(factor,0,0,W,H,Math.Max(2,(int)(Math.Min(w,h)*factor/6)));
                    }else foreach(double factor in new[]{1,.87,1.15,.74,1.32}){
                        double size=scale*factor;
                        Search(size,(int)Math.Round(cx-w*size/2),(int)Math.Round(cy-h*size/2),16,12,2);
                    }
                    if(bw>0){
                        var coarse=nextScale;
                        double mx=bx+bw*.5,my=by+bh*.5;
                        foreach(double factor in new[]{1,.94,1.06})
                            Search(coarse*factor,(int)Math.Round(mx-w*coarse*factor/2),(int)Math.Round(my-h*coarse*factor/2),2,2,1);
                    }
                    double nx=bx+bw*.5,ny=by+bh*.5;
                    bool ambiguous=candidates.Any(p=>(Math.Abs(p.x-nx)>Math.Max(4,bw*.48)||Math.Abs(p.y-ny)>Math.Max(4,bh*.48))&&p.cost<best*1.055+1.2);
                    // A hard cut may leave a similar-looking patch in a different shot.
                    bool cut=change>73*(Pixels/8)&&best>30;
                    bool reliable=seeking?best<Math.Min(32,contrast*.68+5):best<=Math.Min(46,contrast*.85+11);
                    if(cut||!reliable||ambiguous){
                        loss??=start+i/(double)Rate;
                        if(!seeking){
                            missing=1;
                            Array.Copy(patch,recent,patch.Length);
                        }
                        pendingX=-1;
                        frozen[i]=true;raw[i]=raw[i-step];
                        continue;
                    }
                    if(seeking){
                        if(pendingX<0||Math.Abs(nx-pendingX)>16||Math.Abs(ny-pendingY)>12){
                            pendingX=nx;pendingY=ny;frozen[i]=true;raw[i]=raw[i-step];continue;
                        }
                        result.Recoveries++;
                        missing=0;pendingX=-1;
                    }
                    cx=nx;cy=ny;scale=nextScale;
                    Grid(bw,bh);
                    ReadPatch(offset,bx,by,recent);
                    raw[i]=Math.Max(0,Math.Min(1,raw[anchor]+(cx-ox-w*.5)/W));
                }
                return loss;
            }
            result.LostBefore=Walk(-1);
            result.LostAfter=Walk(1);
            // Retain the original sampling rate even for long selections.
            var centers=result.Centers=new double[count];
            for(int i=0;i<count;i++){
                centers[i]=Math.Round(i==0||i==count-1?raw[i]:(raw[i-1]+2*raw[i]+raw[i+1])/4,6);
            }
            var gaps=new List<double>();
            for(int i=0;i<count;i++){
                if(frozen[i]!=(i>0&&frozen[i-1]))gaps.Add(start+i/(double)Rate);
            }
            if(frozen[count-1])gaps.Add(end);
            result.Gaps=gaps.ToArray();
            result.Validate(end);
            return result;
        }
    }
}
