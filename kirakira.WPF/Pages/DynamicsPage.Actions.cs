using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using kirakira.WPF.Services;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class DynamicsPage
    {
        private void FeedScrolled(object sender,ScrollChangedEventArgs e)
        {
            if(DynamicTop!=null && e.OriginalSource==FeedScroll)
            {
                DynamicTop.Visibility=e.VerticalOffset>150?Visibility.Visible:Visibility.Collapsed;
                if(e.VerticalChange!=0 && e.ExtentHeightChange==0 && e.ViewportHeightChange==0){
                    var index=FeedList.ItemContainerGenerator.ContainerFromIndex(cardIndex) as FrameworkElement;
                    if(index!=null && Math.Abs(index.TranslatePoint(new Point(),FeedList).Y-e.VerticalOffset)>1)
                        for(int i=0;i<visibleItems.Count;i++){
                            var c=FeedList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                            if(c==null || c.TranslatePoint(new Point(),FeedList).Y>e.VerticalOffset+1)break;
                            cardIndex=i;
                        }
                    if(e.VerticalChange>0 && e.VerticalOffset>=FeedScroll.ScrollableHeight-2 && cursors.Count>0)_=LoadAsync(true);
                }
            }
        }
        private void GoTop(object sender,RoutedEventArgs e){cardIndex=0;FeedScroll.ScrollToTop();}

        private const string ApiRoot="https://api.bilibili.com/x/";
        private static async Task<JToken> SocialRequest(string path, Dictionary<string,string>? form=null, JObject? body=null)
        {
            var session=UserSessionStore.Load();
            var (_,csrf)=DanmakuSender.ReadCredentials();
            bool write=form!=null || body!=null;
            if (write && (session==null || string.IsNullOrEmpty(csrf))) throw new InvalidOperationException("\u8bf7\u5148\u5728\u300c\u6211\u7684\u300d\u767b\u5f55");
            var address=path=="like" ? "https://api.vc.bilibili.com/dynamic_like/v1/dynamic_like/thumb" : ApiRoot+path;
            if (body!=null) address+="?csrf="+Uri.EscapeDataString(csrf);
            using var request=new HttpRequestMessage(write?HttpMethod.Post:HttpMethod.Get,address);
            request.Headers.Referrer=new Uri("https://www.bilibili.com/");
            if (session!=null) request.Headers.TryAddWithoutValidation("Cookie",session.Cookie);
            if(form!=null) { form["csrf"]=csrf; form["csrf_token"]=csrf; request.Content=new FormUrlEncodedContent(form); }
            if(body!=null) request.Content=new StringContent(body.ToString(Newtonsoft.Json.Formatting.None),System.Text.Encoding.UTF8,"application/json");
            using var response=await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var json=JObject.Parse(await response.Content.ReadAsStringAsync());
            if ((int?)json["code"]!=0) throw new InvalidOperationException((string?)json["message"]??"\u8bf7\u6c42\u672a\u6210\u529f");
            return json["data"]??new JObject();
        }

        internal static async void OpenEmotes(Button anchor,TextBox draft)
        {
            var root=new StackPanel();
            var info=new TextBlock {Text="\u6b63\u5728\u8bfb\u53d6\u8d26\u53f7\u8868\u60c5\u2026",TextWrapping=TextWrapping.Wrap};
            root.Children.Add(info);
            var shell=new Border {Padding=new Thickness(12),Width=308,CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),Child=root};
            shell.SetResourceReference(Border.BackgroundProperty,"MacDockBrush");
            shell.SetResourceReference(Border.BorderBrushProperty,"MacBorderBrush");
            shell.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"MacTextPrimaryBrush");
            var popup=new Popup {PlacementTarget=anchor,Placement=PlacementMode.Top,StaysOpen=false,AllowsTransparency=true,Child=shell,IsOpen=true};
            try
            {
                if(UserSessionStore.Load()==null) throw new InvalidOperationException("\u767b\u5f55\u540e\u53ef\u4f7f\u7528\u8d26\u53f7\u8868\u60c5");
                var data=await SocialRequest("emote/user/panel/web?business=reply");
                if(!popup.IsOpen || !anchor.IsVisible) {popup.IsOpen=false;return;}
                bool Available(JToken entry) => (int?)entry["state"]!=1 && (bool?)entry["locked"]!=true && (bool?)entry["unlock"]!=false;
                var packages=(data["packages"] as JArray ?? new JArray()).Where(p=>Available(p) && p["emote"] is JArray a && a.Any(Available)).ToList();
                if(packages.Count==0) throw new InvalidOperationException("\u5f53\u524d\u8d26\u53f7\u6682\u65e0\u53ef\u7528\u8868\u60c5");
                var tabs=new ComboBox {ItemsSource=packages.Select(p=>(string?)p["text"]??"\u8868\u60c5").ToList(),Margin=new Thickness(0,0,0,8)};
                var grid=new WrapPanel();
                var scroll=new ScrollViewer {Content=grid,MaxHeight=218,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                tabs.SelectionChanged+=(_,__)=>{
                    grid.Children.Clear();
                    if(tabs.SelectedIndex<0)return;
                    foreach(var entry in packages[tabs.SelectedIndex]["emote"]!.Where(Available))
                    {
                        var code=(string?)entry["text"];
                        if(string.IsNullOrEmpty(code))continue;
                        var choice=new Button {ToolTip=code,Width=46,Height=44,MinWidth=0,Padding=new Thickness(2)};
                        choice.SetResourceReference(FrameworkElement.StyleProperty,"MacQuietButtonStyle");
                        var uri=LiveEmoticon.LiveImage((string?)entry["url"]);
                        if(uri!=null) choice.Content=new Image {Source=new System.Windows.Media.Imaging.BitmapImage(uri),Stretch=Stretch.Uniform};
                        else choice.Content=new TextBlock { Text=code,FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis };
                        choice.Click+=(_,__)=>{
                            int start=draft.SelectionStart;
                            if(draft.MaxLength>0 && draft.Text.Length-draft.SelectionLength+code!.Length>draft.MaxLength)return;
                            draft.SelectedText=code;draft.CaretIndex=start+code!.Length;popup.IsOpen=false;draft.Focus();
                        };
                        grid.Children.Add(choice);
                    }
                    scroll.ScrollToTop();
                };
                root.Children.Add(tabs);root.Children.Add(scroll);tabs.SelectedIndex=0;info.Visibility=Visibility.Collapsed;
            }
            catch(Exception ex) {info.Text=ex.Message;}
        }

        private async void ActOnPost(object sender,RoutedEventArgs e)
        {
            e.Handled=true;
            if(sender is not Button button || button.DataContext is not DynamicItem item)return;
            var action=(string)button.Tag;
            if(action!="Like"){OpenDiscussion(item,action);return;}
            button.IsEnabled=false;
            try
            {
                await SocialRequest("like",new(){["dynamic_id"]=item.DynamicId,["up"]=item.Liked?"2":"1"});
                item.Changed(action);
            }
            catch(Exception ex){MessageBox.Show(ex.Message,"\u52a8\u6001\u70b9\u8d5e");}
            finally{button.IsEnabled=true;}
        }
        private void OpenDiscussion(DynamicItem item,string action)
        {
            bool comment=action=="Comment";
            var shell=new DockPanel {Margin=new Thickness(20)};
            shell.SetResourceReference(TextBlock.ForegroundProperty,"MacTextPrimaryBrush");
            var dialog=new Window {Title=(comment?"\u8bc4\u8bba":"\u8f6c\u53d1\u52a8\u6001")+" \u00b7 "+item.Author,Owner=Window.GetWindow(this),
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=540,Height=comment?610:380,MinWidth=360,MinHeight=300,Content=shell};
            dialog.SetResourceReference(Window.BackgroundProperty,"MacDockBrush");
            var bottom=new StackPanel();
            DockPanel.SetDock(bottom,Dock.Bottom);shell.Children.Add(bottom);
            var hint=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
            var draft=new TextBox {TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,MinHeight=60,MaxHeight=120,MaxLength=comment?1000:233,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            var bar=new DockPanel {Margin=new Thickness(0,8,0,0)};
            bottom.Children.Add(hint);bottom.Children.Add(draft);bottom.Children.Add(bar);
            Button Tool(string name,bool primary=false)
            {
                var b=new Button {Content=name,Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,4,0,4)};
                b.SetResourceReference(StyleProperty,primary?"MacAccentButtonStyle":"MacQuietButtonStyle");
                return b;
            }
            var send=Tool(comment?"\u53d1\u5e03\u8bc4\u8bba":"\u8f6c\u53d1",true);
            DockPanel.SetDock(send,Dock.Right);bar.Children.Add(send);
            var emotes=Tool("\u8868\u60c5");emotes.HorizontalAlignment=HorizontalAlignment.Left;
            if(comment){bar.Children.Add(emotes);emotes.Click+=(_,__)=>OpenEmotes(emotes,draft);}
            var list=new StackPanel();
            shell.Children.Add(new ScrollViewer {Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            TextBlock Line(string text)=>new TextBlock {Text=text,TextWrapping=TextWrapping.Wrap,LineHeight=22,Margin=new Thickness(0,5,0,8)};
            list.Children.Add(Line(item.Text));
            var more=Tool("\u52a0\u8f7d\u8bc4\u8bba");
            int page=1;
            async Task LoadPage()
            {
                if(item.ReplyType<=0 || !long.TryParse(item.Oid,out long oid) || oid<=0)
                {hint.Text="\u8be5\u52a8\u6001\u6ca1\u6709\u5f00\u653e\u8bc4\u8bba";send.IsEnabled=more.IsEnabled=false;return;}
                more.IsEnabled=false;
                try
                {
                    var data=await SocialRequest($"v2/reply?type={item.ReplyType}&oid={oid}&pn={page}&ps=20&sort=2");
                    var rows=data["replies"] as JArray??new JArray();
                    list.Children.Remove(more);
                    foreach(var row in rows)
                    {
                        var name=Line((string?)row.SelectToken("member.uname")??"\u7528\u6237");
                        name.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
                        list.Children.Add(name);
                        var message=Line("");
                        var icons=row.SelectToken("content.emote") as JObject;
                        foreach(var part in System.Text.RegularExpressions.Regex.Split((string?)row.SelectToken("content.message")??"", @"(\[[^\]\r\n]{1,64}\])"))
                        {
                            var icon=icons?[part] as JObject;
                            var uri=LiveEmoticon.LiveImage((string?)icon?["url"]);
                            if(uri==null) kirakira.WPF.Services.EmojiText.Append(message,part);
                            else
                            {
                                int size=(int?)icon?.SelectToken("meta.size")==2?40:22;
                                message.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new Image {Width=size,Height=size,ToolTip=part,Source=new System.Windows.Media.Imaging.BitmapImage(uri)}));
                            }
                        }
                        list.Children.Add(message);
                    }
                    if(page==1 && rows.Count==0)list.Children.Add(Line("\u6682\u65e0\u8bc4\u8bba"));
                    if(rows.Count>0 && page*20<((int?)data.SelectToken("page.count")??0)){more.Content="\u52a0\u8f7d\u66f4\u591a\u8bc4\u8bba";list.Children.Add(more);}
                    page++;
                }
                catch(Exception ex){more.Content="\u91cd\u8bd5 \u00b7 "+ex.Message;}
                finally{more.IsEnabled=true;}
            }
            if(comment){list.Children.Add(more);more.Click+=async (_,__)=>await LoadPage();dialog.Loaded+=async (_,__)=>await LoadPage();}
            else hint.Text="\u53ef\u4ee5\u9644\u4e0a\u8f6c\u53d1\u8bed\uff0c\u7559\u7a7a\u5c06\u76f4\u63a5\u8f6c\u53d1";
            send.Click+=async (_,__)=>{
                string text=draft.Text.Trim();
                if(comment && text.Length==0){hint.Text="\u8bf7\u5148\u8f93\u5165\u8bc4\u8bba";return;}
                send.IsEnabled=false;
                try
                {
                    if(comment) await SocialRequest("v2/reply/add",new(){["oid"]=item.Oid,["type"]=item.ReplyType.ToString(),["message"]=text,["plat"]="1"});
                    else await SocialRequest("dynamic/feed/create/dyn",body:new JObject {
                        ["dyn_req"]=new JObject {["scene"]=4,["content"]=new JObject {["contents"]=new JArray(new JObject {["type"]=1,["raw_text"]=text.Length>0?text:"\u8f6c\u53d1\u52a8\u6001",["biz_id"]=""})},
                            ["meta"]=new JObject {["app_meta"]=new JObject {["from"]="create.dynamic.web",["mobi_app"]="web"}}},
                        ["web_repost_src"]=new JObject {["dyn_id_str"]=item.DynamicId}});
                    item.Changed(action);
                    if(dialog.IsVisible)dialog.Close();
                }
                catch(Exception ex){hint.Text=ex.Message;send.IsEnabled=true;}
            };
            dialog.ShowDialog();
        }
    }
}
