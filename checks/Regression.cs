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
            var current=(string[])Call("AnnouncementContent","ForUpgrade","2.0.16");
            var skipped=(string[])Call("AnnouncementContent","ForUpgrade","2.0.15");
            Check(Array.Exists(skipped,x=>x.StartsWith("2.0.16 回顾"))&&!Array.Exists(current,x=>x.StartsWith("2.0.16 回顾")),"upgrade notes");
            var board=app.GetType("kirakira.WPF.Services.TaskBoard",true);
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            object Job(string id)=>Activator.CreateInstance(board,flags,null,new object[]{"导出","test",id},null);
            var running=Job("a");var waiting=Job("b");var after=Job("c");
            Task Enter(object job)=>(Task)board.GetMethod("EnterRender",flags).Invoke(job,null);
            Enter(running).GetAwaiter().GetResult();
            var queued=Enter(waiting);var last=Enter(after);
            using(var cancel=new System.Threading.CancellationTokenSource()){
                board.GetMethod("OnStop",flags).Invoke(waiting,new object[]{(Action)cancel.Cancel});
                board.GetMethod("CancelRender",flags).Invoke(waiting,new object[]{cancel});
                Check(queued.IsCanceled&&cancel.IsCancellationRequested&&!last.IsCompleted,"cancel only queued export");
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
            }finally{hoursField.SetValue(null,previous);}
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
            string Sample(string p)=>(string)Call("BiliUploadOrchestrator","ContentSample",p);
            Check(Sample(copy)==Sample(path),"renamed upload");
            File.AppendAllText(copy,"different");
            Check(Sample(copy)!=Sample(path),"changed upload");
            Check(((string)Call("SongCut","QualityText",8,6,2)).Contains("8/10"),"coverage and confidence separate");
            Check((int)Call("SongCut","MapCue",200,100,120,300,340)==230,"two-point calibration");
            if(File.Exists(Path.Combine(root,"a.mp4"))){
                var files=new[]{Path.Combine(root,"a.mp4"),Path.Combine(root,"b.mp4"),Path.Combine(root,"a.mp4")};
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
