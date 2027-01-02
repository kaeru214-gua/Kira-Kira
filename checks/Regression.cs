using System.Linq;
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
class Regression
{
    static Assembly app;
    static object Call(string name,string method,params object[] args)
        =>app.GetType("kirakira.WPF.Services."+name,true).GetMethod(method,
            BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic).Invoke(null,args);
    static void Check(bool ok,string test){if(!ok)throw new Exception(test);Console.WriteLine("PASS "+test);}
    static int Main(string[] args)
    {
        try{
            var root=args[1];
            var bin=Path.GetDirectoryName(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
                var f=Path.Combine(bin,new AssemblyName(e.Name).Name+".dll");
                return File.Exists(f)?Assembly.LoadFrom(f):null;
            };
            app=Assembly.LoadFrom(args[0]);
            var cut=(double[])Call("SongCut","LyricBounds",60d,120d,750,4750);
            Check(cut.Length==2&&cut[0]==65.5&&cut[1]==110.5,"song relative timing and margins");
            var bounded=(double[])Call("SongCut","LyricBounds",60d,120d,15,5980);
            Check(bounded[0]==60&&bounded[1]==120&&((double[])Call("SongCut","LyricBounds",60d,120d,0,9000)).Length==0,"reject invalid cues and respect source range");
            Check((bool)Call("HighlightSelection","Intermission","对白 中场休息")&&!(bool)Call("HighlightSelection","Intermission","手动标记 马上回来"),"waiting filter protects manual marks");
            var dialogue=(double[])Call("HighlightSelection","MergeSpeech",new[]{9d,11d,0d,2d,2.5d,3d},10d,.5d);
            Check(dialogue.SequenceEqual(new[]{0d,3.5d,8.5d,10d}),"speaker margins merge and clamp");
            var zero=new DateTime(2026,6,1);
            Check((bool)Call("RecordingSegmentMerger","SameSession",zero,zero,3600d,zero.AddMinutes(62))&&
                !(bool)Call("RecordingSegmentMerger","SameSession",zero,zero,3600d,zero.AddMinutes(85)),"group reconnect by end time");
            var xml1=Path.Combine(root,"events.xml");
            File.WriteAllText(xml1,"<i><d p='0.125,1'>x</d><sc ts='0.25' price='30'>message</sc><gift ts='1'/><guard ts='2'/></i>");
            var xml2=Path.Combine(root,"joined.xml");
            Call("RecordingSegmentMerger","MergeChat",new[]{Path.Combine(root,"absent.xml"),xml1,xml1},new[]{0d,10d,20d},xml2);
            var chatText=File.ReadAllText(xml2);
            Check(new[]{"10.125,1","20.250","21.000","22.000"}.All(chatText.Contains),"missing chat segment, SC, gifts and guard timestamps");
            var combine=app.GetType("kirakira.WPF.Services.RecordingSegmentMerger",true);
            var unit=combine.GetNestedType("Segment",BindingFlags.NonPublic);
            bool MergeFixture(string file,string dest){
                var fixture=Array.CreateInstance(unit,2);
                for(int i=0;i<2;i++){
                    var seg=Activator.CreateInstance(unit,true);
                    unit.GetProperty("Path").SetValue(seg,file);
                    fixture.SetValue(seg,i);
                }
                return ((Task<bool>)Call("RecordingSegmentMerger","ConcatAsync",fixture,dest)).GetAwaiter().GetResult();
            }
            var flvFixture=Path.Combine(root,"test.flv");
            var badFlv=Path.Combine(root,"broken.flv");
            var joinedFlv=Path.Combine(root,"merged-test.flv");
            File.WriteAllBytes(badFlv,File.ReadAllBytes(flvFixture).Take((int)new FileInfo(flvFixture).Length-3).ToArray());
            Check(!MergeFixture(badFlv,joinedFlv)&&!File.Exists(joinedFlv)&&File.Exists(badFlv),"reject truncated FLV without deleting inputs");
            Check(MergeFixture(flvFixture,joinedFlv)&&File.Exists(joinedFlv),"checked FLV stream merge");
            Check(!(bool)Call("WorkCapacity","Fits",1024L*1024*1024,1L,true)&&(bool)Call("WorkCapacity","Fits",1024L*1024*1024,1L,false),"reserve capacity for recording");
            var months=Directory.CreateDirectory(Path.Combine(root,"months")).FullName;
            Directory.CreateDirectory(Path.Combine(months,"old"));
            Directory.CreateDirectory(Path.Combine(months,"2027","01","new"));
            Check(((System.Collections.IEnumerable)Call("TimelineClip","SessionFolders",months)).Cast<string>().Count()==2,"read flat and monthly archives");
            var current=(string[])Call("AnnouncementContent","ForUpgrade","2.0.16");
            var skipped=(string[])Call("AnnouncementContent","ForUpgrade","2.0.15");
            Check(Array.Exists(skipped,x=>x.StartsWith("2.0.16 回顾"))&&!Array.Exists(current,x=>x.StartsWith("2.0.16 回顾")),"upgrade notes");
            var latest=(string[])Call("AnnouncementContent","ForUpgrade","v2.0.17");
            Check(current.Any(x=>x.StartsWith("2.0.17 回顾"))&&!latest.Any(x=>x.Contains("回顾"))&&latest.Any(x=>x.Contains("画中画")),"cumulative update includes only missed versions");
            var board=app.GetType("kirakira.WPF.Services.TaskBoard",true);
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            object Job(string id)=>Activator.CreateInstance(board,flags,null,new object[]{"导出","test",id},null);
            Check((string)Call("TaskBoard","Estimate",25d,75d,10d)==" · 约 30 秒"&&(string)Call("TaskBoard","Estimate",0d,100d,15d)=="","ETA requires measurable progress");
            var receipts=app.GetType("kirakira.WPF.Services.UploadHistoryStore+Receipt",true);
            var clip=Activator.CreateInstance(receipts,true);
            receipts.GetField("BV",flags).SetValue(clip,"BV1234567890");
            receipts.GetField("Session",flags).SetValue(clip,"test.mp4.clip-note");
            bool NeedsReview()=>(bool)receipts.GetProperty("NeedsAttention",flags).GetValue(clip);
            Check(NeedsReview(),"clip without numeric id needs review");
            var approved="{\"code\":0,\"data\":{\"aid\":123,\"bvid\":\"BV1234567890\",\"state\":0}}";
            Check((bool)Call("UploadHistoryStore","ApplyReview",clip,"BV1234567890",approved)&&!NeedsReview(),"review clears matching clip only");
            Check(!(bool)Call("UploadHistoryStore","Due",clip,DateTime.UtcNow),"skip approved posts");
            Check((bool)Call("UploadHistoryStore","ApplyReview",clip,"BV1234567890",approved.Replace("\"state\":0","\"state\":-2"))&&NeedsReview(),"return preserves local material");
            Check(!(bool)Call("UploadHistoryStore","Due",clip,DateTime.UtcNow),"no repeated requests on returned posts");
            var core=Assembly.LoadFrom(Path.Combine(bin,"kirakira.Core.dll"));
            var cfg=Activator.CreateInstance(core.GetType("kirakira.Core.Config.V3.ConfigV3",true));
            var rtc=core.GetType("kirakira.Core.Config.V3.RoomConfig",true);
            var room=Activator.CreateInstance(rtc);
            rtc.GetProperty("RoomId").SetValue(room,508);
            ((System.Collections.IList)cfg.GetType().GetProperty("Rooms").GetValue(cfg)).Add(room);
            var profile=Directory.CreateDirectory(Path.Combine(root,"isolated")).FullName;
            var modeFile=Path.Combine(profile,"kirakira-mode.json");
            File.WriteAllText(modeFile,"{\"Recording\":true,\"Directory\":\""+profile.Replace("\\","/")+"\",\"ManualOnly\":[508]}");
            var bg=Environment.GetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS");
            try{
                Environment.SetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS",null);
                Call("RecordingModeSettings","Initialize",cfg,profile);
                Check(!(bool)Call("RecordingModeSettings","Monitor",508)&&(bool)Call("RecordingModeSettings","Monitor",509),"individual room overrides");
                var subset=Array.CreateInstance(rtc,1);
                subset.SetValue(room,0);
                Call("RecordingModeSettings","SetMonitoring",subset,true);
                Call("RecordingModeSettings","Initialize",cfg,profile);
                Check((bool)Call("RecordingModeSettings","Monitor",508),"room setting after restart");
                Environment.SetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS","1");
                Check(!(bool)Call("RecordingModeSettings","Monitor",508),"no recording under background restriction");
            }finally{Environment.SetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS",bg);}
            File.Copy(modeFile,Path.ChangeExtension(modeFile,"backup.json"),true);
            File.WriteAllText(modeFile,"{");
            Call("RecordingModeSettings","Initialize",cfg,profile);
            Check((bool)Call("RecordingModeSettings","Monitor",508),"invalid mode uses previous verified settings");
            Check((bool)Call("MediaCommand","DeferScan",false,true,false)&&!(bool)Call("MediaCommand","DeferScan",false,false,false),"background yields to recognition");
            Check((string)Call("PostingDesk","Expand","{主播} · {标题}","样例","直播")=="样例 · 直播","templates share preview formatter");
            var pendingType=app.GetType("kirakira.WPF.Services.BiliUploadQueue",true);
            var pendingQueue=Activator.CreateInstance(pendingType,true);
            var orderTest=new System.Collections.Generic.List<int>();
            Call("BiliUploadService","SetPaused",true);
            try{
                for(int k=1;k<=3;k++){
                    int ordinal=k;
                    pendingType.GetMethod("Enqueue",new[]{typeof(string),typeof(Func<Task>)}).Invoke(pendingQueue,new object[]{"row"+k,(Func<Task>)(()=>{orderTest.Add(ordinal);return Task.CompletedTask;})});
                }
                var slots=(Array)pendingType.GetMethod("WaitingList",flags).Invoke(pendingQueue,null);
                Check((bool)pendingType.GetMethod("Reorder",flags).Invoke(pendingQueue,new[]{slots.GetValue(2),slots.GetValue(0)}),"move paused uploads");
            }finally{Call("BiliUploadService","SetPaused",false);}
            pendingType.GetMethod("Wake",flags).Invoke(pendingQueue,null);
            Check(orderTest.SequenceEqual(new[]{3,1,2}),"preserve order after resume");
            var layerType=app.GetType("kirakira.WPF.Services.ClipLayer",true);
            var layers=Array.CreateInstance(layerType,3);
            for(int k=0;k<3;k++){
                var layer=Activator.CreateInstance(layerType,true);
                layerType.GetField("Hidden",flags).SetValue(layer,k!=0);
                layerType.GetField("FileName",flags).SetValue(layer,k==2?":pixelate:":"image.png");
                layers.SetValue(layer,k);
                Check((bool)layerType.GetMethod("Visible",flags).Invoke(layer,new object[]{1d})==(k!=1),"preview layer "+k);
            }
            var imageLayer=layers.GetValue(0);var textLayer=layers.GetValue(1);
            layerType.GetField("Ass",flags).SetValue(textLayer,"test");
            int Z(object item)=>(int)layerType.GetProperty("DisplayOrder",flags).GetValue(item);
            Check(Z(imageLayer)<Z(textLayer),"legacy projects keep captions above images");
            layerType.GetField("StackMove",flags).SetValue(imageLayer,1);
            Check(Z(imageLayer)>Z(textLayer),"image can cover subtitle");
            layerType.GetField("StackMove",flags).SetValue(imageLayer,-1);
            Check(Z(imageLayer)<Z(textLayer),"send image behind subtitle");
            var visible=(Array)Call("ClipLayer","ActiveLayers",(object)layers);
            Check(visible.Length==2&&visible.GetValue(1)==layers.GetValue(2),"export hides only non-mask layer");
            var rampSample=Activator.CreateInstance(layerType,true);
            layerType.GetField("SoundLength",flags).SetValue(rampSample,12d);
            layerType.GetField("Gain",flags).SetValue(rampSample,1d);
            void Fade(bool end,double seconds)=>layerType.GetMethod("DragRamp",flags).Invoke(rampSample,new object[]{end,seconds});
            double Level(double seconds)=>(double)layerType.GetMethod("Envelope",flags).Invoke(rampSample,new object[]{seconds});
            Fade(false,2);
            Check(Math.Abs(Level(1)-.5)<.001&&Math.Abs(Level(11.8)-.5)<.001,"independent fade in, legacy end preserved");
            Fade(true,1);
            Check(Math.Abs(Level(1)-.5)<.001&&Math.Abs(Level(11.5)-.5)<.001,"independent fade out");
            Fade(true,9);
            Check(Math.Abs(Level(10)-.5)<.001&&Level(6)==1,"fade limited to one third");
            var running=Job("a");var waiting=Job("b");var after=Job("c");
            Task Enter(object job)=>(Task)board.GetMethod("EnterRender",flags).Invoke(job,null);
            Enter(running).GetAwaiter().GetResult();
            var queued=Enter(waiting);var last=Enter(after);
            using(var cancel=new System.Threading.CancellationTokenSource()){
                board.GetMethod("OnStop",flags).Invoke(waiting,new object[]{(Action)cancel.Cancel});
                board.GetMethod("CancelRender",flags).Invoke(waiting,new object[]{cancel});
                Check(queued.IsCanceled&&cancel.IsCancellationRequested&&!last.IsCompleted,"cancel only queued export");
            }
            using(var tokenSource=new System.Threading.CancellationTokenSource()){
                var extra=Job("canceled");
                var wait=(Task)board.GetMethod("EnterCancelableRender",flags).Invoke(extra,new object[]{tokenSource.Token});
                tokenSource.Cancel();
                Check(Task.WhenAny(wait,Task.Delay(2000)).Result==wait&&wait.IsCanceled,"closing a queued sample releases its place");
            }
            board.GetMethod("LeaveRender",flags).Invoke(running,null);
            Check(last.Wait(1000),"advance queue after cancellation");
            board.GetMethod("LeaveRender",flags).Invoke(after,null);
            var hours=app.GetType("kirakira.WPF.Services.ProcessingHours",true);
            var hoursField=hours.GetField("current",BindingFlags.NonPublic|BindingFlags.Static);
            var previous=hoursField.GetValue(null);
            var restricted=Activator.CreateInstance(hours,true);
            hours.GetField("Start").SetValue(restricted,(DateTime.Now.Hour+5)%24);
            hours.GetField("End").SetValue(restricted,(DateTime.Now.Hour+6)%24);
            hours.GetField("Enabled").SetValue(restricted,true);
            hoursField.SetValue(null,restricted);
            try{
                var qt=app.GetType("kirakira.WPF.Services.BiliUploadQueue",true);
                var queue=Activator.CreateInstance(qt,true);
                var push=qt.GetMethod("Enqueue",flags,null,new[]{typeof(string),typeof(DateTimeOffset?),typeof(Func<Task>),typeof(bool)},null);
                var calls="";
                void Push(string key,bool manual)=>push.Invoke(queue,new object[]{key,null,(Func<Task>)(()=>{calls+=key;return Task.CompletedTask;}),manual});
                Push("auto",false);Push("manual",true);
                Check(calls=="manual","manual song bypasses automatic window");
                hours.GetField("Enabled").SetValue(restricted,false);
                qt.GetMethod("Wake",flags).Invoke(queue,null);
                Check(calls=="manualauto","scheduled job wakes once");
                Call("BiliUploadService","SetPaused",true);
                Push("manual2",true);Push("auto2",false);
                Check(calls=="manualauto","both queues remain idle during pause");
                Call("BiliUploadService","SetPaused",false);
                qt.GetMethod("Wake",flags).Invoke(queue,null);
                Check(calls=="manualautomanual2auto2","queued jobs resume once in order");
            }finally{hoursField.SetValue(null,previous);}
            Check((string)Call("TimelineInput","Kind","视频.MP4")=="video"&&(string)Call("TimelineInput","Kind","录播.kkclip")=="project","video and project routing");
            Check((string)Call("TimelineInput","Kind","片头.gif")=="asset"&&(string)Call("TimelineInput","Kind","片头.mp4.ass")=="asset","asset routing by last extension");
            var day=new object[]{"明天 19:35",default(DateTime)};
            Check((bool)Call("WeiboScheduleService","TryParseStart",day)&&(DateTime)day[1]==DateTime.Today.AddDays(1).AddHours(19).AddMinutes(35),"shared schedule time");
            Check(!(bool)Call("WeiboScheduleService","TryParseStart",new object[]{"后天 25:92",default(DateTime)}),"invalid schedule");
            var d=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N")));
            var part=Path.Combine(d.FullName,"part1.mp4");
            File.WriteAllText(part,"test");
            bool Sweep()=> (bool)Call("Maintenance","RemoveParts",new DirectoryInfo(d.FullName),DateTime.MaxValue);
            Check(!Sweep()&&File.Exists(part),"unfinished split");
            File.WriteAllText(part+".kirakira.upload.json","{}");
            Call("Maintenance","CompleteParts",d.FullName);
            Check(File.Exists(part)&&!Sweep(),"resume data protected");
            File.Delete(part+".kirakira.upload.json");
            Check(Sweep()&&!File.Exists(part),"completed split cleanup");
            var path=Path.Combine(root,"config.json");
            File.WriteAllText(path,"{\"version\":3,\"rooms\":[]}");
            var backup=Path.Combine(root,"test.bin");
            var draftDir=Directory.CreateDirectory(Path.Combine(root,"ClipDrafts")).FullName;
            var workfile=Path.Combine(draftDir,"test.kkclip");
            File.WriteAllText(workfile,"{\"Version\":1,\"Edit\":{}}");
            File.WriteAllText(Path.Combine(root,"uploaded_history.json"),"[]");
            Check((string)Call("UpdateBackup","CheckWork",root,root)=="","old draft and upload history");
            File.WriteAllText(workfile,"{\"Version\":2,\"Edit\":{}}");
            File.WriteAllText(Path.Combine(root,"uploaded_history.json"),"{");
            string problem=(string)Call("UpdateBackup","CheckWork",root,root);
            Check(problem.Contains("test.kkclip")&&problem.Contains("投稿历史")&&File.ReadAllText(workfile).Contains("2"),"incompatible draft and damaged history preserved");
            Call("UpdateBackup","CheckData",root,root);
            Call("UpdateBackup","Capture",root,root,backup,false);
            File.WriteAllText(path,"{\"version\":99}");
            bool invalid=false;
            try{Call("UpdateBackup","CheckData",root,root);}catch(TargetInvocationException ex)when(ex.InnerException is InvalidDataException){invalid=true;}
            Check(invalid,"incompatible version");
            Call("UpdateBackup","Restore",root,root,backup);
            Check(File.ReadAllText(path).Contains("rooms"),"encrypted restore");
            using(var claim=(IDisposable)Call("UploadHistoryStore","Reserve",path))
                Check(claim!=null&&Call("UploadHistoryStore","Reserve",Path.ChangeExtension(path,".mp4"))==null,"same session guard");
            Check(((string)Call("Maintenance","Advice","IOException")).Contains("磁盘"),"crash advice");
            bool Allows(int a,int b,int h)=>(bool)Call("ProcessingHours","Allows",a,b,h);
            Check(Allows(23,7,0)&&!Allows(23,7,7)&&Allows(23,7,23)&&!Allows(8,19,20)&&Allows(8,19,8),"processing hours");
            Call("BiliUploadOrchestrator","Preflight","test","test",0,null);
            invalid=false;
            try{Call("BiliUploadOrchestrator","Preflight","test","test",0,part);}catch(TargetInvocationException ex)when(ex.InnerException is InvalidDataException){invalid=true;}
            Check(invalid,"missing cover");
            var copy=Path.Combine(root,"copy");File.Copy(path,copy);
            Call("BiliUploadService","SetPaused",true);
            var paused=(Task)Call("BiliUploadService","WaitForTransfer",System.Threading.CancellationToken.None);
            Check(!paused.IsCompleted,"pause at upload boundary");
            using(var cancel=new System.Threading.CancellationTokenSource()){
                var stopped=(Task)Call("BiliUploadService","WaitForTransfer",cancel.Token);
                cancel.Cancel();
                Check(Task.WhenAny(stopped,Task.Delay(2000)).Result==stopped&&stopped.IsCanceled,"cancel while paused");
            }
            Call("BiliUploadService","SetPaused",false);
            Check(paused.Wait(2000),"resume all transfers");
            string Sample(string p)=>(string)Call("BiliUploadOrchestrator","ContentSample",p);
            Check(Sample(copy)==Sample(path),"renamed upload");
            File.AppendAllText(copy,"different");
            Check(Sample(copy)!=Sample(path),"changed upload");
            Check((string)Call("SongCut","Ratio",0,0)=="未核对"&&((string)Call("SongCut","Ratio",4,5)).Contains("80%"),"manual accuracy needs labels");
            var signalLevels=Enumerable.Range(0,170).Select(i=>i<45?-18d:i>=60&&i<140?-18d-i%8:-80d).ToList();
            var bassLevels=Enumerable.Range(0,170).Select(i=>i<45?-24d:-70d).ToList();
            var candidates=(System.Collections.IList)Call("SongCut","DetectRecording",signalLevels,bassLevels);
            Check(candidates.Count==2,"short encore and weak bass review candidates");
            var quiet=Enumerable.Repeat(-80d,160).ToList();
            Check(((System.Collections.IList)Call("SongCut","DetectRecording",quiet,quiet)).Count==0,"silence is not a performance");
            bool Detailed(int ram,bool recording,double time,int hits)=>(bool)Call("SongCut","DetailModel",ram,recording,true,true,time,120,hits,30);
            Check(!Detailed(1900,false,1,3)&&!Detailed(6400,true,5,4)&&Detailed(6400,false,5,4),"resource-aware model escalation");
            Check(!Detailed(6400,false,130,18)&&Detailed(6400,false,130,2),"time and result based model choice");
            Check(((string)Call("SongCut","Drift",new[]{-15,-14,9,11,32,31})).Length>0&&((string)Call("SongCut","Drift",new[]{8,-3,5,6,1,4})).Length==0,"drift needs a consistent trend");
            Check(((string)Call("CaptionBook","Paint","测试",60,true,0,null)).Contains(@"\kf30"),"character sweep duration");
            Check(((string)Call("SongCut","QualityText",8,6,2)).Contains("8/10"),"coverage and confidence separate");
            Check((int)Call("SongCut","MapCue",200,100,120,300,340)==230,"two-point calibration");
            var rng=new Random(148);
            int[] signals=Enumerable.Range(0,640).Select(i=>rng.Next(30,900)).ToArray();
            int[] shifted=new int[640];Array.Copy(signals,0,shifted,47,593);
            Check((int)Call("HighlightSelection","Lag",signals,shifted,120)==47&&(int)Call("HighlightSelection","Lag",shifted,signals,120)==-47,"multi-camera detects both delay directions");
            Check((int)Call("HighlightSelection","Lag",signals,new int[640],120)==int.MinValue,"never suggest a lag for silence");
            Check((string)Call("TimelineInput","Privacy","提取码 a12b")!="","privacy flags access codes");
            Check((string)Call("TimelineInput","Privacy","请回电 139 0000 1234")=="疑似手机号"&&(string)Call("TimelineInput","Privacy","这是第六集")=="","privacy hint without disclosing text");
            string Captions(string a,string b)=>(string)Call("SongCut","CheckCaptionTimes","Dialogue: 0,0:00:"+a+",0:00:"+b+",Default,,0,0,0,,test,more",10d);
            Check(Captions("01.00","02.00")==""&&Captions("02.00","01.00")!=""&&Captions("11.00","12.00")!="","caption offsets, commas and clip bounds");
            if(File.Exists(Path.Combine(root,"a.mp4"))){
                var files=new[]{Path.Combine(root,"a.mp4"),Path.Combine(root,"b.mp4"),Path.Combine(root,"a.mp4")};
                string audit=((Task<string>)Call("MediaAudit","Full",files[0],System.Threading.CancellationToken.None,null)).GetAwaiter().GetResult();
                Check(audit.StartsWith("整场检查")&&!audit.Contains("解码失败"),"full audit decode");
                string signal=((Task<string>)Call("MediaAudit","Full",Path.Combine(root,"dark.mp4"),System.Threading.CancellationToken.None,null)).GetAwaiter().GetResult();
                var shortAudio=Path.Combine(root,"short-audio.mp4");
                string mismatch=((Task<string>)Call("MediaAudit","Full",shortAudio,System.Threading.CancellationToken.None,null)).GetAwaiter().GetResult();
                Check(mismatch.Contains("起止时间")&&!signal.Contains("起止时间")&&!audit.Contains("起止时间"),"short audio vs complete streams");
                string sample=((Task<string>)Call("MediaAudit","Sample",shortAudio,System.Threading.CancellationToken.None)).GetAwaiter().GetResult();
                Check(sample.Contains("起止时间"),"automatic sample detects missing audio tail");
                Check(signal.Contains("画面静止"),"frozen video warning");
                Check(signal.Contains("黑屏")&&signal.Contains("无声"),"black and silent interval detection");
                File.SetLastWriteTimeUtc(files[0],DateTime.UtcNow.AddMinutes(-1));
                var hits=(double[])Call("ClipWave","Onsets",new[]{1,1,1,1,10,1,1,1,1,10,1,1},5d,1.2d);
                Check(hits.Length==2&&Math.Abs(hits[1]-5.9)<.001,"beat timing relative to selection");
                var samples=(int[])Call("ClipWave","Peaks",files[0],.2d,.9d,240,System.Threading.CancellationToken.None);
                Check(samples.Length==240&&Array.Exists(samples,x=>x>0),"single-line audio waveform");
                var oldPeak=samples[0];samples[0]=-42;
                var cached=(int[])Call("ClipWave","Peaks",files[0],.2d,.9d,240,System.Threading.CancellationToken.None);
                Check(cached[0]==oldPeak,"wave cache keeps independent copies");
                Call("ClipWave","ClearCache");
                Call("MediaProbe","ClearCache");
                var code=Path.Combine(root,"code.mp4");
                if(File.Exists(code)){
                    var locate=(Task)Call("PrivacyScan","Locate",code,0d,2d,System.Threading.CancellationToken.None);
                    locate.GetAwaiter().GetResult();
                    var areas=(Array)locate.GetType().GetProperty("Result").GetValue(locate);
                    Check(areas.Length==1,"detect QR and merge successive samples");
                    var masked=((Task<string>)Call("TimelineClip","ExportLayers",code,root,"masked",0d,2d,null,System.Threading.CancellationToken.None,null,true,areas)).GetAwaiter().GetResult();
                    Check(File.Exists(masked),"export with QR mask");
                    var scanAgain=(Task)Call("PrivacyScan","Locate",masked,0d,2d,System.Threading.CancellationToken.None);
                    scanAgain.GetAwaiter().GetResult();
                    Check(((Array)scanAgain.GetType().GetProperty("Result").GetValue(scanAgain)).Length==0,"QR not detected in masked fixture");
                    var mask=areas.GetValue(0);
                    double Axis(string name)=>(double)mask.GetType().GetField(name,flags).GetValue(mask);
                    Check(Axis("X")<.35&&Axis("X")+Axis("Width")>.65&&Axis("Y")<.23&&Axis("Start")==0&&Axis("End")==2,"mask bounds and duration");
                }
                var shot=((Task<string>)Call("StillFrames","Capture",files[0],root,.25,1,System.Threading.CancellationToken.None)).GetAwaiter().GetResult();
                Check(File.ReadAllBytes(shot)[0]==137,"source frame PNG");
                string Visual(string path)=>((Task<string>)Call("UploadFingerprint","Sample",path,System.Threading.CancellationToken.None)).GetAwaiter().GetResult();
                var detail=app.GetType("kirakira.WPF.Pages.PlaybackPage",true).GetMethod("ImageDetail",flags|BindingFlags.Static);
                double DetailOf(byte[] bytes)=>(double)detail.Invoke(null,new object[]{bytes,10});
                Check(DetailOf(new byte[100])<DetailOf(Enumerable.Range(0,100).Select(i=>(byte)(i%2==0?200:90)).ToArray()),"prefer visible detail over black frames");
                var readMix=app.GetType("kirakira.WPF.Pages.PlaybackPage",true).GetMethod("ReadMix",BindingFlags.NonPublic|BindingFlags.Static);
                string project=Path.Combine(root,"sample.kkmix");
                string json="{\"Items\":[{\"File\":\""+files[0].Replace("\\","/")+"\",\"Begin\":\"0\",\"Finish\":\"1\",\"Rate\":\"1.5\",\"Hold\":\"2\"}],\"Transition\":2}";
                File.WriteAllText(project,json);
                Check((string)Call("TimelineInput","Kind",project)=="mix","drag mix into timeline");
            Check((bool)Call("TimelineInput","CanSplit",1d,3d,2d,2d)&&!(bool)Call("TimelineInput","CanSplit",1d,3d,2.25,2d),"mix split respects playback speed");
            Check(readMix.Invoke(null,new object[]{project})!=null,"load local mix project");
                File.WriteAllText(project,json.Replace("\"Hold\":\"2\"","\"Hold\":\"20\""));
                bool invalidHold=false;
                try{readMix.Invoke(null,new object[]{project});}catch(TargetInvocationException ex)when(ex.InnerException is InvalidDataException){invalidHold=true;}
                Check(invalidHold,"reject bad freeze duration");
                var pipFile=Path.Combine(root,"pip.mp4");
                ((Task)Call("Mixdown","Compose",new[]{files[0]},new[]{0d},new[]{1.5d},0,false,pipFile,System.Threading.CancellationToken.None,new[]{1d},0,false,new[]{0d},files[0],files[1],.25d,.4d,2,false)).GetAwaiter().GetResult();
                Check(new FileInfo(pipFile).Length>500,"single source with delayed inset");
                var videoOverlay=Call("ClipLayer","Read",files[1]);
                var visualLayers=Array.CreateInstance(layerType,1);
                visualLayers.SetValue(videoOverlay,0);
                var overlayFile=((Task<string>)Call("TimelineClip","ExportLayers",files[0],root,"inset",.25d,1.5d,null,System.Threading.CancellationToken.None,null,true,visualLayers)).GetAwaiter().GetResult();
                Check(new FileInfo(overlayFile).Length>500,"draggable video layer with nonzero trim");
                var mixLayers=Array.CreateInstance(layerType,2);
                var audioLayer=Activator.CreateInstance(layerType,true);
                layerType.GetField("FileName",flags).SetValue(audioLayer,files[0]);
                layerType.GetField("SoundLength",flags).SetValue(audioLayer,1.5d);
                layerType.GetMethod("DragRamp",flags).Invoke(audioLayer,new object[]{false,.3d});
                layerType.GetMethod("DragRamp",flags).Invoke(audioLayer,new object[]{true,.1d});
                mixLayers.SetValue(audioLayer,0);
                var settingsLayer=Activator.CreateInstance(layerType,true);
                layerType.GetField("FileName",flags).SetValue(settingsLayer,":mix:");
                layerType.GetField("Duck",flags).SetValue(settingsLayer,true);
                layerType.GetField("Channel",flags).SetValue(settingsLayer,2);
                mixLayers.SetValue(settingsLayer,1);
                var ducked=((Task<string>)Call("TimelineClip","ExportLayers",files[0],root,"ducked",0d,1.5d,null,System.Threading.CancellationToken.None,null,true,mixLayers)).GetAwaiter().GetResult();
                Check(new FileInfo(ducked).Length>500,"route right channel and duck music");
                var bookField=layerType.GetField("Book",flags);
                var book=Activator.CreateInstance(bookField.FieldType,true);
                var lines=book.GetType().GetField("Lines",flags);
                var cueType=lines.FieldType.GetElementType();
                var cues=Array.CreateInstance(cueType,2);
                for(int i=0;i<2;i++){
                    var item=Activator.CreateInstance(cueType,true);
                    cueType.GetField("Start",flags).SetValue(item,.2d+i*.25d);
                    cueType.GetField("End",flags).SetValue(item,.42d+i*.25d);
                    cues.SetValue(item,i);
                }
                lines.SetValue(book,cues);
                bookField.SetValue(settingsLayer,book);
                var gate=(string)Call("ClipLayer","DialogueGate",mixLayers,0d,1.5d,.1d);
                Check(gate.Contains("between(t,0.18,0.89)")&&!gate.Contains("+"),"merge dialogue windows with delay");
                Check((string)Call("ClipLayer","DialogueGate",mixLayers,5d,8d,0d)=="","fallback outside dialogue");
                var spoken=((Task<string>)Call("TimelineClip","ExportLayers",files[0],root,"spoken",0d,1.5d,null,System.Threading.CancellationToken.None,null,true,mixLayers)).GetAwaiter().GetResult();
                Check(new FileInfo(spoken).Length>500,"export dialogue-aware ducking");
                var fp=Visual(files[0]);
                Check(fp.Length>72,"extract local comparison sample");
                Check(fp.Length>72&&(bool)Call("UploadFingerprint","Similar",fp,fp)&&!(bool)Call("UploadFingerprint","Similar",fp,Visual(files[1]))&&!(bool)Call("UploadFingerprint","Similar",fp,"invalid"),"local frame comparison");
                Check((bool)Call("UploadFingerprint","Similar",fp,Visual(Path.Combine(root,"copy.mp4"))),"re-encoded clip can be recognised");
                var plan=Path.Combine(root,"fastslow.mp4");
                ((Task)Call("Mixdown","ExportPlan",files,new[]{0d,0d,0d},new[]{1d,1d,1d},2,true,plan,System.Threading.CancellationToken.None,new[]{.5,2d,1d},0,true)).GetAwaiter().GetResult();
                Check(File.Exists(plan),"mix rate, noise reduction, silent insert and auto size");
                var frozen=Path.Combine(root,"frozen.mp4");
                ((Task)Call("Mixdown","ExportExtended",files,new[]{0d,0d,0d},new[]{1d,1d,1d},2,false,frozen,System.Threading.CancellationToken.None,new[]{1d,1d,1d},0,false,new[]{1d,0d,1.5d},files[0])).GetAwaiter().GetResult();
                Check(File.Exists(frozen),"freeze frames preserve transitions and audio duration");
                for(int mode=0;mode<=3;mode++){
                    var result=Path.Combine(root,"joined"+mode+".mp4");
                    ((Task)Call("Mixdown","Export",files,new[]{0d,.2,0d},new[]{1d,1.2,1d},mode,true,result,System.Threading.CancellationToken.None)).GetAwaiter().GetResult();
                    Check(File.Exists(result),"mixed inputs, silence and transition "+mode);
                }
            }
            Check((int)Call("LocalInference","Budget",8,1024,false,6)==2,"low memory budget");
            Check((bool)Call("LocalInference","ShouldRebalance",4,false,false,110,1024),"GPU pressure fallback");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
