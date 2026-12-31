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
            ProfileName.Text="";ProfileRgb.Text="#FFFFFF";ProfileEffect.SelectedIndex=0;
            sample=Array.Empty<float>();ProfileHint.Text="应用到本组不会写入资料库。";
        }
        void NewProfile(object sender,RoutedEventArgs e){
            ProfileList.SelectedIndex=-1;ResetProfile();ProfileName.Focus();
        }
        void PickProfile(object sender,SelectionChangedEventArgs e){
            if(ProfileList.SelectedItem is not SpeakerProfile profile)return;
            ProfileName.Text=profile.Name;ProfileRgb.Text="#"+profile.Rgb;
            ProfileEffect.SelectedIndex=profile.Effect;sample=profile.Voice;
            ProfileHint.Text=sample.Length>0?"已存声纹，可用新样本替换。":"仅保存配色与样式。";
        }
        SpeakerProfile FormProfile(){
            var row=new SpeakerProfile{Name=ProfileName.Text.Trim(),Rgb=ProfileRgb.Text.Trim().TrimStart('#').ToUpperInvariant(),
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
            sampleJob=job;SampleButton.Content="取消分析";ProfileForm.IsEnabled=ProfileActions.IsEnabled=false;
            ProfileHint.Text="正在本机提取声纹…";
            try{
                var vector=await Task.Run(()=>SpeakerLibrary.Sample(path,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();sample=vector;
                ProfileHint.Text="样本已就绪，点「保存资料」后下次识别生效。";
            }catch(Exception ex){ProfileHint.Text=job.IsCancellationRequested?"已取消，原资料未变。":ex.Message;}
            finally{
                sampleJob=null;SampleButton.Content="导入声音样本";ProfileForm.IsEnabled=ProfileActions.IsEnabled=true;
            }
        }
        void SaveProfile(object sender,RoutedEventArgs e){
            try{
                var profile=FormProfile();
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
