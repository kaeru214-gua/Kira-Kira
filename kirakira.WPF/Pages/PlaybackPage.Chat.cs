#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Newtonsoft.Json;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        readonly HashSet<string> removedChat=new();
        readonly List<ClipMessage> scTrack=new();
        readonly Dictionary<int,int> counts=new();
        bool syncingChat,chatReady,attachedAss;
        int indexed;
        DateTime updateChatAt;
        bool OriginalAss=>editingLocal && commentFile!=null && commentFile.EndsWith(".ass",StringComparison.OrdinalIgnoreCase);
        bool ComposedChat=>chatReady && (!OriginalAss||CustomChat.IsChecked==true);
        ChatOptions ChatState()=>new(){
            Area=(int)ChatArea.Value,Density=(int)ChatDensity.Value,Size=(int)ChatSize.Value,
            Speed=(int)ChatSpeed.Value,Opacity=(int)ChatOpacity.Value,Unique=ChatUnique.IsChecked==true,
            OnlySc=OnlySc.IsChecked==true,HideSc=HideSc.IsChecked==true,Custom=CustomChat.IsChecked==true,
            Words=BlockWords.Text,Hidden=removedChat.OrderBy(x=>x,StringComparer.Ordinal).ToArray()
        };
        void SetChatState(ChatOptions o,bool preset=false){
            o.Validate();
            syncingChat=true;
            try{
                ChatArea.Value=o.Area;ChatDensity.Value=o.Density;ChatSize.Value=o.Size;
                ChatSpeed.Value=o.Speed;ChatOpacity.Value=o.Opacity;ChatUnique.IsChecked=o.Unique;
                OnlySc.IsChecked=o.OnlySc;HideSc.IsChecked=o.HideSc;BlockWords.Text=o.Words;
                CustomChat.IsChecked=preset||o.Custom;
                if(!preset){removedChat.Clear();removedChat.UnionWith(o.Hidden);}
            }finally{syncingChat=false;}
            InvalidateChat();RefreshChatView();
            if(ChatSearch.IsExpanded)FindChat(this,new RoutedEventArgs());
        }
        void SwitchLayout(object sender,RoutedEventArgs e){
            InvalidateChat();RefreshChatView();Checkpoint();
        }
        void StyleEdited(object sender,RoutedEventArgs e){
            if(syncingChat||!IsInitialized)return;
            if(sender==OnlySc&&OnlySc.IsChecked==true)HideSc.IsChecked=false;
            if(sender==HideSc&&HideSc.IsChecked==true)OnlySc.IsChecked=false;
            InvalidateChat();
        }
        static string ChatPresetFile=>Path.Combine(Path.GetDirectoryName(SettingsFile)!,"clip-chat.json");
        void SaveChatPreset(object sender,RoutedEventArgs e){
            try{
                var o=ChatState();o.Hidden=Array.Empty<string>();
                Directory.CreateDirectory(Path.GetDirectoryName(ChatPresetFile)!);
                File.WriteAllText(ChatPresetFile,JsonConvert.SerializeObject(o));
                ShowEditSuccess("已保存样式和过滤条件。下次点「我的预设」使用。");
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void UseChatPreset(object sender,RoutedEventArgs e){
            try{
                var o=(((Button)sender).Tag as string) switch {
                    "1"=>new ChatOptions{Area=20,Density=50,Size=32,Opacity=80,Unique=true},
                    "2"=>new ChatOptions{Area=60,Size=44,Speed=400},
                    "3"=>File.Exists(ChatPresetFile)?JsonConvert.DeserializeObject<ChatOptions>(File.ReadAllText(ChatPresetFile))
                        :throw new InvalidOperationException("请先保存一套弹幕预设。"),
                    _=>new ChatOptions()
                };
                SetChatState(o??throw new InvalidDataException("预设读取失败。"),true);
                Checkpoint();ShowEditSuccess("已应用弹幕预设，手动移除记录保留。");
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void RefreshChatView(){
            bool show=WithComments.IsChecked==true;
            LiveChatOptions.Visibility=show&&chatReady?Visibility.Visible:Visibility.Collapsed;
            CustomChat.Visibility=OriginalAss?Visibility.Visible:Visibility.Collapsed;
            LayoutControls.Visibility=ComposedChat?Visibility.Visible:Visibility.Collapsed;
            LiveCommentPreview.Children.Clear();labels.Clear();
            if(!show||!OriginalAss||ComposedChat){
                if(attachedAss){previewPlayer?.SetSpu(-1);attachedAss=false;}
            }else if(chatReady&&!attachedAss&&previewPlayer!=null){
                attachedAss=previewPlayer.AddSlave(LibVLCSharp.Shared.MediaSlaveType.Subtitle,new Uri(commentFile!).AbsoluteUri,true);
            }
            if(chatReady){
                CommentState.Text=!show?"仅定位，不压制弹幕":!ComposedChat?
                    (attachedAss?"按原 ASS 样式显示，重排后仅使用文字。":"已匹配 ASS，当前无法预览原样式。"):
                    source.Dvr?"从本次开启搜索或弹幕时收集。":"按时间重排文字 · 预览和导出共用设置";
            }
            DrawLanes();
        }
        void ResetIndex(){
            indexed=0;counts.Clear();scTrack.Clear();chatReady=false;attachedAss=false;
            searched=0;matchList.Clear();Matches.ItemsSource=null;MatchInfo.Text="";MatchDetail.Text="";
            PaintHeat();DrawLanes();
        }
        void AppendMessage(ClipMessage message){
            message.Identify(liveMessages.Count);liveMessages.Add(message);
        }
        void IndexChat(bool force=false){
            if(!chatReady||(!force&&DateTime.UtcNow<updateChatAt))return;
            updateChatAt=DateTime.UtcNow.AddSeconds(1);
            lock(liveMessages){
                if(!force&&indexed==liveMessages.Count)return;
                while(indexed<liveMessages.Count){
                    var entry=liveMessages[indexed++];
                    int bin=(int)entry.Time/5;
                    counts.TryGetValue(bin,out int old);counts[bin]=old+1;
                    if(entry.Sc)scTrack.Add(entry);
                }
            }
            PaintHeat();DrawLanes();
            if(ChatSearch.IsExpanded)SearchEntries(true);
        }
        void PaintDensity(){
            double w=Track.ActualWidth;
            if(ProMode.IsChecked!=true||w<2||counts.Count==0)return;
            var columns=new int[Math.Max(1,(int)(w/4))];
            int first=(int)(Pan.Value/5),last=(int)((Pan.Value+SpanSeconds)/5);
            for(int i=first;i<=last;i++){
                if(!counts.TryGetValue(i,out int n))continue;
                int pos=(int)((i*5-Pan.Value)*columns.Length/SpanSeconds);
                columns[Math.Min(columns.Length-1,Math.Max(0,pos))]+=n;
            }
            int peak=columns.Max();
            if(peak==0)return;
            var bars=new StreamGeometry();
            using(var path=bars.Open()){
                for(int i=0;i<columns.Length;i++){
                    if(columns[i]==0)continue;
                    double h=3+19*Math.Sqrt((double)columns[i]/peak);
                    double x=i*w/columns.Length;
                    path.BeginFigure(new Point(x,47),false,false);
                    path.LineTo(new Point(x,47-h),true,false);
                }
            }
            bars.Freeze();
            Heat.Children.Add(new System.Windows.Shapes.Path{Data=bars,Stroke=Brushes.Turquoise,StrokeThickness=3,Opacity=.88});
        }
        void PaintScLane(int row,double width){
            var track=new Border{Width=width,Height=26,CornerRadius=new CornerRadius(5),Background=new SolidColorBrush(Color.FromArgb(40,228,145,41)),
                Child=new TextBlock{Text="SC",FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(7,0,7,0)}};
            Canvas.SetTop(track,row*LaneHeight);LaneSurface.Children.Add(track);
            // Keep the label away from early SC markers without changing their time.
            if(scTrack.Any(m=>m.Time>=Pan.Value&&m.Time<Pan.Value+34*SpanSeconds/width))
                ((TextBlock)track.Child).HorizontalAlignment=HorizontalAlignment.Right;
            double end=-100;
            foreach(var m in scTrack){
                double x=(m.Time-Pan.Value)*width/SpanSeconds;
                if(x<0||x>width||x<end+4)continue;
                bool hidden=removedChat.Contains(m.Key);
                var mark=new Border{Width=6,Height=22,CornerRadius=new CornerRadius(3),Cursor=Cursors.Hand,Tag=m,
                    ToolTip=Stamp(m.Time)+"  "+m.Display+(hidden?"（已移除）":""),
                    Background=hidden?Brushes.Gray:m.Price>=500?Brushes.Coral:m.Price>=100?Brushes.Orange:Brushes.DeepSkyBlue};
                Canvas.SetLeft(mark,Math.Min(width-6,x));Canvas.SetTop(mark,row*LaneHeight+2);
                LaneSurface.Children.Add(mark);end=x;
            }
        }

        sealed class ChatMatch
        {
            public ClipMessage Message=null!;
            public bool Hidden;
            public string Label=>(Hidden?"× ":"")+Stamp(Message.Time)+"  "+Message.Display;
        }
        readonly List<ClipMessage> matchList=new();
        int matchPage;
        const int PageSize=40;
        void OpenChatSearch(object sender,RoutedEventArgs e){
            if(e.OriginalSource!=ChatSearch)return;
            if(chatReady)SearchEntries(false);
            else CommentsClick(sender,e);
        }
        void QueryKey(object sender,KeyEventArgs e){
            if(e.Key==Key.Enter){FindChat(sender,e);e.Handled=true;}
        }
        void FindChat(object sender,RoutedEventArgs e){
            if(!chatReady&&!loadingComments&&editSession!=null&&!syncingChat&&sender!=this){
                CommentsClick(sender,e);return;
            }
            SearchEntries(false);
        }
        void SearchEntries(bool append){
            string query=QueryChat.Text.Trim();
            bool sc=SearchSC.IsChecked==true,removed=SearchRemoved.IsChecked==true;
            if(!append||query!=lastQuery){matchList.Clear();matchPage=0;searched=0;lastQuery=query;}
            int before=matchList.Count;
            lock(liveMessages){
                while(searched<liveMessages.Count){
                    var m=liveMessages[searched++];
                    if((!sc||m.Sc)&&removed==removedChat.Contains(m.Key)&&m.Display.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)
                        matchList.Add(m);
                }
            }
            if(append&&before>=PageSize*(matchPage+1)&&matchList.Count>=before){
                LaterMatches.IsEnabled=matchList.Count>PageSize*(matchPage+1);
                MatchInfo.Text=$"{matchList.Count} 条  ·  第 {matchPage+1}/{(matchList.Count+PageSize-1)/PageSize} 页  ·  共 {scTrack.Count} 条 SC";
                return;
            }
            if(!append||matchList.Count!=before||before==0)ShowMatches();
        }
        string lastQuery="";
        int searched;
        void MatchPage(object sender,RoutedEventArgs e){
            matchPage+=int.Parse((string)((Button)sender).Tag);ShowMatches();
        }
        void ShowMatches(){
            int pages=Math.Max(1,(matchList.Count+PageSize-1)/PageSize);
            matchPage=Math.Max(0,Math.Min(pages-1,matchPage));
            var keep=(Matches.SelectedItem as ChatMatch)?.Message;
            var items=matchList.Skip(matchPage*PageSize).Take(PageSize).Select(m=>new ChatMatch{Message=m,Hidden=removedChat.Contains(m.Key)}).ToList();
            Matches.ItemsSource=items;
            Matches.SelectedItem=items.FirstOrDefault(m=>m.Message==keep)??items.FirstOrDefault();
            EarlierMatches.IsEnabled=matchPage>0;LaterMatches.IsEnabled=matchPage+1<pages;
            RemoveChat.Content=SearchRemoved.IsChecked==true?"恢复单条":"移除单条";
            MatchInfo.Text=chatReady?$"{matchList.Count} 条  ·  第 {matchPage+1}/{pages} 页  ·  共 {scTrack.Count} 条 SC":"等待弹幕";
        }
        void MatchChanged(object sender,SelectionChangedEventArgs e){
            if(MatchDetail!=null)MatchDetail.Text=(Matches.SelectedItem as ChatMatch)?.Message.Display??"";
        }
        void GoChat(object sender,RoutedEventArgs e){
            if(Matches.SelectedItem is ChatMatch hit)Locate(hit.Message);
        }
        void Locate(ClipMessage m){
            if(m.Time>source.Duration){ClipHint.Text="弹幕在当前缓存之后，请先点「更新范围」。";return;}
            previewPlayer?.SetPause(true);Seek(m.Time);CenterOn(cursor);
            ClipHint.Text=Stamp(m.Time)+"  "+m.Display;
        }
        void ToggleMessage(object sender,RoutedEventArgs e){
            if(exporting||!(Matches.SelectedItem is ChatMatch hit))return;
            Checkpoint();
            if(!removedChat.Remove(hit.Message.Key)){
                if(removedChat.Count>=50000){ClipHint.Text="单条移除达到上限，请使用屏蔽词。";return;}
                removedChat.Add(hit.Message.Key);
            }
            CustomChat.IsChecked=true;InvalidateChat();
            RefreshChatView();SearchEntries(false);Checkpoint();
            ClipHint.Text=hit.Hidden?"已恢复这条弹幕。":"已从剪辑中移除，勾选「已移除」可恢复。原文件保留。";
        }
        void ExtendContext(object sender,RoutedEventArgs e){
            if(exporting||source.Duration<=0)return;
            Checkpoint();
            left=Math.Max(0,left-5);right=Math.Min(source.Duration,right+5);
            Bounds();RangeMessage();CenterOn(left);Checkpoint();
            ClipHint.Text="已向前后各补 5 秒，超出部分截到视频边界。";
        }
        sealed class LiveNote{
            public int Room;
            public DateTime At;
            public string Host="";
        }
        string NotesPath=>System.IO.Path.Combine(System.IO.Path.GetDirectoryName(SettingsFile)!,"live-marks.json");
        void RememberLive(){
            if(_selectedRoom==null)return;
            try{
                var notes=ProfileFile.Read<LiveNote[]>(NotesPath)??Array.Empty<LiveNote>();
                var note=new LiveNote{Room=_selectedRoom.RoomConfig.RoomId,At=DateTime.UtcNow,Host=_selectedRoom.Name??""};
                kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(NotesPath,Newtonsoft.Json.JsonConvert.SerializeObject(
                    new[]{note}.Concat(notes.Where(n=>n!=null&&(n.Room!=note.Room||(note.At-n.At).TotalSeconds>5))).Take(500)));
                if(editingLocal||editSession==null)System.Windows.MessageBox.Show("已保存时间点。请保留本场录播，之后在时间轴的工程菜单选择「直播收藏」。","直播收藏");
            }catch(Exception ex){System.Windows.MessageBox.Show("保存收藏失败 · "+ex.Message);}
        }
        void OpenLiveNotes(){
            if(editSession==null||!editingLocal||selectedFile==null||songEdit!=null||exporting||projectBusy)return;
            try{
                var entry=selectedFile;
                var notes=ProfileFile.Read<LiveNote[]>(NotesPath)??Array.Empty<LiveNote>();
                var start=entry.Date.ToUniversalTime();
                var matches=notes.Where(n=>n!=null&&(n.Room.ToString()==entry.Room||n.Host==entry.Anchor)&&n.At>=start&&n.At<=start.AddSeconds(source.Duration+5)).OrderBy(n=>n.At).ToArray();
                if(matches.Length==0){ClipHint.Text="没有匹配本场的收藏。请从场次列表打开当时的录播。";return;}
                var list=new ListBox{ItemsSource=matches.Select(n=>n.At.ToLocalTime().ToString("MM-dd HH:mm:ss")+"  ·  "+n.Host).ToArray(),SelectedIndex=0,MaxHeight=280};
                if(!EditorDialog("直播收藏 · 按录制时间估算",list,"定位前 30 秒")||entry!=selectedFile||list.SelectedIndex<0)return;
                var end=Math.Min(source.Duration,(matches[list.SelectedIndex].At-start).TotalSeconds);
                if(end<.5)return;
                Checkpoint();left=Math.Max(0,end-30);right=end;Seek(left);CenterOn(left);Bounds();Checkpoint();
                ClipHint.Text="已定位收藏。直播延迟或中间断流可能造成偏差，请连播核对。";
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void MarkLiveEdge(object sender,RoutedEventArgs e){
            if(editingLocal||editSession==null||source.Duration<=0||exporting)return;
            RememberLive();AddManual((int)source.Duration);
            HeatHint.Text="已标记最新可剪位置 "+Stamp((int)source.Duration)+"，可继续回看。";
        }
    }
}
