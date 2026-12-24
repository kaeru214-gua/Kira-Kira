using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using kirakira.Core;
using kirakira.WPF.Services;
namespace kirakira.WPF.Controls
{
    internal sealed class FollowImport : Window
    {
        static readonly HttpClient Http=new HttpClient(new HttpClientHandler {
            UseCookies=false,AllowAutoRedirect=false,AutomaticDecompression=System.Net.DecompressionMethods.GZip|System.Net.DecompressionMethods.Deflate
        }){Timeout=TimeSpan.FromSeconds(12)};
        internal static bool IsVirtual(JToken row)
        {
            string area=(string)row["parent_area_name"]??(string)row["area_v2_parent_name"]??"";
            return area=="虚拟主播" || area=="虚拟区" || area=="虚拟UP主" ||
                (area=="" && ((int?)row["parent_area_id"]??(int?)row["area_v2_parent_id"])==9);
        }
        static async Task<JObject> Read(UserSession user,string url,CancellationToken token,long[] batch=null)
        {
            using(var req=new HttpRequestMessage(batch==null?HttpMethod.Get:HttpMethod.Post,url)){
                req.Headers.Referrer=new Uri("https://space.bilibili.com/"+user.Uid);
                req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/132.0.0.0 Safari/537.36");
                req.Headers.TryAddWithoutValidation("Cookie",user.Cookie);
                if(batch!=null)req.Content=new StringContent(new JObject{["uids"]=new JArray(batch)}.ToString(),System.Text.Encoding.UTF8,"application/json");
                using(var response=await Http.SendAsync(req,token)){
                    response.EnsureSuccessStatusCode();
                    var result=JObject.Parse(await response.Content.ReadAsStringAsync());
                    if((int?)result["code"]!=0)throw new Exception("B 站返回 "+result["code"]);
                    return result;
                }
            }
        }
        internal static async Task Fetch(UserSession session,Action<JToken> add,CancellationToken token)
        {
            var seen=new HashSet<long>();
            for(int page=1;;page++){
                var result=await Read(session,"https://api.bilibili.com/x/relation/followings?vmid="+session.Uid+"&pn="+page+"&ps=50&order=desc",token);
                var list=result.SelectToken("data.list") as JArray;
                if(list==null || list.Count==0)break;
                var ids=list.Select(x=>(long?)x["mid"]??0).Where(x=>x>0 && seen.Add(x)).ToArray();
                if(ids.Length==0)break;
                var rooms=await Read(session,"https://api.live.bilibili.com/room/v1/Room/get_status_info_by_uids",token,ids);
                if(rooms["data"] is JObject map)
                    foreach(var id in ids){
                        var room=map[id.ToString()];
                        if(room is JObject && IsVirtual(room) && (int?)room["room_id"]>0) add(room);
                    }
                if(seen.Count>=((int?)result.SelectToken("data.total")??int.MaxValue)||list.Count<50)break;
                await Task.Delay(450,token);
            }
        }
        public FollowImport(IRecorder rec,UserSession session)
        {
            Title="导入关注的虚拟主播";Width=640;Height=520;MaxWidth=SystemParameters.WorkArea.Width;MaxHeight=SystemParameters.WorkArea.Height;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty,"MacCardBrush");SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            var stop=new CancellationTokenSource();
            Closed+=(_,__)=>stop.Cancel();
            var panel=new DockPanel{Margin=new Thickness(24)};
            Content=panel;
            void Place(UIElement element,Dock side){DockPanel.SetDock(element,side);panel.Children.Add(element);}
            Place(new TextBlock{Text="从关注列表添加虚拟主播",FontSize=22,FontWeight=FontWeights.Bold},Dock.Top);
            var all=new CheckBox{Content="全选",IsChecked=true,Margin=new Thickness(0,12,0,6)};
            Place(all,Dock.Top);
            var status=new TextBlock{Text="正在核对直播分区…",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
            Place(status,Dock.Top);
            var actions=new StackPanel{HorizontalAlignment=HorizontalAlignment.Right,Orientation=Orientation.Horizontal,Margin=new Thickness(0,12,0,0)};
            var skip=new Button{Content="暂不添加",IsCancel=true};
            var ok=new Button{Content="添加到本地",IsEnabled=false,Margin=new Thickness(12,0,0,0)};
            ok.SetResourceReference(StyleProperty,"MacAccentButtonStyle");
            actions.Children.Add(skip);actions.Children.Add(ok);Place(actions,Dock.Bottom);
            var tiles=new WrapPanel();
            panel.Children.Add(new ScrollViewer{Content=tiles,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            var choices=new Dictionary<int,CheckBox>();
            bool complete=false,selectAll=true;
            bool Exists(int id)=>rec.Rooms.Any(r=>r.RoomConfig.RoomId==id || r.ShortId==id);
            void Update(){
                var n=choices.Values.Count(x=>x.IsChecked==true);
                all.IsChecked=choices.Count==0?selectAll:n==choices.Count;
                ok.Content="添加到本地 ("+n+")";ok.IsEnabled=complete && n>0;
            }
            all.Click+=(_,__)=>{selectAll=all.IsChecked==true;foreach(var c in choices.Values)c.IsChecked=selectAll;Update();};
            ok.Click+=(_,__)=>{
                if(UserSessionStore.Load()?.Uid!=session.Uid){status.Text="登录账号已变化，请重新打开";return;}
                int failed=0;
                foreach(var pair in choices.Where(x=>x.Value.IsChecked==true && !Exists(x.Key)))
                    try{rec.AddRoom(pair.Key,RecordingModeSettings.AutoRecordEnabled);}catch{failed++;}
                try{rec.SaveConfig();}catch{status.Text="保存失败，请检查工作目录后重试";return;}
                if(failed==0)DialogResult=true;
                else status.Text=failed+" 个房间添加失败，请重试";
            };
            Loaded+=async (_,__)=>{
                try{
                    await Fetch(session,row=>{
                        int id=(int)row["room_id"];
                        if(Exists(id)||choices.ContainsKey(id)||stop.IsCancellationRequested)return;
                        var name=(string)row["uname"]??id.ToString();
                        var tile=new StackPanel{Width=126,Margin=new Thickness(0,8,0,8)};
                        var portrait=new System.Windows.Shapes.Ellipse{Width=58,Height=58,Fill=Brushes.LightGray};
                        var url=(string)row["face"]??"";
                        if(url.StartsWith("//"))url="https:"+url;
                        if(Uri.TryCreate(url,UriKind.Absolute,out var uri) && uri.Host.EndsWith(".hdslb.com",StringComparison.OrdinalIgnoreCase)){
                            try{portrait.Fill=new ImageBrush(new BitmapImage(new UriBuilder(uri){Scheme="https",Port=-1}.Uri)){Stretch=Stretch.UniformToFill};}catch{}
                        }
                        tile.Children.Add(portrait);
                        tile.Children.Add(new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Center,Margin=new Thickness(0,5,0,0)});
                        var check=new CheckBox{Content=tile,ToolTip=name+" · "+id,IsChecked=selectAll,Width=172,Cursor=System.Windows.Input.Cursors.Hand};
                        check.Click+=(a,b)=>Update();
                        choices.Add(id,check);tiles.Children.Add(check);Update();
                    },stop.Token);
                    status.Text=choices.Count==0?"没有可新增的虚拟主播。仍可从首页手动添加房间。":"点击头像调整选择。"+(RecordingModeSettings.AutoRecordEnabled?"当前为录制模式，添加后将监控开播并录制。":"确认后才会加入首页直播卡片。");
                }catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}
                catch(Exception){status.Text="关注列表未完整读取，可添加已确认的房间，稍后从设置中重试。";}
                complete=true;Update();
            };
        }
    }
}
