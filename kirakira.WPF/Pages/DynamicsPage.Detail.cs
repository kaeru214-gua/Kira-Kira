using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using kirakira.WPF.Services;
using Newtonsoft.Json.Linq;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class DynamicsPage
    {
        internal static bool BackFromPost(Border host)
        {
            if (host.Child is not PostView detail) return false;
            detail.Back();
            return true;
        }

        internal static void ShowPost(Border host, DynamicItem item, string? photo = null, bool focusComment = false)
        {
            host.Visibility = Visibility.Visible;
            var view = new PostView(host, item);
            host.Child = view;
            if (photo != null) view.ShowPhoto(photo, true);
            else view.Open(focusComment);
        }

        private void PictureClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Image image) return;
            var parent = ItemsControl.ContainerFromElement(FeedList, image) as FrameworkElement;
            if (parent?.DataContext is not DynamicItem item || item.Kind == "video") return;
            var url = image.DataContext is FeedPicture picture ? picture.Url : item.ImageUrl;
            if (string.IsNullOrEmpty(url)) return;
            e.Handled = true;
            ShowPost(PostDetail, item, url);
        }

        public sealed class FeedPicture
        {
            public string Url {get;}
            public ImageSource Image {get;}
            public FeedPicture(string url, ImageSource image) {Url=url;Image=image;}
        }

        private sealed class PostView : Grid
        {
            readonly Border host;
            readonly DynamicItem item;
            readonly Grid content = new Grid();
            readonly StackPanel replies = new StackPanel();
            readonly TextBox draft = new TextBox {TextWrapping=TextWrapping.Wrap, MaxLength=1000, MinHeight=34, MaxHeight=80, VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            readonly TextBlock hint = Text("",12);
            readonly ScrollViewer comments = Scroll();
            readonly Button hot = Tool("最热"), recent = Tool("最新");
            readonly CancellationTokenSource lifetime = new CancellationTokenSource();
            int generation;
            bool direct;
            Grid? viewer;

            static TextBlock Text(string s, double size=14) => new TextBlock {Text=s,FontSize=size,TextWrapping=TextWrapping.Wrap,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(2,4,2,4)};
            static Button Tool(string name,bool primary=false)
            {
                var b=new Button {Content=name,Margin=new Thickness(3,2,3,2),Padding=new Thickness(10,6,10,6),MinWidth=0};
                b.SetResourceReference(StyleProperty,primary?"MacAccentButtonStyle":"MacQuietButtonStyle");
                return b;
            }
            static ScrollViewer Scroll()=>new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            static Border Card(UIElement child)
            {
                var b=new Border {Padding=new Thickness(18,12,14,12),CornerRadius=new CornerRadius(14),Child=child,Margin=new Thickness(7)};
                b.SetResourceReference(BackgroundProperty,"MacCardBrush");
                return b;
            }
            static void At(DockPanel bar,UIElement el,Dock side)
            {
                DockPanel.SetDock(el,side);bar.Children.Add(el);
            }
            public PostView(Border host,DynamicItem item)
            {
                this.host=host;this.item=item;
                gallery=new[]{item.ImageUrl}.Concat(item.ExtraUrls).Where(u=>!string.IsNullOrWhiteSpace(u)).Distinct().ToArray();
                SetResourceReference(TextElement.ForegroundProperty,"MacTextPrimaryBrush");
                Margin=new Thickness(12);
                Children.Add(content);
                content.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.5,GridUnitType.Star)});
                content.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                Focusable=true;
                PreviewKeyDown+=(_,e)=>{
                    if(e.Key==Key.Escape){e.Handled=true;Back();}
                    else if(viewer!=null && (e.Key==Key.Left || e.Key==Key.Right)){
                        e.Handled=true;MovePhoto(e.Key==Key.Left?-1:1);
                    }
                };
                Unloaded+=(_,__)=>{if(host.Child==this){ClosePhoto();Back();}};
            }
            public void Back()
            {
                if(viewer!=null)
                {
                    ClosePhoto();
                    if(!direct){content.Visibility=Visibility.Visible;Focus();return;}
                }
                lifetime.Cancel();
                generation++;
                host.Child=null;
                host.Visibility=Visibility.Collapsed;
            }

            public void Open(bool focus)
            {
                var panel=new DockPanel();
                var line=new DockPanel();
                var back=Tool("‹  返回");back.Click+=(_,__)=>Back();
                At(line,back,Dock.Left);
                if(item.HasAvatar)
                    At(line,new Border{Background=item.AvatarBrush,Width=34,Height=34,CornerRadius=new CornerRadius(17),Margin=new Thickness(9,0,8,0)},Dock.Left);
                var name=Text(item.Author+"    "+item.Time,15);name.FontWeight=FontWeights.SemiBold;
                line.Children.Add(name); At(panel,line,Dock.Top);
                var article=new StackPanel{Margin=new Thickness(0,0,16,0)};
                var body=Text("",16);body.LineHeight=27;body.Margin=new Thickness(6,16,12,15);body.DataContext=item;
                PopulateText(body,new RoutedEventArgs());article.Children.Add(body);
                foreach(var url in gallery)
                {
                    var pic=new Image {Stretch=Stretch.Uniform,MaxHeight=530,Margin=new Thickness(2,4,8,8),Cursor=Cursors.Hand,ToolTip="查看原图"};
                    RenderOptions.SetBitmapScalingMode(pic,BitmapScalingMode.HighQuality);
                    pic.MouseLeftButtonUp+=(_,e)=>{e.Handled=true;ShowPhoto(url,false);};
                    article.Children.Add(pic);
                    var link=Tool("查看原图");link.HorizontalAlignment=HorizontalAlignment.Right;
                    link.SetResourceReference(ForegroundProperty,"MacAccentTextBrush");
                    link.Click+=(_,__)=>ShowPhoto(url,false);article.Children.Add(link);
                    _=Preview(pic,url);
                }
                var scroll=Scroll();scroll.Content=article;panel.Children.Add(scroll);
                content.Children.Add(Card(panel));
                var right=new DockPanel();
                var title=new DockPanel();At(title,recent,Dock.Right);At(title,hot,Dock.Right);
                var count=Text("",16);count.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("CommentLabel"){Source=item});
                count.FontWeight=FontWeights.SemiBold;title.Children.Add(count);At(right,title,Dock.Top);
                hot.Click+=(_,__)=>Load(2);recent.Click+=(_,__)=>Load(0);
                var submit=Tool("发送",true);var emoji=Tool("表情");emoji.Click+=(_,__)=>OpenEmotes(emoji,draft);
                var bottom=new DockPanel {Margin=new Thickness(0,8,0,0)};
                At(bottom,submit,Dock.Right);At(bottom,emoji,Dock.Left);bottom.Children.Add(draft);
                At(right,bottom,Dock.Bottom);At(right,hint,Dock.Bottom);
                replies.Margin=new Thickness(0,0,14,0);
                comments.Content=replies;right.Children.Add(comments);
                var card=Card(right);Grid.SetColumn(card,1);content.Children.Add(card);
                Loaded+=(_,__)=>{if(focus)draft.Focus();else Focus();};
                if(item.ReplyType<=0 || !long.TryParse(item.Oid,out long oid) || oid<=0)
                {
                    hint.Text="该动态暂未开放评论";bottom.IsEnabled=hot.IsEnabled=recent.IsEnabled=false;return;
                }
                submit.Click+=async (_,__)=>{
                    var text=draft.Text.Trim();
                    if(text.Length==0){hint.Text="请输入评论";return;}
                    submit.IsEnabled=false;
                    try{
                        await SocialRequest("v2/reply/add",new(){["oid"]=item.Oid,["type"]=item.ReplyType.ToString(),["message"]=text,["plat"]="1"});
                        item.Changed("Comment");
                        if(lifetime.IsCancellationRequested)return;
                        draft.Clear();hint.Text="已发送";Load(0);
                    }catch(Exception ex){hint.Text=ex.Message;}
                    finally{submit.IsEnabled=true;}
                };
                Load(2);
            }
            async Task Preview(Image image,string url)
            {
                var source=await LoadImageAsync(url);
                if(!lifetime.IsCancellationRequested)image.Source=source;
            }
            void Load(int sort)
            {
                hot.IsEnabled=sort!=2;recent.IsEnabled=sort!=0;
                replies.Children.Clear();comments.ScrollToTop();
                AddPage(replies,++generation,sort,0);
            }
            void AddPage(StackPanel list,int epoch,int sort,long root)
            {
                var more=Tool("加载更多");list.Children.Add(more);
                int page=1, size=root==0?20:10;
                var seen=new HashSet<long>();
                async Task Next()
                {
                    if(epoch!=generation||!more.IsEnabled)return;
                    more.IsEnabled=false;more.Content="加载中…";
                    try
                    {
                        var action=root==0?"v2/reply?sort="+sort:"v2/reply/reply?root="+root;
                        var obj=await SocialRequest($"{action}&type={item.ReplyType}&oid={item.Oid}&pn={page}&ps={size}");
                        if(epoch!=generation)return;
                        var batch=obj["replies"] as JArray??new JArray();
                        int added=0;
                        foreach(var row in batch)
                        {
                            long id=(long?)row["rpid"]??0;
                            if(id<=0||seen.Contains(id))continue;
                            var entry=Comment(row,id,epoch,root==0);
                            list.Children.Insert(list.Children.Count-1,entry);seen.Add(id);added++;
                        }
                        var total=(int?)obj.SelectToken("page.count");
                        if(added==0 || (total.HasValue?page*size>=total.Value:batch.Count<size))
                        {
                            list.Children.Remove(more);
                            if(seen.Count==0)list.Children.Add(Text(root==0?"暂无评论":"暂无回复"));
                        }
                        else{more.Content=root==0?"加载更多评论":"加载更多回复";page++;}
                    }
                    catch(Exception){more.Content="加载失败，点此重试";}
                    finally{more.IsEnabled=true;}
                }
                more.Click+=async (_,__)=>await Next();
                _=Next();
            }
            StackPanel Comment(JToken row,long id,int epoch,bool top)
            {
                var box=new StackPanel{Margin=new Thickness(4,10,8,9)};
                var name=Text((string?)row.SelectToken("member.uname")??"用户",13);
                name.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
                var head=new DockPanel();
                var avatar=LiveEmoticon.LiveImage((string?)row.SelectToken("member.avatar"));
                if(avatar!=null)
                {
                    var source=new BitmapImage();
                    source.BeginInit();source.DecodePixelWidth=64;source.UriSource=avatar;source.EndInit();
                    var size=top?30:24;
                    At(head,new Border {Width=size,Height=size,CornerRadius=new CornerRadius(size/2d),Margin=new Thickness(0,0,6,0),
                        Background=new ImageBrush(source){Stretch=Stretch.UniformToFill}},Dock.Left);
                }
                name.FontWeight=FontWeights.SemiBold;head.Children.Add(name);
                box.Children.Add(head);
                var msg=Text("");msg.LineHeight=23;
                var icons=row.SelectToken("content.emote") as JObject;
                foreach(var part in System.Text.RegularExpressions.Regex.Split((string?)row.SelectToken("content.message")??"", @"(\[[^\]\r\n]{1,90}\])"))
                {
                    var icon=icons?[part] as JObject;
                    var uri=LiveEmoticon.LiveImage((string?)icon?["url"]);
                    if(uri==null) EmojiText.Append(msg,part);
                    else{
                        int size=(int?)icon?.SelectToken("meta.size")==2?38:22;
                        msg.Inlines.Add(new InlineUIContainer(new Image{Width=size,Height=size,ToolTip=part,Source=new BitmapImage(uri)}){BaselineAlignment=BaselineAlignment.Center});
                    }
                }
                box.Children.Add(msg);
                var stamp=(long?)row["ctime"]??0;
                var time=stamp>0&&stamp<253402300799?DateTimeOffset.FromUnixTimeSeconds(stamp).LocalDateTime.ToString("MM-dd HH:mm"):"";
                var bar=new DockPanel();
                var stats=Text(time+"    "+row["like"]+" 赞",12);
                stats.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
                bar.Children.Add(stats);box.Children.Add(bar);
                int n=(int?)row["rcount"]??0;
                if(top && n>0)
                {
                    var expand=Tool($"展开 {n} 条回复");expand.SetResourceReference(ForegroundProperty,"MacAccentTextBrush");bar.Children.Add(expand);
                    var sub=new StackPanel {Margin=new Thickness(16,4,0,0),Visibility=Visibility.Collapsed};
                    sub.SetResourceReference(BackgroundProperty,"MacDockBrush");box.Children.Add(sub);
                    expand.Click+=(_,__)=>{
                        bool show=sub.Visibility!=Visibility.Visible;
                        sub.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                        expand.Content=show?"收起回复":$"展开 {n} 条回复";
                        if(show&&sub.Children.Count==0)AddPage(sub,epoch,0,id);
                    };
                }
                return box;
            }

            private static async Task<byte[]> FetchOriginal(Uri uri,CancellationToken token)
            {
                using var req=new HttpRequestMessage(HttpMethod.Get,uri);
                req.Headers.Referrer=new Uri("https://www.bilibili.com/");
                using var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);
                res.EnsureSuccessStatusCode();
                const int limit=64*1024*1024;
                if(res.Content.Headers.ContentLength>limit)throw new InvalidDataException();
                using var input=await res.Content.ReadAsStreamAsync();
                using var buffer=new MemoryStream();
                var chunk=new byte[65536];
                while(true)
                {
                    int n=await input.ReadAsync(chunk,0,chunk.Length,token);
                    if(n==0)break;
                    if(buffer.Length+n>limit)throw new InvalidDataException();
                    buffer.Write(chunk,0,n);
                }
                token.ThrowIfCancellationRequested();
                return buffer.ToArray();
            }

            readonly string[] gallery;
            int selected;
            bool saving;
            CancellationTokenSource? photoRequest;
            void ClosePhoto()
            {
                photoRequest?.Cancel();
                photoRequest?.Dispose();
                photoRequest=null;
                if(viewer!=null)Children.Remove(viewer);
                viewer=null;
            }

            void MovePhoto(int delta)
            {
                if(saving || viewer==null || selected+delta<0 || selected+delta>=gallery.Length)return;
                var next=gallery[selected+delta];
                ClosePhoto();
                ShowPhoto(next,direct);
            }

            public async void ShowPhoto(string url,bool fromList)
            {
                if(viewer!=null)return;
                direct=fromList;
                selected=Array.IndexOf(gallery,url);
                photoRequest=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                var token=photoRequest.Token;
                content.Visibility=Visibility.Hidden;
                var layer=new Grid{Background=new SolidColorBrush(Color.FromRgb(20,21,26))};
                viewer=layer;Children.Add(layer);
                layer.RowDefinitions.Add(new RowDefinition());
                layer.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                var image=new Image{Stretch=Stretch.Uniform,Cursor=Cursors.Hand};
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                var viewport=new ScrollViewer{Content=image,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
                layer.Children.Add(viewport);
                var tools=new DockPanel{Margin=new Thickness(8)};
                tools.SetResourceReference(BackgroundProperty,"MacContentBrush");
                SetRow(tools,1);layer.Children.Add(tools);
                var close=Tool("‹  返回");close.Click+=(_,__)=>Back();At(tools,close,Dock.Left);
                var previous=Tool("上一张");var next=Tool("下一张");var all=Tool("保存全部");
                bool multiple=gallery.Length>1 && selected>=0;
                if(multiple)
                {
                    previous.IsEnabled=selected>0;next.IsEnabled=selected<gallery.Length-1;
                    previous.Click+=(_,__)=>MovePhoto(-1);next.Click+=(_,__)=>MovePhoto(1);
                    At(tools,previous,Dock.Left);At(tools,Text($"{selected+1} / {gallery.Length}",12),Dock.Left);At(tools,next,Dock.Left);
                    At(tools,all,Dock.Right);
                }
                var save=Tool("保存",true);var change=Tool("更改目录");var zoom=Tool("实际大小");
                save.IsEnabled=zoom.IsEnabled=change.IsEnabled=false;
                At(tools,save,Dock.Right);At(tools,change,Dock.Right);At(tools,zoom,Dock.Right);
                var status=Text("正在加载原图…",13);status.TextWrapping=TextWrapping.NoWrap;status.TextTrimming=TextTrimming.CharacterEllipsis;tools.Children.Add(status);
                close.Focus();
                byte[]? loaded=null;
                all.Click+=async (_,__)=>{
                    if(saving)return;
                    saving=true;
                    save.IsEnabled=change.IsEnabled=all.IsEnabled=next.IsEnabled=previous.IsEnabled=false;
                    int ok=0;
                    try
                    {
                        var folder=ChooseFolder(false);
                        if(folder==null)return;
                        for(int i=0;i<gallery.Length;i++)
                        {
                            token.ThrowIfCancellationRequested();
                            status.Text=$"正在保存 {i+1} / {gallery.Length}";
                            try{
                                var source=LiveEmoticon.LiveImage(gallery[i])??throw new InvalidDataException();
                                var data=i==selected && loaded!=null ? loaded : await FetchOriginal(source,token);
                                await Task.Run(()=>{
                                    using var input=new MemoryStream(data,false);
                                    var f=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
                                    if((long)f.PixelWidth*f.PixelHeight>80000000L)throw new InvalidDataException();
                                    token.ThrowIfCancellationRequested();
                                    WriteImage(folder,source,data);
                                },token);
                                ok++;
                            }catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
                            catch(Exception ex){Serilog.Log.Warning(ex,"保存动态图片失败 {Index}",i+1);}
                        }
                        status.Text=$"已保存 {ok} / {gallery.Length} 张";
                        status.ToolTip=folder;
                        if(ok>0 && !RememberFolder(folder)) status.Text+=" · 未记住目录";
                    }catch(OperationCanceledException){}
                    catch(Exception){status.Text="无法保存，请检查目录权限";}
                    finally{
                        saving=false;
                        save.IsEnabled=change.IsEnabled=loaded!=null;
                        all.IsEnabled=true;
                        previous.IsEnabled=selected>0;next.IsEnabled=selected<gallery.Length-1;
                    }
                };
                try
                {
                    var uri=LiveEmoticon.LiveImage(url)??throw new InvalidDataException();
                    var bytes=await FetchOriginal(uri,token);
                    if(viewer!=layer)return;
                    var bitmap=await Task.Run(()=>{
                        using var ms=new MemoryStream(bytes,false);
                        var check=BitmapDecoder.Create(ms,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
                        if((long)check.PixelWidth*check.PixelHeight>80000000L)throw new InvalidDataException();
                        using var src=new MemoryStream(bytes,false);
                        var bmp=new BitmapImage();
                        bmp.BeginInit();bmp.StreamSource=src;bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.EndInit();bmp.Freeze();
                        return bmp;
                    });
                    if(viewer!=layer)return;
                    loaded=bytes;image.Source=bitmap;if(!saving)status.Text=$"原图   {bitmap.PixelWidth} × {bitmap.PixelHeight}";
                    bool large=false;
                    zoom.Click+=(_,__)=>{
                        large=!large;zoom.Content=large?"适应窗口":"实际大小";
                        var scale=VisualTreeHelper.GetDpi(image);
                        image.Width=large?bitmap.PixelWidth/scale.DpiScaleX:double.NaN;
                        image.Height=large?bitmap.PixelHeight/scale.DpiScaleY:double.NaN;
                        viewport.HorizontalScrollBarVisibility=viewport.VerticalScrollBarVisibility=large?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
                    };
                    image.MouseLeftButtonUp+=(_,__)=>zoom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    zoom.IsEnabled=true;save.IsEnabled=change.IsEnabled=!saving;
                    async void Save(object sender,RoutedEventArgs e)
                    {
                        if(saving)return;
                        saving=true;all.IsEnabled=save.IsEnabled=change.IsEnabled=false;
                        try{
                            var path=await SaveImage(bytes,uri,sender==change);
                            if(path!=null){status.Text="已保存到 "+path;status.ToolTip=path;}
                        }catch(Exception){status.Text="保存失败，请更改目录后重试";}
                        finally{saving=false;all.IsEnabled=save.IsEnabled=change.IsEnabled=true;}
                    }
                    save.Click+=Save;change.Content="另选目录并保存";change.Click+=Save;
                }
                catch(Exception)
                {
                    if(viewer!=layer)return;
                    status.Text="无法加载原图，可能是网络异常、图片过大或格式不受支持";
                    zoom.Content="重试";zoom.IsEnabled=true;
                    zoom.Click+=(_,__)=>{if(!saving){ClosePhoto();ShowPhoto(url,fromList);}};
                }
            }
            static readonly string preference=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName,"image-folder.txt");
            static async Task<string?> SaveImage(byte[] bytes,Uri uri,bool change)
            {
                var folder=ChooseFolder(change);
                if(folder==null)return null;
                var file=await Task.Run(()=>WriteImage(folder,uri,bytes));
                return RememberFolder(folder)?file:file+"（未能记住目录）";
            }
            static string? ChooseFolder(bool change)
            {
                string folder="";
                try{if(File.Exists(preference))folder=File.ReadAllText(preference).Trim();}catch(Exception ex) when (ex is IOException || ex is UnauthorizedAccessException){}
                if(change||!Directory.Exists(folder))
                {
                    using var picker=new System.Windows.Forms.FolderBrowserDialog{Description="选择原图保存文件夹，下次将直接保存到这里",SelectedPath=Directory.Exists(folder)?folder:""};
                    if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return null;
                    folder=picker.SelectedPath;
                }
                return folder;
            }
            static bool RememberFolder(string folder)
            {
                try{
                    Directory.CreateDirectory(Path.GetDirectoryName(preference)!);
                    File.WriteAllText(preference,folder);
                }catch(Exception){return false;}
                return true;
            }
            internal static string WriteImage(string folder,Uri uri,byte[] bytes)
            {
                var ext=Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
                if(!new[]{".jpg",".jpeg",".png",".webp",".bmp",".gif"}.Contains(ext))
                    ext=bytes[0]==137?".png":bytes[0]==71?".gif":bytes[0]==82?".webp":".jpg";
                var name="动态_"+System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(uri.AbsolutePath),@"[^\w-]","_");
                if(name.Length>85)name=name.Substring(0,85);
                var tmp=Path.Combine(folder,"."+Guid.NewGuid().ToString("N")+".tmp");
                try{
                    File.WriteAllBytes(tmp,bytes);
                    for(int i=0;i<10000;i++){
                        var target=Path.Combine(folder,name+(i==0?"":$" ({i})")+ext);
                        try{File.Move(tmp,target);return target;}
                        catch(IOException) when(File.Exists(target)){}
                    }
                    throw new IOException();
                }finally{if(File.Exists(tmp))File.Delete(tmp);}
            }
        }
    }
}
