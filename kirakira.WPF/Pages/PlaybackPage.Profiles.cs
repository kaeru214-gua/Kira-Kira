#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        float[] sample=Array.Empty<float>();
        CancellationTokenSource? sampleJob;
        void ReloadProfiles(string? name=null){
            try{
                var profiles=SpeakerLibrary.Read();
                ProfileList.ItemsSource=profiles;
                ProfileList.SelectedItem=profiles.FirstOrDefault(x=>x.Name==name);
                if(ProfileList.SelectedItem==null)ResetProfile();
            }catch(Exception){ProfileHint.Text="本机资料无法读取，请检查当前 Windows 账号。";}
        }
        void ResetProfile(){
            ProfileTitle.Text=ProfileRoom.Text=ProfileTags.Text=ProfileWords.Text="";ProfileCover.IsChecked=false;
            ProfileName.Text="";ProfileRgb.Text="#FFFFFF";ProfileEffect.SelectedIndex=0;
            sample=Array.Empty<float>();ProfileHint.Text="应用到本组不会写入资料库。";
        }
        void NewProfile(object sender,RoutedEventArgs e){
            ProfileList.SelectedIndex=-1;ResetProfile();ProfileName.Focus();
        }
        void PickProfile(object sender,SelectionChangedEventArgs e){
            if(ProfileList.SelectedItem is not SpeakerProfile profile)return;
            ProfileRoom.Text=profile.Room;ProfileTitle.Text=profile.Title;ProfileTags.Text=profile.Tags;ProfileWords.Text=profile.Words;
            ProfileCover.IsChecked=profile.Template!=null;
            ProfileName.Text=profile.Name;ProfileRgb.Text="#"+profile.Rgb;
            ProfileEffect.SelectedIndex=profile.Effect;sample=profile.Voice;
            ProfileHint.Text=sample.Length>0?"已存声纹，可用新样本替换。":"仅保存配色与样式。";
        }
        SpeakerProfile FormProfile(){
            var row=new SpeakerProfile{Name=ProfileName.Text.Trim(),Rgb=ProfileRgb.Text.Trim().TrimStart('#').ToUpperInvariant(),
                Room=ProfileRoom.Text.Trim(),Title=ProfileTitle.Text.Trim(),Tags=ProfileTags.Text.Trim(),Words=ProfileWords.Text.Trim(),
                Effect=ProfileEffect.SelectedIndex,Voice=sample};
            row.Validate();return row;
        }
        async void ImportSample(object sender,RoutedEventArgs e){
            if(sampleJob!=null){sampleJob.Cancel();return;}
            if(editSession==null)return;
            var picker=new Microsoft.Win32.OpenFileDialog{
                Title="选择已获授权的单人语音 · 读取开头最多 32 秒",
                Filter="视频或音频|*.mp4;*.mkv;*.flv;*.mov;*.wav;*.flac;*.m4a;*.mp3;*.aac;*.opus;*.webm|所有文件|*.*"};
            if(picker.ShowDialog(Window.GetWindow(this))!=true||editSession==null)return;
            string path=picker.FileName;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            sampleJob=job;MatchSample.IsEnabled=false;SampleButton.Content="取消分析";ProfileForm.IsEnabled=ProfileActions.IsEnabled=false;
            ProfileHint.Text="正在本机提取声纹…";
            try{
                var vector=await Task.Run(()=>SpeakerLibrary.Sample(path,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();sample=vector;
                ProfileHint.Text="样本已就绪，点「保存资料」后下次识别生效。";
            }catch(Exception ex){ProfileHint.Text=job.IsCancellationRequested?"已取消，原资料未变。":ex.Message;}
            finally{
                sampleJob=null;MatchSample.IsEnabled=true;SampleButton.Content="导入声音样本";ProfileForm.IsEnabled=ProfileActions.IsEnabled=true;
            }
        }
        void SaveProfile(object sender,RoutedEventArgs e){
            try{
                var profile=FormProfile();
                if(ProfileCover.IsChecked==true)profile.Template=CoverPlan.Load(CoverScope.Recording);
                SpeakerLibrary.Edit((ProfileList.SelectedItem as SpeakerProfile)?.Name,profile);
                ReloadProfiles(profile.Name);
                ProfileHint.Text="已保存到本机。可点「应用到本组」更新当前字幕。";
            }catch(Exception ex){ProfileHint.Text=ex.Message;}
        }
        void RemoveProfile(object sender,RoutedEventArgs e){
            if(ProfileList.SelectedItem is not SpeakerProfile row){ProfileHint.Text="请先选择资料。";return;}
            if(MessageBox.Show(Window.GetWindow(this),"从本机删除「"+row.Name+"」的资料和声纹？已生成的字幕不会改变。",
                "删除资料",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try{SpeakerLibrary.Edit(row.Name,null);ReloadProfiles();ProfileHint.Text="资料已删除。";}
            catch(Exception ex){ProfileHint.Text=ex.Message;}
        }
        async void ReviewSpeakers(object sender,RoutedEventArgs e){
            if(sampleJob!=null){sampleJob.Cancel();return;}
            if(editSession==null||exporting||projectBusy||!CommitOpenCue())return;
            if(!editingLocal||source.Dvr||cueLayer?.Book==null||songEdit!=null){
                ProfileHint.Text="先打开本地视频，选择一条对话字幕轨。";return;
            }
            var layer=cueLayer;
            var original=layer.Book;
            var book=original.Copy();
            var unnamed=book.Lines.Where(c=>c.Speaker.Length==0).ToArray();
            if(unnamed.Length==0){ProfileHint.Text="当前字幕都有署名。";return;}
            string file=source.Path;
            double start=layer.Start;
            var rev=revision;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            sampleJob=job;SampleButton.IsEnabled=false;MatchSample.Content="取消复查";
            bool Current()=>!job.IsCancellationRequested&&!exporting&&!projectBusy&&revision==rev&&cueLayer==layer&&layer.Book==original&&layer.Start==start&&!cueDirty;
            try{
                ProfileHint.Text="正在本机比对未署名的对白…";
                var report=await Task.Run(()=>SpeakerLibrary.Identify(file,start,unnamed,false,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();
                if(!Current()){ProfileHint.Text="字幕或视频已变化，请重新复查。";return;}
                var names=unnamed.Where(c=>c.Speaker.Length>0).GroupBy(c=>c.Speaker).Select(g=>g.Key+"  "+g.Count()+" 句").ToArray();
                if(names.Length==0){ProfileHint.Text=report.Length>0?report:"请先保存已获授权的声音样本。";return;}
                if(EditorDialog("核对相似声音",new TextBlock{Text="仅补充未署名的对白，请试听核对。\n"+string.Join("\n",names),TextWrapping=TextWrapping.Wrap},"应用署名")&&Current()){
                    ReplaceBook(book,cueIndex);ProfileHint.Text="已补充署名，请试听核对。可撤销。";
                }else ProfileHint.Text="已保留原字幕。";
            }catch(Exception ex){ProfileHint.Text=job.IsCancellationRequested?"已取消，原字幕保留。":ex.Message;}
            finally{sampleJob=null;SampleButton.IsEnabled=true;MatchSample.Content="复查未署名的对白";}
        }
        void ApplyGroup(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||cueLayer?.Book==null||cueIndex<0||cueIndex>=cueLayer.Book.Lines.Length){
                ProfileHint.Text="请先在字幕列表选中一句。";return;
            }
            try{
                var profile=FormProfile();
                var book=cueLayer.Book.Copy();
                var selected=book.Lines[cueIndex];
                string was=selected.Speaker;
                var group=was.Length==0?new[]{selected}:book.Lines.Where(c=>c.Speaker==was).ToArray();
                foreach(var line in group)profile.Apply(line);
                ReplaceBook(book,cueIndex);
                ProfileHint.Text="已更新 "+group.Length+" 句 · "+profile.Name+"。可撤销。";
            }catch(Exception ex){ProfileHint.Text=ex.Message;}
        }
    }
}
