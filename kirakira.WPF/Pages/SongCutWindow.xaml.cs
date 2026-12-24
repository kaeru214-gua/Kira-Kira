using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;
using Microsoft.Win32;

namespace kirakira.WPF.Pages
{
    public partial class SongCutWindow : Window
    {
        string source="", output="";
        CancellationTokenSource work;
        bool submitted;
        public SongCutWindow()
        {
            InitializeComponent();
            AcoustBox.Password=SongCut.ReadAppKey();
            DataObject.AddPastingHandler(AcoustBox,(sender,args)=>{
                if(!args.DataObject.GetDataPresent(DataFormats.UnicodeText))return;
                var key=(args.DataObject.GetData(DataFormats.UnicodeText) as string ?? "").Trim();
                args.CancelCommand();
                if(key.Length==0)return;
                AcoustBox.Password=key;
                StoreKey(sender,args);
            });
            Begin.TextChanged += (s,e)=>ResetExport();
            Finish.TextChanged += (s,e)=>ResetExport();
            Closing += (s,e)=> {
                if(work==null) watch.Cancel();
                if(work!=null) { e.Cancel=true; if(Stop.IsEnabled) work.Cancel(); }
            };
        }

        readonly CancellationTokenSource watch=new CancellationTokenSource();
        public string Watching { get; private set; }
        bool loading;
        void UpdateTitle(object sender,RoutedEventArgs e)
        {
            if(loading || !(Candidates.SelectedItem is SongCut c) || TypeChoice.SelectedIndex<0) return;
            var oldKind=c.Kind;
            c.Kind=((ComboBoxItem)TypeChoice.SelectedItem).Content.ToString();
            var old=c.Track;
            c.Track=TrackName.Text.Trim().Trim('《','》');
            if(c.Track!=old || oldKind!=c.Kind) {c.Saved="";ResetExport();}
            if(c.Track!=old) { c.Artist=c.Alignment=c.Recognition=Result.Text=""; }
            ClipTitle.Text="【"+SongCut.Anchor(source)+"】"+(c.Kind=="唱跳"?"翻唱（唱跳）":c.Kind)+"《"+(c.Track==""?"曲名待确认":c.Track)+"》";
        }
        public async void Follow(string file,Func<bool> active)
        {
            Watching=source=file;
            Open.Visibility=Visibility.Collapsed;
            SourceLabel.Text=Path.GetFileName(file);
            var token=watch.Token;
            if(VideoCompressSettings.Current.AutoPerformances)
            {
                try
                {
                    Status.Text="后台自动歌切已开启，可关闭此窗口。歌词就绪后在工具箱查看压制进度。";
                    while(active() && VideoCompressSettings.Current.AutoPerformances)
                    {
                        LiveState.Text=SongCut.Notice(file);
                        await Task.Delay(1500,token);
                    }
                }
                catch(OperationCanceledException) {}
                finally { Watching=null; }
                return;
            }
            var scan=new SongCut.LiveScan();
            string folder=Path.Combine(Path.GetDirectoryName(file),"歌舞切片");
            var cuts=new System.Collections.ObjectModel.ObservableCollection<SongCut>();
            Candidates.ItemsSource=cuts;
            Status.Text="边录边切已开启。可最小化此窗口，关闭会停止检测。";
            try
            {
                for(;;)
                {
                    bool final=!active();
                    try
                    {
                        LiveState.Text="正在分析录制音频…";
                        var ready=await Task.Run(()=>scan.Poll(file,final,token),token);
                        foreach(var c in ready)
                        {
                            token.ThrowIfCancellationRequested();
                            await Match(c,token);
                            LiveState.Text="正在保存歌舞片段 "+TimeSpan.FromSeconds(c.Start);
                            var name=Path.GetFileNameWithoutExtension(file)+"-"+c.Start+"-"+c.End;
                            var label=string.Join("_",(c.Kind+"-"+(c.Track==""?"曲名待确认":c.Track)).Split(Path.GetInvalidFileNameChars()));
                            if(label.Length>48) label=label.Substring(0,48);
                            var path=Path.Combine(folder,name+"-"+label+".mp4");
                            if(!File.Exists(path)) await Task.Run(()=>c.Export(file,path,token,true),token);
                            c.Saved=path;
                            scan.Accept(c);
                            cuts.Add(c);
                            if(cuts.Count==1) Candidates.SelectedIndex=0;
                        }
                        LiveState.Text=(final?"录制已结束":"正在跟随录制")+" · 已分析 "+TimeSpan.FromSeconds(scan.Seconds)+" · 已保存 "+cuts.Count+" 段";
                    }
                    catch(IOException ex) when(!final) { LiveState.Text="等待录制数据，稍后重试 · "+ex.Message; }
                    if(final) break;
                    await Task.Delay(20000,token);
                }
            }
            catch(OperationCanceledException) {}
            catch(Exception ex) { LiveState.Text="跟随已停止 · "+ex.Message; }
            finally { Watching=null; }
        }
        void EditLyrics(object sender,RoutedEventArgs e)
        {
            var menu=new ContextMenu{PlacementTarget=(Button)sender,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(var item in new[]{"22632424 贝拉","22637261 嘉然","22625027 乃琳","30849777 心宜","30858592 思诺","Default 通用"})
            {
                var entry=new MenuItem{Header=item.Split(' ')[1]+" · Aegisub"};
                entry.Click+=(_,__)=>{
                    try
                    {
                        var path=SongCut.StylePath(item.Split(' ')[0],true);
                        var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Aegisub","aegisub.exe");
                        var app=File.Exists(exe)?new ProcessStartInfo(exe,"\""+path+"\""):new ProcessStartInfo(path);
                        app.UseShellExecute=true;
                        Process.Start(app);
                        Status.Text="保存后下次导出自动生效。可修改 Song 字体和配色，音高和位置由录播生成。";
                    }
                    catch(Exception ex) {Status.Text=ex.Message;}
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen=true;
        }

        void OpenLibrary(object sender,RoutedEventArgs e)
        {
            try
            {
                SongCut.PrepareLibrary();
                Process.Start(new ProcessStartInfo(SongCut.Library){UseShellExecute=true});
                Status.Text="放入以曲名命名的伴奏或原曲，支持 MP3、FLAC、WAV、M4A、AAC、OGG、MP4。";
            }
            catch(Exception ex) { Status.Text=ex.Message; }
        }
        async Task Match(SongCut cut,CancellationToken ct)
        {
            if(Online.IsChecked!=true) return;
            Online.IsEnabled=false;
            var key=KeyBox.Password;
            cut.AcoustKey=AcoustBox.Password;
            Result.Text="正在识曲并核对现场人声…";
            try { await Task.Run(()=>cut.Enrich(source,key,ct),ct); }
            finally { Online.IsEnabled=true; }
            Result.Text=cut.Provider+" "+cut.Artist+"  "+cut.Recognition;
        }

        async void CheckVoice(object sender,RoutedEventArgs e)
        {
            if(!(Candidates.SelectedItem is SongCut cut)) { Status.Text="请先选择片段";return; }
            await Busy(async ct=>{
                Status.Text="本地人声分离与声纹分析中…";
                await Task.Run(()=>cut.AnalyzeVoice(source,ct),ct);
                foreach(ComboBoxItem item in TypeChoice.Items)
                    if(item.Content.ToString()==cut.Kind) { TypeChoice.SelectedItem=item; break; }
                Result.Text=Status.Text=cut.VoiceReport;
            });
        }

        async void RecognizeSelected(object sender,RoutedEventArgs e)
        {
            if(Online.IsChecked!=true) { Status.Text="请先勾选在线识曲与人声对时"; return; }
            if(!(Candidates.SelectedItem is SongCut cut)) { Status.Text="请先选中一个片段"; return; }
            await Busy(async ct=>{
                await Match(cut,ct);
                loading=true;
                TrackName.Text=cut.Track;
                loading=false;
                UpdateTitle(this,e);
                Status.Text=cut.Alignment==""?cut.Recognition:"已匹配歌词，请重新导出以压入字幕";
            });
        }

        void RegisterKey(object sender,RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://acoustid.org/new-application"){UseShellExecute=true});
                Status.Text="登录并注册应用 kirakira，复制 Application API Key 到密钥框后保存。";
            }
            catch(Exception ex){Status.Text=ex.Message;}
        }
        void StoreKey(object sender,RoutedEventArgs e)
        {
            try
            {
                SongCut.SaveAppKey(AcoustBox.Password);
                AcoustBox.Password=SongCut.ReadAppKey();
                Status.Text=AcoustBox.Password.Length==0?"已清除应用密钥":"已保存，后台歌切和手动识曲将自动读取。";
            }
            catch(Exception ex){Status.Text=ex.Message;}
        }
        void ResetExport()
        {
            output="";
            View.IsEnabled=Send.IsEnabled=submitted=false;
        }
        void Cancel(object sender,RoutedEventArgs e) => work?.Cancel();
        async Task Busy(Func<CancellationToken,Task> action)
        {
            if(work!=null) return;
            work=new CancellationTokenSource();
            Open.IsEnabled=Candidates.IsEnabled=Editor.IsEnabled=Save.IsEnabled=View.IsEnabled=Send.IsEnabled=false;
            Stop.IsEnabled=true;
            try { await action(work.Token); }
            catch(OperationCanceledException) { Status.Text="已取消"; }
            catch(Exception ex) { Status.Text=ex.Message; }
            finally
            {
                work.Dispose();
                work=null;
                Stop.IsEnabled=false;
                Open.IsEnabled=Candidates.IsEnabled=true;
                Save.IsEnabled=Editor.IsEnabled=Candidates.SelectedItem!=null;
                submitted=(Candidates.SelectedItem as SongCut)?.Submitted==true;
                View.IsEnabled=File.Exists(output);
                Send.IsEnabled=View.IsEnabled && !submitted && SongCut.Room(source)!="";
            }
        }
        async void Choose(object sender,RoutedEventArgs e)
        {
            var dialog=new OpenFileDialog{Filter="录播|*.mp4;*.flv;*.mkv;*.ts;*.mov;*.m4s"};
            if(dialog.ShowDialog(this)!=true) return;
            source=dialog.FileName;
            SourceLabel.Text=Path.GetFileName(source);
            Candidates.ItemsSource=null;
            ResetExport();
            await Busy(async ct=>{
                Status.Text="正在检测伴奏…";
                var progress=new Progress<string>(x=>Status.Text=x);
                var cuts=await Task.Run(()=>SongCut.Scan(source,ct,progress),ct);
                foreach(var candidate in cuts) await Match(candidate,ct);
                Candidates.ItemsSource=cuts;
                if(cuts.Count>0) Candidates.SelectedIndex=0;
                Status.Text=cuts.Count==0?"未发现持续一分钟以上的明显伴奏。":$"找到 {cuts.Count} 段候选。请核对时间和标题，导出后可播放检查。";
            });
        }
        void SelectCut(object sender,SelectionChangedEventArgs e)
        {
            ResetExport();
            if(!(Candidates.SelectedItem is SongCut cut)) return;
            loading=true;
            Begin.Text=TimeSpan.FromSeconds(cut.Start).ToString("c");
            Finish.Text=TimeSpan.FromSeconds(cut.End).ToString("c");
            TrackName.Text=cut.Track;
            Result.Text=cut.Provider+" "+cut.Artist+"  "+cut.Recognition;
            foreach(ComboBoxItem item in TypeChoice.Items) if(item.Content.ToString()==cut.Kind) TypeChoice.SelectedItem=item;
            loading=false;
            UpdateTitle(this,e);
            output=cut.Saved;
            submitted=cut.Submitted;
            Editor.IsEnabled=Save.IsEnabled=work==null;
            View.IsEnabled=work==null && File.Exists(output);
            Send.IsEnabled=View.IsEnabled && !submitted && SongCut.Room(source)!="";
            LyricsLabel.Text=cut.Alignment!=""?"人声对时":File.Exists(Path.ChangeExtension(source,".lrc"))?"检测到同名 LRC":"无同名歌词";
        }
        async void Export(object sender,RoutedEventArgs e)
        {
            if(!TimeSpan.TryParse(Begin.Text,out var a)|| !TimeSpan.TryParse(Finish.Text,out var b)||
                a.TotalSeconds<0 || b.TotalSeconds>a.TotalSeconds+1800 || b<=a || b.TotalSeconds>int.MaxValue)
            { Status.Text="请检查起止时间，单段最长 30 分钟"; return; }
            var dialog=new SaveFileDialog{OverwritePrompt=false,Filter="MP4 视频|*.mp4",FileName=string.Join("_",ClipTitle.Text.Split(Path.GetInvalidFileNameChars()))+".mp4"};
            if(dialog.ShowDialog(this)!=true) return;
            if(File.Exists(dialog.FileName)) { Status.Text="该文件已存在，请换一个文件名"; return; }
            ResetExport();
            await Busy(async ct=>{
                Status.Text="正在导出，请稍候…";
                var cut=new SongCut{Start=(int)a.TotalSeconds,End=(int)b.TotalSeconds,Kind=((SongCut)Candidates.SelectedItem).Kind,Alignment=((SongCut)Candidates.SelectedItem).Alignment};
                bool lyrics=cut.EmbeddedLyrics;
                await Task.Run(()=>cut.Export(source,dialog.FileName,ct),ct);
                output=dialog.FileName;
                var selected=(SongCut)Candidates.SelectedItem;
                selected.Start=cut.Start; selected.End=cut.End;
                selected.Saved=output;
                Status.Text=(lyrics?"已压入歌词":"无匹配歌词")+" · "+output+
                    (SongCut.Room(source)==""?"（未识别房间，请通过投稿页填写来源）":"");
            });
        }
        void Preview(object sender,RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(output){UseShellExecute=true}); }
            catch(Exception ex) { Status.Text=ex.Message; }
        }
        async void Publish(object sender,RoutedEventArgs e)
        {
            var selected=(SongCut)Candidates.SelectedItem;
            if(selected.Submitted || !File.Exists(output) || output!=selected.Saved)
            {Status.Text="请核对投稿记录和当前成片，再重新导出";return;}
            if(selected.Kind=="待确认" || selected.Track=="") { Status.Text="请先确认表演类型并补全曲名"; return; }
            var metadata=SongCut.Metadata(source,selected.Track,selected.Kind);
            var title=metadata.Title;
            var room=SongCut.Room(source);
            if(title.Length>80 || room=="") { Status.Text="请检查标题和房间号"; return; }
            if(MessageBox.Show(this,"确认公开转载以下成片？\n"+title+"\n"+output+"\n来源直播间 "+room+"\n标签 "+metadata.Tags+"\n简介 "+metadata.Desc,
                "转载投稿",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            await Busy(async ct=>{
                var bv=await SongCut.PublishAsync(output,metadata,new Progress<string>(x=>Status.Text=x),ct,
                    ()=>Dispatcher.Invoke(()=>{selected.Submitted=submitted=true; Stop.IsEnabled=false;}));
                Status.Text="投稿已提交 "+bv;
            });
        }
    }
}