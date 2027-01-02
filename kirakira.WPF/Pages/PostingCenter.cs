#nullable disable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.IO;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages {
    internal static class PostingCenter {
        static Window Dialog(FrameworkElement owner,string title,object content,int w=740,int h=560){
            var window=new Window{Owner=Window.GetWindow(owner),Title=title,Width=Math.Min(w,SystemParameters.WorkArea.Width-32),
                Height=Math.Min(h,SystemParameters.WorkArea.Height-48),WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=content};
            window.SetResourceReference(Control.BackgroundProperty,"MacCardBrush");window.SetResourceReference(Control.ForegroundProperty,"MacTextPrimaryBrush");
            return window;
        }
        static TextBlock Label(string text,int size=14)=>new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=size,Margin=new Thickness(2,6,2,6)};
        static Button Add(Panel parent,string text,Action click,bool primary=false){
            var b=new Button{Content=text,Margin=new Thickness(0,4,8,4),MinHeight=32,Padding=new Thickness(12,4,12,4)};
            b.SetResourceReference(FrameworkElement.StyleProperty,primary?"MacAccentButtonStyle":"MacQuietButtonStyle");
            b.Click+=(_,__)=>{try{click();}catch(Exception ex){Prompt(b,ex.Message);}};parent.Children.Add(b);return b;
        }
        // Close, Escape and the default button never authorize a public post.
        internal static MessageBoxResult Prompt(FrameworkElement owner,string text,string title="投稿提示",
            string confirm=null,string alternative=null){
            var root=new DockPanel{Margin=new Thickness(20,16,20,16)};
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
            var label=Label(text);label.SetResourceReference(TextBlock.ForegroundProperty,"MacTextPrimaryBrush");
            root.Children.Add(new ScrollViewer{Content=label,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            var dialog=Dialog(owner,title,root,500,alternative!=null?330:234);
            dialog.ShowInTaskbar=false;
            MessageBoxResult result=MessageBoxResult.Cancel;
            void Finish(MessageBoxResult choice){result=choice;dialog.Close();}
            if(confirm!=null){
                Add(actions,"取消",()=>Finish(MessageBoxResult.Cancel)).IsCancel=true;
                if(alternative!=null)
                    Add(actions,alternative,()=>Finish(MessageBoxResult.No),true).IsDefault=true;
                Add(actions,confirm,()=>Finish(MessageBoxResult.Yes),alternative==null);
            }else Add(actions,"知道了",()=>Finish(MessageBoxResult.OK),true).IsDefault=true;
            dialog.ShowDialog();
            return result;
        }
        internal static bool Preview(FrameworkElement owner,UploadOverrides d,ImageSource cover,string files,string section){
            var body=new StackPanel{Margin=new Thickness(22)};
            var dialog=Dialog(owner,"公开投稿前预览",new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},640,680);
            if(cover!=null)body.Children.Add(new Image{Source=cover,Height=220,Stretch=Stretch.Uniform});
            body.Children.Add(Label(string.IsNullOrWhiteSpace(d.Title)?"请返回填写标题":d.Title,21));
            body.Children.Add(Label((UserSessionStore.Load()?.Username??"未登录")+"   ·   "+section+"   ·   "+(d.Copyright==1?"自制":"转载")));
            body.Children.Add(Label(d.Desc??""));body.Children.Add(Label("标签   "+d.Tags));
            body.Children.Add(Label("封面   "+(d.CoverPath==null?"自动生成，提交时以生成结果为准":Path.GetFileName(d.CoverPath))));
            if(d.Copyright==2)body.Children.Add(Label("来源   "+(string.IsNullOrWhiteSpace(d.Source)?d.Title+"【直播录像】":d.Source)));
            body.Children.Add(Label((d.NoReprint?"禁止转载":"允许转载")+"   ·   "+(d.CloseDanmu?"关闭弹幕":"允许弹幕")+"   ·   "+(d.CloseReply?"关闭评论":"允许评论")));
            body.Children.Add(Label(files));var actions=new WrapPanel();body.Children.Add(actions);
            Add(actions,"返回编辑",()=>dialog.DialogResult=false).IsCancel=true;
            Add(actions,"确认公开投稿",()=>dialog.DialogResult=true,true).IsEnabled=!string.IsNullOrWhiteSpace(d.Title);
            return dialog.ShowDialog()==true;
        }
        internal static void Templates(FrameworkElement owner,long uid){
            if(uid<=0){Prompt(owner,"请先登录");return;}
            var panel=new StackPanel{Margin=new Thickness(20)};
            var dialog=Dialog(owner,"投稿模板",new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},570,590);
            var saved=new ComboBox{DisplayMemberPath="Key"};panel.Children.Add(saved);
            panel.Children.Add(Label("主播留空时作为同类型的通用模板，指定主播的模板优先。留空的字段沿用原设置。"));
            var type=new ComboBox{ItemsSource=new[]{"录播","普通切片","歌舞"},SelectedIndex=0};panel.Children.Add(type);
            TextBox Box(string name,int length){
                panel.Children.Add(Label(name));var box=new TextBox{MaxLength=length,MinHeight=30,AcceptsReturn=length==2000,TextWrapping=TextWrapping.Wrap};
                panel.Children.Add(box);return box;
            }
            var host=Box("主播名称",100);var title=Box("标题    可用 {主播} 和 {标题}，歌舞的标题为歌名",80);
            var tags=Box("标签    多个标签用逗号分隔",512);var desc=Box("简介",2000);desc.MinHeight=74;
            PostingDesk.Item selected=null;
            void Reload(){
                selected=null;
                saved.ItemsSource=new[]{new {Key="新建模板",Item=(PostingDesk.Item)null}}.Concat(PostingDesk.Items(uid,true)
                    .Select(i=>new{Key=i.Kind+"   ·   "+(i.Name==""?"通用":i.Name),Item=i})).ToList();
                saved.SelectedValuePath="Item";saved.SelectedIndex=0;
            }
            saved.SelectionChanged+=(_,__)=>{
                selected=saved.SelectedValue as PostingDesk.Item;
                host.Text=selected?.Name??"";type.SelectedItem=selected?.Kind??"录播";
                title.Text=selected?.Fields.Title??"";tags.Text=selected?.Fields.Tags??"";desc.Text=selected?.Fields.Desc??"";
            };Reload();
            var actions=new WrapPanel();panel.Children.Add(actions);
            var example=Box("预览用标题或歌名",80);example.Text="直播精彩片段";
            var preview=Label("");panel.Children.Add(preview);
            void Preview(){
                var nick=string.IsNullOrWhiteSpace(host.Text)?"主播":host.Text;
                string Value(TextBox box,string fallback)=>string.IsNullOrWhiteSpace(box.Text)?fallback:PostingDesk.Expand(box.Text,nick,example.Text);
                preview.Text="文案预览 · "+Value(title,example.Text)+"\\n"+Value(tags,"沿用原标签")+"\\n"+Value(desc,"沿用原简介");
            }
            foreach(var field in new[]{host,title,tags,desc,example})field.TextChanged+=(_,__)=>Preview();
            Preview();
            Add(actions,"保存模板",()=>{
                if(UserSessionStore.Load()?.Uid!=uid)throw new InvalidDataException("登录账号已切换");
                var item=new PostingDesk.Item{Name=host.Text,Kind=(string)type.SelectedItem,Fields=new UploadOverrides{Title=title.Text,Tags=tags.Text,Desc=desc.Text}};
                if(PostingDesk.Items(uid,true).Any(x=>x.Kind==item.Kind&&string.Equals(x.Name,item.Name.Trim(),StringComparison.OrdinalIgnoreCase))&&
                    Prompt(dialog,"替换已有的同名模板？","保存模板","替换")!=MessageBoxResult.Yes)return;
                PostingDesk.Save(uid,item,true);dialog.Close();
            },true);
            Add(actions,"删除所选",()=>{if(selected!=null&&Prompt(dialog,"删除所选模板？","投稿模板","删除")==MessageBoxResult.Yes){
                PostingDesk.Remove(uid,selected.Key,true);Reload();
            }});
            dialog.ShowDialog();
        }
        static void SortQueue(Window owner){
            var queue=BiliUploadQueue.Instance;
            var body=new DockPanel{Margin=new Thickness(16)};
            var dialog=Dialog(owner,"上传顺序",body,590,440);
            var hint=Label("拖动调整等待中的上传任务，正在传输的文件不受影响。预约时间和自动处理时段仍然有效。");
            DockPanel.SetDock(hint,Dock.Top);body.Children.Add(hint);
            var list=new ListBox{AllowDrop=true};body.Children.Add(list);
            void Reload(){
                var jobs=queue.WaitingList();list.ItemsSource=jobs;
                if(jobs.Length==0)hint.Text="当前没有等待中的自动上传任务。";
            }
            BiliUploadQueue.Slot Item(object source)=>source is DependencyObject obj?
                (ItemsControl.ContainerFromElement(list,obj) as ListBoxItem)?.DataContext as BiliUploadQueue.Slot:null;
            BiliUploadQueue.Slot active=null;
            Point start=default;
            list.PreviewMouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(list);active=Item(e.OriginalSource);};
            list.PreviewMouseMove+=(_,e)=>{
                if(active==null||e.LeftButton!=System.Windows.Input.MouseButtonState.Pressed||Math.Abs(e.GetPosition(list).Y-start.Y)<6)return;
                var moving=active;active=null;DragDrop.DoDragDrop(list,new DataObject(typeof(BiliUploadQueue.Slot),moving),DragDropEffects.Move);
            };
            list.Drop+=(_,e)=>{
                var target=Item(e.OriginalSource);
                if(target!=null&&e.Data.GetData(typeof(BiliUploadQueue.Slot)) is BiliUploadQueue.Slot row){
                    hint.Text=queue.Reorder(row,target)?"已调整本次队列顺序。":"任务已变化，请重新拖动。";Reload();
                }
            };
            Reload();dialog.ShowDialog();
        }
        static async Task CalendarView(Window owner,long uid){
            var records=await Task.Run(()=>PlaybackPage.ScheduleFor(uid));
            if(!owner.IsVisible||UserSessionStore.Load()?.Uid!=uid)return;
            var panel=new DockPanel{Margin=new Thickness(16)};
            var tip=Label("本机定时记录，重启后需在定时队列重新确认。");
            DockPanel.SetDock(tip,Dock.Top);panel.Children.Add(tip);
            var date=new Calendar{SelectedDate=records.Length>0?records[0].when.Date:DateTime.Today,Margin=new Thickness(0,0,12,0)};
            date.DisplayDate=date.SelectedDate.Value;
            DockPanel.SetDock(date,Dock.Left);panel.Children.Add(date);
            var list=new ListBox();panel.Children.Add(list);
            void ShowDate(){
                var rows=records.Where(x=>x.when.Date==date.SelectedDate).Select(x=>x.when.ToString("HH:mm")+"  "+x.title).ToArray();
                list.ItemsSource=rows.Length>0?rows:new[]{"这一天没有预约。"};
            }
            date.SelectedDatesChanged+=(_,__)=>ShowDate();ShowDate();
            Dialog(owner,"定时投稿日历",panel,640,380).ShowDialog();
        }

        sealed class Entry{
            public string State{get;set;}
            public string Text{get;set;}
            public string BV;
            public string QueuePath;
            // Labels are not unique, and upload status changes while the dialog is open.
            public string Identity=>Draft!=null?"draft:"+Draft.Key:Receipt!=null?"receipt:"+Receipt.ReceiptName:
                QueuePath!=null?"queue:"+QueuePath:null;
            public bool CanCheck=>Receipt!=null && !Receipt.Pending && ValidVideo;
            public bool ValidVideo=>System.Text.RegularExpressions.Regex.IsMatch(BV??"",@"\ABV[A-Za-z0-9]{10}\z");
            public string Hint{get;set;}
            public double Percent{get;set;}
            public Visibility Meter{get;set;}=Visibility.Collapsed;
            public UploadHistoryStore.Receipt Receipt;
            public PostingDesk.Item Draft;
            public Action Act;
            public override string ToString()=>State+"     "+Text;
        }
        internal static void Show(FrameworkElement owner,Action<string> openDraft){
            var root=new DockPanel{Margin=new Thickness(18)};var window=Dialog(owner,"投稿管理",root,820,590);
            var head=new StackPanel();DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
            var login=Label("正在检查登录状态");head.Children.Add(login);
            var tabs=new ComboBox{ItemsSource=new[]{"全部","草稿","待投稿","上传中","审核中 / 待复核","待核实","需处理","已完成"},SelectedIndex=0,MinWidth=155};
            var bar=new WrapPanel();head.Children.Add(bar);bar.Children.Add(tabs);
            var search=new TextBox{Margin=new Thickness(0,7,0,1),MinWidth=140,ToolTip="搜索标题、BV 号或状态"};
            search.SetResourceReference(FrameworkElement.StyleProperty,"EditorField");
            var queryRow=new DockPanel();head.Children.Add(queryRow);
            var titleLabel=Label("查找稿件  ");titleLabel.VerticalAlignment=VerticalAlignment.Center;
            queryRow.Children.Add(titleLabel);
            var count=Label("");DockPanel.SetDock(count,Dock.Right);queryRow.Children.Add(count);
            var clear=Add(queryRow,"清空",()=>{search.Clear();search.Focus();});
            DockPanel.SetDock(clear,Dock.Right);clear.Visibility=Visibility.Collapsed;
            search.PreviewKeyDown+=(_,e)=>{
                if(e.Key==System.Windows.Input.Key.Escape && search.Text.Length>0){search.Clear();e.Handled=true;}
            };
            queryRow.Children.Add(search);
            var foot=new WrapPanel();DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
            var list=new ListBox{Margin=new Thickness(0,10,0,8)};
            list.SetResourceReference(ItemsControl.ItemTemplateProperty,"PostingEntryRow");
            list.SetResourceReference(Control.BackgroundProperty,"MacCardBrush");
            list.SetResourceReference(Control.BorderBrushProperty,"MacBorderBrush");
            list.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            var session=UserSessionStore.Load();long uid=session?.Uid??0;
            var entries=new List<Entry>();var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
            bool busy=false,checking=false;
            var empty=Label("正在读取投稿记录…",13);
            empty.HorizontalAlignment=HorizontalAlignment.Center;
            empty.VerticalAlignment=VerticalAlignment.Center;
            empty.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
            empty.IsHitTestVisible=false;
            var body=new Grid();
            body.Children.Add(list);body.Children.Add(empty);root.Children.Add(body);
            void Filter(){
                var previous=list.SelectedItem as Entry;
                string query=search.Text.Trim();
                var rows=entries.Where(x=>(tabs.SelectedIndex==0||x.State==(string)tabs.SelectedItem)
                    &&x.ToString().IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToList();
                count.Text="  "+rows.Count+" 条";
                clear.Visibility=search.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
                empty.Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
                empty.Text=query.Length!=0?"未找到匹配的稿件，试试清空搜索。":tabs.SelectedIndex==0?"暂无投稿记录。":"这个分类暂无稿件。";
                list.ItemsSource=rows;
                list.SelectedItem=previous?.Identity!=null?rows.FirstOrDefault(x=>x.Identity==previous.Identity):
                    rows.FirstOrDefault(x=>ReferenceEquals(x,previous));
                window.Title="投稿管理   ·   "+rows.Count+" 条";
            }
            DateTime nextLogin=DateTime.MinValue;
            async Task Refresh(){
                if(busy)return;busy=true;
                try{
                    if((UserSessionStore.Load()?.Uid??0)!=uid){window.Close();return;}
                    var local=await Task.Run(()=>(PostingDesk.Items(uid),UploadHistoryStore.Recent()));
                    var queue=await PlaybackPage.ListPostsAsync();
                    if(!window.IsVisible)return;
                    if((UserSessionStore.Load()?.Uid??0)!=uid){window.Close();return;}
                    entries.Clear();
                    foreach(var j in TaskBoard.Snapshot(null).Where(x=>x.Category=="上传"&&(x.Meter==Visibility.Visible||x.Retry!=null||x.Pending&&x.Status.Contains("按队列"))))
                        entries.Add(new Entry{Meter=j.Meter,Percent=j.Percent,Hint=j.Advice,State=j.Retry!=null?"需处理":j.Status.Contains("排队")||j.Status.Contains("按队列")?"待投稿":"上传中",Text=j.Title+"    "+j.Status});
                    foreach(var j in queue)entries.Add(new Entry{QueuePath=j.PostPath,State="待投稿",Text=j.Title+"    "+j.Status,Act=()=>PlaybackPage.ResumePost(window,j.PostPath)});
                    foreach(var d in local.Item1)entries.Add(new Entry{State="草稿",Draft=d,Text=d.Fields.Title+"    "+Path.GetFileName(d.File),Act=()=>{
                        if(!File.Exists(d.File)||PostingDesk.Draft(uid,d.File)!=d.Key)throw new IOException("文件已移动或变化，请重新选取并核对。");
                        window.Close();openDraft(d.File);
                    }});
                    foreach(var r in local.Item2.Where(r=>r.Pending||r.Aid>0||!string.IsNullOrEmpty(r.BV)||!string.IsNullOrEmpty(r.Status)))
                        entries.Add(new Entry{Receipt=r,State=PostingDesk.State(r),Text=(string.IsNullOrEmpty(r.Title)?r.Session:r.Title)+"    "+r.BV+"\n"+r.Status,BV=r.BV,
                            Hint=PostingDesk.State(r)=="待核实"?"请到创作中心核对，避免重复投稿。":PostingDesk.State(r)=="需处理"?
                                (r.Aid>0?"已保留素材，请核对原稿和退回原因。":ClipDelivery.Advice(r.Status??"")):""});
                    Filter();
                    if(DateTime.UtcNow>=nextLogin){
                        nextLogin=DateTime.UtcNow.AddMinutes(5);
                        var current=UserSessionStore.Load();
                        if((current?.Uid??0)!=uid){window.Close();return;}
                        login.Text=await BiliUploadService.LoginStatus(current);
                    }
                }catch{login.Text="部分记录无法读取，可稍后刷新。";if(list.Items.Count==0)empty.Text="请点击刷新重试。";}finally{busy=false;}
            }
            tabs.SelectionChanged+=(_,__)=>Filter();search.TextChanged+=(_,__)=>Filter();
            Add(bar,"刷新",()=>{nextLogin=DateTime.MinValue;_=Refresh();});Add(bar,"投稿模板",()=>Templates(window,uid));
            Add(bar,"上传顺序",()=>SortQueue(window));
            Add(bar,"投稿日历",async ()=>{try{await CalendarView(window,uid);}catch{Prompt(window,"读取定时记录失败");}});
            Add(bar,"定时队列",async ()=>{try{await PlaybackPage.ReviewQueue(window);await Refresh();}catch(Exception ex){if(window.IsVisible)Prompt(window,ex.Message);}});
            var open=Add(foot,"打开所选",()=>{
                if(!(list.SelectedItem is Entry entry))return;
                if(entry.Act!=null)entry.Act();
                else if(entry.ValidVideo)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.bilibili.com/video/"+entry.BV){UseShellExecute=true});
                else Prompt(window,entry.Text);
            },true);
            Button verify=null,remove=null;
            verify=Add(foot,"复核所选稿件",async ()=>{
                if(checking)return;
                if(!(list.SelectedItem is Entry row)||row.Receipt==null){Prompt(window,"请先选择一条已提交的稿件。");return;}
                try{
                    checking=true;UpdateActions();login.Text="正在复核稿件…";
                    login.Text=await UploadHistoryStore.CheckOne(row.Receipt);
                    await Refresh();
                }catch{login.Text="无法完成复核，请检查网络或前往创作中心核实。";}
                finally{checking=false;UpdateActions();}
            });
            remove=Add(foot,"删除所选草稿",()=>{
                if(list.SelectedItem is Entry row &&row.Draft!=null&&Prompt(window,"将删除以下投稿草稿，保留视频和封面。\n"+row.Text+"\n"+row.Draft.File,"草稿箱","删除")==MessageBoxResult.Yes){
                    PostingDesk.Remove(uid,row.Draft.Key);RecognitionCache.Remove(row.Draft.Key);_=Refresh();
                }
            });
            void UpdateActions(){
                var current=list.SelectedItem as Entry;
                open.IsEnabled=current!=null;
                open.Content=current?.Draft!=null?"继续编辑":current?.ValidVideo==true?"查看稿件":current?.QueuePath!=null?"恢复投稿":"打开所选";
                remove.IsEnabled=current?.Draft!=null;
                verify.IsEnabled=!checking && current?.CanCheck==true;
            }
            list.SelectionChanged+=(_,__)=>UpdateActions();UpdateActions();
            Add(foot,"去创作中心核对",()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://member.bilibili.com/platform/upload-manager/article"){UseShellExecute=true}));
            DateTime checkAgain=DateTime.MinValue;
            timer.Tick+=async (_,__)=>{
                await Refresh();
                if(!window.IsVisible||checking||busy||DateTime.UtcNow<checkAgain)return;
                checkAgain=DateTime.UtcNow.AddMinutes(1);
                var review=entries.FirstOrDefault(x=>x.CanCheck&&x.Receipt!=null&&!x.Receipt.Checked&&
                    x.State=="审核中 / 待复核"&&x.Receipt.LastCheck<DateTime.UtcNow.AddMinutes(-15));
                if(review==null)return;
                try{checking=true;UpdateActions();await UploadHistoryStore.CheckOne(review.Receipt);}
                catch(Exception){login.Text="后台复核暂不可用，可手动到创作中心核对。";}
                finally{checking=false;UpdateActions();}
            };window.Closed+=(_,__)=>timer.Stop();
            window.Loaded+=async (_,__)=>{
                timer.Start();await Refresh();

            };
            window.ShowDialog();
        }
    }
}
