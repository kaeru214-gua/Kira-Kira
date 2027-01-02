#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Collections.Generic;
using kirakira.WPF.Services;
namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        void PortraitChange(object sender,RoutedEventArgs e){
            if(UsingCamera&&LayerList.Items.Cast<ClipLayer>().Any(l=>l.Zoom)){
                FollowPortrait.IsChecked=false;
                ClipHint.Text="请先移除局部放大，再开启镜头跟踪。";
            }
            RestoreCamera(cameraPath);
            Checkpoint();UpdateOutput();
        }
        void ScheduleChange(object sender,RoutedEventArgs e){
            bool enabled=SchedulePost.IsChecked==true;
            ScheduleFields.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
            if(enabled&&PostTime.Text.Length==0)PostTime.Text=DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);
        }
        static string ShortLabel(string line,int limit){
            var s=string.Join(" ",line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
            if(s.Length<=limit)return s;
            return s.Substring(0,char.IsHighSurrogate(s[limit-1])?limit-1:limit)+"…";
        }
        (string title,string desc,string tags) DraftCopy(){
            var parts=Segments.Items.Cast<Segment>().ToList();
            if(parts.Count==0)parts.Add(new Segment{Start=left,End=right});
            var lines=Transcript();
            string anchor=selectedFile?.Anchor??_selectedRoom?.Name??"";
            string Summary(Segment p){
                var m=moments.Where(r=>r.Second>=p.Start&&r.Second<p.End).OrderByDescending(r=>r.Score).FirstOrDefault();
                return ShortLabel(m?.ModelText??lines.FirstOrDefault(l=>l.time<p.End&&l.end>p.Start).line??m?.Topic??"",38);
            }
            var topics=parts.Select(Summary).ToArray();
            string first=topics.FirstOrDefault(t=>t.Length>0)??ClipTitle.Text.Trim();
            if(first.Length==0)first="直播切片";
            string prefix=string.IsNullOrWhiteSpace(anchor)||first.Contains(anchor)?"":"【"+ShortLabel(anchor,20)+"】";
            var title=ShortLabel(prefix+first,78);
            var desc=parts.Select((p,i)=>$"{(Joining?"片段":"P")}{i+1}  原片 {Stamp(p.Start)} – {Stamp(p.End)}  {topics[i]}".TrimEnd());
            var tags=new[]{"直播切片",anchor,Category(string.Join(" ",topics))}.Where(t=>t.Length>0&&t!="其他").Distinct();
            return (title,string.Join("\n",desc.Take(18))+(parts.Count>18?"\n共 "+parts.Count+" 段":""),string.Join(",",tags));
        }
        void SuggestCopy(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||Segments.Items.Count==0&&!ValidRange())return;
            var draft=DraftCopy();
            var box=new TextBlock{Text=$"标题\n{draft.title}\n\n简介\n{draft.desc}\n\n标签\n{draft.tags}\n\n应用会替换这三项，可继续修改。",TextWrapping=TextWrapping.Wrap,LineHeight=23};
            if(!EditorDialog("预览投稿文案",box,"应用文案"))return;
            ClipTitle.Text=draft.title;ClipDescription.Text=draft.desc;ClipTags.Text=draft.tags;
            AuthorizePost.IsChecked=false;Checkpoint();
        }
        internal static double ImageDetail(byte[] gray,int width){
            if(width<4||gray.Length<width*4||gray.Length%width!=0)return -1;
            int rows=gray.Length/width;
            double total=0,weight=0;
            for(int y=1;y<rows-1;y++)for(int x=1;x<width-1;x++){
                int i=y*width+x;
                double focus=x>width/4&&x<width*3/4&&y<rows*3/4?2:1;
                int dx=Math.Abs(gray[i]-gray[i-1]),dy=Math.Abs(gray[i]-gray[i-width]);
                total+=focus*(Math.Min(70,dx+dy)-(gray[i]<12||gray[i]>247?8:0));weight+=focus;
            }
            return total/weight;
        }
        static int RecommendFrame(BitmapSource?[] frames,CancellationToken token){
            const int size=320*180;
            var data=new byte[frames.Length*size];
            double best=double.NegativeInfinity;
            var scores=new double[frames.Length];
            for(int i=0;i<frames.Length;i++){
                if(frames[i]==null){scores[i]=double.NegativeInfinity;continue;}
                var pixels=new FormatConvertedBitmap(frames[i],System.Windows.Media.PixelFormats.Gray8,null,0);
                var bytes=new byte[pixels.PixelWidth*pixels.PixelHeight];
                pixels.CopyPixels(bytes,pixels.PixelWidth,0);
                scores[i]=ImageDetail(bytes,pixels.PixelWidth);
                if(pixels.PixelWidth==320&&pixels.PixelHeight==180)Buffer.BlockCopy(bytes,0,data,i*size,size);
            }
            var hints=ClipSync.PortraitHints(data,data.Length,token,true);
            int result=-1;
            for(int i=0;i<frames.Length;i++){
                double value=scores[i]+(hints.TryGetValue(i,out var bonus)?bonus*4:0);
                if(value>best){result=i;best=value;}
            }
            return result;
        }
        static double[] CoverTimes(double a,double b)=>Enumerable.Range(0,6).Select(i=>a+(b-a)*(i+.5)/6).ToArray();
        async void PickFrameGrid(object sender,RoutedEventArgs e){
            if(editSession==null||!ValidRange()||exporting)return;
            var input=source;var session=editSession;var token=session.Token;var id=revision;
            var times=CoverTimes(left,right);
            var dir=CoverPlan.Scratch();
            FrameChoices.IsEnabled=false;FrameChoices.Content="正在取帧…";
            try{
                var frames=await Task.Run(()=>times.Select(t=>ClipFrame(input.Path,t,token,320,180)).ToArray(),token);
                if(session!=editSession||id!=revision||exporting)return;
                int recommended=await Task.Run(()=>RecommendFrame(frames,token),token);
                if(session!=editSession||id!=revision||exporting)return;
                int index=recommended;
                if(index<0)throw new IOException("无法取帧，请换一个选段。");
                var panel=new StackPanel();
                var grid=new UniformGrid{Columns=2};
                panel.Children.Add(grid);
                for(int i=0;i<frames.Length;i++){
                    var n=i;
                    var card=new StackPanel();
                    card.Children.Add(new Image{Source=frames[n],Height=81});
                    card.Children.Add(new TextBlock{Text=(n==recommended?"推荐 · ":"")+FineTime(times[n]),FontSize=12,HorizontalAlignment=HorizontalAlignment.Center});
                    var radio=new RadioButton{Content=card,IsEnabled=frames[n]!=null,IsChecked=n==index,Margin=new Thickness(2,4,2,4),GroupName="Shot"};
                    radio.Checked+=(_,__)=>index=n;grid.Children.Add(radio);
                }
                var use=new CheckBox{Content=songEdit==null?"套用日常切片模板":"套用歌舞切片模板",Margin=new Thickness(0,8,0,5)};
                panel.Children.Add(use);
                panel.Children.Add(new TextBlock{Text="使用原片画面。固定背景模板会保留模板背景。",TextWrapping=TextWrapping.Wrap});
                if(!EditorDialog("挑选封面帧",panel,"使用此帧")||id!=revision||session!=editSession||exporting)return;
                var frame=await Task.Run(()=>ClipFrame(input.Path,times[index],token,1280,720),token)??throw new IOException("读取高清帧失败。");
                if(id!=revision||session!=editSession||exporting)return;
                var plan=ProjectDesign();
                if(use.IsChecked==true&&plan.Mode!=0){
                    Directory.CreateDirectory(dir);
                    string path=Path.Combine(dir,"choice.jpg");
                    var jpeg=new JpegBitmapEncoder{QualityLevel=96};jpeg.Frames.Add(BitmapFrame.Create(frame));
                    using(var fs=File.Create(path))jpeg.Save(fs);
                    var match=ClipContext(ClipTitle.Text.Trim());plan.Bind(match);
                    using var coverImage=plan.Render(path,plan.Artwork,match.Title,match.Name,match.Date,match.Room);
                    using var memory=new MemoryStream();
                    coverImage.Save(memory,System.Drawing.Imaging.ImageFormat.Png);memory.Position=0;
                    frame=BitmapFrame.Create(memory,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                }
                SetCover(frame);ClipHint.Text="封面已固定。修改标题或模板后请重新选帧。";
            }catch(OperationCanceledException){}
            catch(Exception ex){if(session==editSession)ClipHint.Text="封面取帧失败，"+ex.Message;}
            finally{CoverPlan.Clean(dir);FrameChoices.IsEnabled=true;FrameChoices.Content="从选段挑选封面帧";}
        }

        string ReviewDetails(List<Segment> parts,UploadOverrides options){
            var warnings=new List<string>();
            if(Repeats(parts).Any())warnings.Add("存在时间重叠或对白相似的片段，请核对分段。");
            if(string.IsNullOrWhiteSpace(options.Desc))warnings.Add("简介为空。");
            foreach(ClipLayer l in LayerList.Items){
                if(l.Book==null)continue;
                if(l.Book.Lines.Any(c=>c.Text=="新字幕"))warnings.Add("有未修改的「新字幕」占位文字。");
                if(l.Book.Lines.Any(c=>l.Start+c.End>(l.End>0?l.End:source.Duration)+.001))warnings.Add("部分字幕超出显示范围。");
            }
            return "简介  "+(options.Desc??"")+"\n画幅  "+(Portrait.IsChecked==true?"竖屏 1080 × 1920":"原比例")+
                (WithComments.IsChecked==true?" · 带弹幕":" · 无附加弹幕")+
                (BoostSpeech.IsChecked==true?" · 人声增强":"")+(LevelAudio.IsChecked==true?" · 响度均衡":"")+
                "\n上传  "+(SchedulePost.IsChecked==true?PostTime.Text+"（本机时间，退出后须到任务中心重新确认）":"导出并核对封面后开始")+
                string.Concat(warnings.Distinct().Select(s=>"\n提醒  "+s))+"\n";
        }
        static async Task ScheduledPost(DateTime when,string receiptPath,ClipReceipt receipt,UploadOverrides metadata,
            string cookie,string folder,Func<bool> intact,FileStream? lease){
            using var exclusive=lease;
            var draft=lease==null?null:Path.ChangeExtension(lease.Name,null);
            bool retire=false;
            using var job=new CancellationTokenSource();
            var board=new TaskBoard("定时投稿",metadata.Title??"切片",receiptPath);
            if(when<=DateTime.Now){
                board.End("定时投稿失败 · 时间已过，请重新选择。");PostListChanged++;Submitting.Remove(receiptPath);CoverPlan.Clean(folder);return;
            }
            bool waiting=true;
            board.Report("等待 "+when.ToString("yyyy-MM-dd HH:mm")+" 开始上传 · 请保持软件运行");
            board.OnStop(()=>{if(waiting)job.Cancel();});
            try{
                await ClipDelivery.WaitForTime(when,job.Token);
                waiting=false;board.OnStop(null);job.Token.ThrowIfCancellationRequested();
                void Verify(){
                    if(UserSessionStore.Load()?.Cookie!=cookie)throw new InvalidOperationException("登录账号已变化。");
                    if(!intact())throw new IOException("成片或封面已变化，请重新核对。");
                }
                await Task.Run(Verify,job.Token);
                board.Report("已开始，请查看上传进度");
                var bv=await new BiliUploadOrchestrator().PublishClipsAsync(receipt.Files,cookie,metadata,
                    new ClipReport<string>(s=>board.Report(s)),job.Token,()=>{
                        Verify();receipt.Pending=true;Remember(receiptPath,receipt);
                    });
                if(string.IsNullOrWhiteSpace(bv))throw new InvalidDataException("投稿结果未知。");
                receipt.Bvid=bv;receipt.Pending=false;Remember(receiptPath,receipt);RememberCuts(receipt,true);
                retire=true;board.End("完成 · "+bv);
            }catch(OperationCanceledException)when(job.IsCancellationRequested){retire=true;board.End("已取消定时，保留导出文件");}
            catch(Exception ex){board.End(receipt.Pending||!string.IsNullOrEmpty(receipt.Bvid)?"投稿结果待核实，请先核对创作中心。":"定时投稿失败 · "+ex.Message);}
            finally{
                waiting=false;Submitting.Remove(receiptPath);CoverPlan.Clean(folder);
                if(retire&&draft!=null){
                    try{File.Delete(draft);}catch(Exception ex){logger.Warning(ex,"移除定时记录失败");}
                }
                PostListChanged++;
            }
        }
    }
}
