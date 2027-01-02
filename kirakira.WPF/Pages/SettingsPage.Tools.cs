using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using kirakira.Core;
using kirakira.WPF.Services;
using Newtonsoft.Json.Linq;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class SettingsPage
    {
        // Only display labels are indexed. Never search text box values, cookies or account information.
        private static IEnumerable<string> Labels(DependencyObject item)
        {
            if(item is TextBox || item is PasswordBox || item is ComboBox || item is ItemsControl) yield break;
            if(item is TextBlock label && label.Name.Length==0 && !System.Windows.Data.BindingOperations.IsDataBound(label,TextBlock.TextProperty)) yield return label.Text;
            if(item is HeaderedContentControl header && header.Header is string title) yield return title;
            if(item is ContentControl button && button.Content is string caption) yield return caption;
            foreach(var sub in LogicalTreeHelper.GetChildren(item).OfType<DependencyObject>())
                foreach(var value in Labels(sub)) yield return value;
        }

        private void FilterSettings(object? sender, RoutedEventArgs? e)
        {
            if(SettingCards==null || CategoryChoice==null || SettingsSearch==null || SettingEmpty==null)return;
            var query=SettingsSearch.Text.Trim().Replace("自动化","自动").Replace("视频保存","保留素材").Replace("存素材","保留素材");
            var selected=(CategoryChoice.SelectedItem as ComboBoxItem)?.Tag as string;
            var terms=query.Split(new[]{' ','　'},StringSplitOptions.RemoveEmptyEntries)
                .Select(t=>t=="上传"?"投稿":t=="转码"?"压制":t=="录播"?"录制":t).ToArray();
            int shown=0;
            CategoryChoice.IsEnabled=terms.Length==0;
            CategoryChoice.ToolTip=terms.Length==0?"按分类查看":"正在搜索所有分类，清空搜索后可选择分类";
            foreach(var card in SettingCards.Children.OfType<FrameworkElement>())
            {
                var group=card.Tag as string ?? "account";
                var recording=group=="recording"||group=="automation";
                var labels=terms.Length==0?Array.Empty<string>():Labels(card).ToArray();
                bool match=(!recording || RecordingModeSettings.AutoRecordEnabled)
                    && (terms.Length>0 || string.IsNullOrEmpty(selected) || selected==group)
                    && terms.All(t=>labels.Any(s=>s.IndexOf(t,StringComparison.OrdinalIgnoreCase)>=0||
                        t=="投稿"&&s.Contains("上传")||t=="录制"&&s.Contains("录播")||t=="压制"&&s.Contains("转码")));
                card.Visibility=match?Visibility.Visible:Visibility.Collapsed;
                if(match)shown++;
                if(match&&terms.Length>0&&card is GroupBox box&&box.Content==AdvancedRepair&&AdvancedRepair!=null)
                    AdvancedRepair.IsExpanded=true;
            }
            SettingEmpty.Visibility=shown==0?Visibility.Visible:Visibility.Collapsed;
            SettingEmpty.Text=RecordingModeSettings.AutoRecordEnabled?"没有匹配的设置，试试其他关键词或分类":"没有匹配的设置。录制选项在切换至录制模式后显示。";
            if(sender!=null) GeneralScroll.ScrollToTop();
        }

        private void ClearSettingsFilter(object sender,RoutedEventArgs e)
        {
            CategoryChoice.SelectedIndex=0;
            SettingsSearch.Clear();
        }

        private void RoomTransfer(object sender,RoutedEventArgs e)
        {
            var rec=GetRecorder();
            if(rec==null){RoomResult.Text="录播服务尚未就绪";return;}
            try
            {
                var action=(string)((Button)sender).Tag;
                if(action=="backup")
                {
                    if(rec.Rooms.Count==0){RoomResult.Text="列表为空，已保留以前的备份";return;}
                    RoomLists.Backup(rec);
                    RoomResult.Text=$"已备份 {rec.Rooms.Count} 个直播间";
                    return;
                }
                if(action=="export")
                {
                    var save=new Microsoft.Win32.SaveFileDialog{FileName=$"KiraKira-直播间-{DateTime.Now:yyyyMMdd-HHmmss}.json",Filter="直播间列表|*.json"};
                    if(save.ShowDialog(Window.GetWindow(this))!=true)return;
                    File.WriteAllText(save.FileName,RoomLists.Export(rec.Rooms.Select(r=>r.RoomConfig.RoomId)));
                    RoomResult.Text=$"已导出 {rec.Rooms.Count} 个直播间";
                    return;
                }
                string source;
                if(action=="restore") source=RoomLists.BackupPath;
                else
                {
                    var open=new Microsoft.Win32.OpenFileDialog{Filter="直播间列表|*.json"};
                    if(open.ShowDialog(Window.GetWindow(this))!=true)return;
                    source=open.FileName;
                }
                var ids=RoomLists.Read(source);
                var known=new HashSet<int>(rec.Rooms.SelectMany(r=>new[]{r.RoomConfig.RoomId,r.ShortId}));
                var pending=ids.Where(n=>!known.Contains(n)).ToList();
                if(pending.Count==0){RoomResult.Text="没有需要新增的直播间";return;}
                var mode=RecordingModeSettings.AutoRecordEnabled;
                string note=mode?"新房间会按录制模式自动监控。":"新房间仅用于观看。";
                if(MessageBox.Show(Window.GetWindow(this),$"将补入 {pending.Count} 个直播间，跳过 {ids.Count-pending.Count} 个已存在的房间。\n保留现有列表。{note}\n\n"+string.Join("、",pending.Take(8))+(pending.Count>8?" …":""),"确认导入",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                if(action!="restore")RoomLists.Backup(rec);
                int added=0;
                foreach(var id in pending)
                {
                    if(rec.Rooms.Any(r=>r.ShortId==id||r.RoomConfig.RoomId==id))continue;
                    try{rec.AddRoom(id,mode);added++;}
                    catch(Exception ex){Serilog.Log.Warning(ex,"添加房间 {RoomId} 失败",id);}
                }
                rec.SaveConfig();
                RoomResult.Text=$"已新增 {added} 个，跳过或失败 {ids.Count-added} 个。现有房间已保留。";
            }
            catch(Exception ex){RoomResult.Text="操作未完成 · "+ex.Message;}
        }
    }

    internal static class RoomLists
    {
        internal static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName,"Recovery");
        internal static string BackupPath=>Path.Combine(Folder,"rooms.json");
        internal static string Export(IEnumerable<int> ids)=>new JObject{
            ["format"]="KiraKira.rooms.v1", ["rooms"]=new JArray(ids.Where(id=>id>0).Distinct())
        }.ToString();
        internal static void Backup(IRecorder recorder)
        {
            if(recorder.Rooms.Count==0)return;
            Directory.CreateDirectory(Folder);
            string temp=BackupPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(temp,Export(recorder.Rooms.Select(r=>r.RoomConfig.RoomId)));
            if(File.Exists(BackupPath))File.Replace(temp,BackupPath,null);
            else File.Move(temp,BackupPath);
        }
        internal static List<int> Read(string path)
        {
            if(!File.Exists(path))throw new InvalidDataException("尚无直播间备份");
            if(new FileInfo(path).Length>1024*1024)throw new InvalidDataException("直播间列表超过 1 MB");
            var doc=JObject.Parse(File.ReadAllText(path));
            if((string?)doc["format"]!="KiraKira.rooms.v1" || doc["rooms"] is not JArray items || items.Count>10000)
                throw new InvalidDataException("请选择 KiraKira 导出的直播间列表");
            var ids=new HashSet<int>();
            foreach(var value in items)
            {
                if(value.Type!=JTokenType.Integer || !int.TryParse(value.ToString(),out var id) || id<=0)
                    throw new InvalidDataException("存在无效房间号，未执行导入");
                ids.Add(id);
            }
            return ids.ToList();
        }
    }
}
