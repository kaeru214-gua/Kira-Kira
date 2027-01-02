#requires -Version 7
# Run after checks/build.ps1 on a Windows desktop. No login or live input required.
$repo=Split-Path $PSScriptRoot -Parent
$ErrorActionPreference='Stop'
$dir=Join-Path $repo 'artifacts/mix-check'
$out=Join-Path $repo 'artifacts/public'
if(Test-Path "$out\.exclude-from-release"){throw 'Public build required'}
$null=New-Item -ItemType Directory -Force -Path "$dir\lib\shana"
Get-ChildItem $out -File -Filter '*.dll' | Copy-Item -Destination $dir -Force
foreach($file in 'ShanaEncoder.sha','libfdk-aac-2.dll'){
    Copy-Item -LiteralPath "$out\lib\shana\$file" -Destination "$dir\lib\shana" -Force
}
Push-Location $dir
try {
Get-ChildItem "$repo\artifacts\public\kirakira*" -File|Where-Object Extension -In '.dll','.exe','.config'|Copy-Item -Destination $dir -Force
if(!(Test-Path mix-fixture.mp4)){$info=[Diagnostics.ProcessStartInfo]::new("$dir\lib\shana\ShanaEncoder.sha","-nostdin -v error -f lavfi -i testsrc2=s=64x48:r=2:d=60 -c:v libx264 -threads 1 mix-fixture.mp4");$info.WorkingDirectory=$dir;$info.UseShellExecute=$false;$info.CreateNoWindow=$true;$proc=[Diagnostics.Process]::Start($info);$proc.WaitForExit();if($proc.ExitCode){throw "fixture generation failed"}}
$source=@'
using System;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;
class MixCheck {
    const BindingFlags Flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Check(bool ok,string text){if(!ok)throw new InvalidOperationException(text);Console.WriteLine("PASS "+text);}
    static void Paint(FrameworkElement ui,int w,int h,string path){
        ui.Measure(new Size(w,h));ui.Arrange(new Rect(0,0,w,h));ui.UpdateLayout();
        var image=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);var bg=new DrawingVisual();using(var dc=bg.RenderOpen())dc.DrawRectangle(Application.Current.TryFindResource("MacCardBrush") as Brush??Brushes.White,null,new Rect(0,0,w,h));image.Render(bg);image.Render(ui);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using(var file=File.Create(path+".png"))png.Save(file);
    }
    [STAThread] static int Main(string[] args){
        try{
            var asm=Assembly.LoadFrom(Path.GetFullPath("kirakira.WPF.exe"));
            Type TypeOf(string name)=>asm.GetType("kirakira.WPF."+name,true);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            ModernWpf.ThemeManager.Current.ApplicationTheme=args.Length==0?ModernWpf.ApplicationTheme.Light:ModernWpf.ApplicationTheme.Dark;
            AppDomain.CurrentDomain.UnhandledException+=(o,e)=>{var ex=(Exception)e.ExceptionObject;File.WriteAllText("MixErr.txt",ex.GetType().Name+"\n"+ex.StackTrace);};
            app.DispatcherUnhandledException+=(o,e)=>{var ex=e.Exception;var message=ex.GetType().Name;while(ex.InnerException!=null){ex=ex.InnerException;message+=" "+ex.GetType().Name;}File.WriteAllText("MixErr.txt",message+"\n"+ex.Message+"\n"+ex.StackTrace);Environment.Exit(3);};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var dictionaries=app.Resources.MergedDictionaries;
            dictionaries.Add(new ModernWpf.ThemeResources());dictionaries.Add(new ModernWpf.Controls.XamlControlsResources());
            foreach(var name in new[]{"IconResources","ClientIcons","ConverterResources","PlayerIcons","MacTheme"})
                dictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/kirakira.WPF;component/Resources/"+name+".xaml")});
            var pageType=TypeOf("Pages.PlaybackPage");
            string suffix=args.Length==0?"Light":"Dark";
            for(int i=0;i<4;i++){
                TypeOf("Controls.AnniversaryTheme").GetProperty("Index",Flags).SetValue(null,i);
                TypeOf("Services.MacTheme").GetMethod("Apply",Flags).Invoke(null,null);
                var page=(FrameworkElement)Activator.CreateInstance(pageType);
                object V(string k)=>pageType.GetField(k,Flags).GetValue(page);
                void Set(string k,object x)=>pageType.GetField(k,Flags).SetValue(page,x);
                void Call(string k,params object[] x)=>pageType.GetMethod(k,Flags).Invoke(page,x);
                using var session=new CancellationTokenSource();
                Set("editingLocal",true);Set("editSession",session);
                ((FrameworkElement)V("Wall")).Visibility=Visibility.Collapsed;((FrameworkElement)V("Clips")).Visibility=Visibility.Visible;
                Set("source",(Path.GetFullPath("mix-fixture.mp4"),120d,false));Set("right",30d);Set("cursor",20d);
                Call("ResetLayers");Paint(page,1010,630,"Before");Call("LayoutEditor");Call("DrawScale");Call("Bounds");Call("ApplyTools");
                Call("ShowEditorStart",false);
                var pro=(System.Windows.Controls.Primitives.ToggleButton)V("ProMode");
                pro.IsChecked=false;Call("IndicateStep","range");
                Check(((FrameworkElement)V("RangeActions")).Visibility==Visibility.Visible&&((FrameworkElement)V("DestinationMode")).Visibility==Visibility.Collapsed,"simple range tools");
                Call("IndicateStep","save");
                Check(((FrameworkElement)V("RangeActions")).Visibility==Visibility.Collapsed&&((FrameworkElement)V("DestinationMode")).Visibility==Visibility.Visible,"simple destination");
                pro.IsChecked=true;Set("hideLibrary",true);Set("hideInspector",true);Call("LayoutEditor");
                Check(((FrameworkElement)V("LayerBar")).Visibility==Visibility.Collapsed&&((FrameworkElement)V("EditorSidebar")).Visibility==Visibility.Collapsed,"pro collapse");
                Set("hideLibrary",false);Set("hideInspector",false);Call("LayoutEditor");Call("ApplyTools");
                Check(((FrameworkElement)V("LayerBar")).Visibility==Visibility.Visible&&((FrameworkElement)V("EditorSidebar")).Visibility==Visibility.Visible,"pro restore");

                Call("TakeRange",page,null);Set("left",42d);Set("right",57d);Call("Bounds");Call("TakeRange",page,null);
                Paint(page,1010,630,"Track"+suffix+i);
                var grid=(Grid)V("MixLane");
                Check(grid.Children.Count==2&&grid.ColumnDefinitions.Count==2&&grid.ColumnDefinitions[0].Width.Value==30,"strip width "+i);
                Check(grid.ColumnDefinitions[1].Width.Value==15,"second distinct cut "+i);Check(((FrameworkElement)V("MixDock")).ActualHeight>=40,"visible main timeline "+i);
                if(i==0){
                    Exception fail=null;
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                        var window=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.Title=="跨视频混剪");if(window==null)return;
                        try{
                            var dock=(DockPanel)window.Content;
                            var commands=dock.Children.OfType<WrapPanel>().SelectMany(p=>p.Children.OfType<Button>()).ToArray();
                            var table=dock.Children.OfType<DataGrid>().Single();
                            table.SelectedIndex=0;
                            dock.Children.OfType<WrapPanel>().SelectMany(p=>p.Children.OfType<TextBox>()).First().Text="12";
                            commands.Single(b=>b.Content.ToString()=="在此分割").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(table.Items.Count==3,"cut from visual mix timeline");
                            Paint(dock,(int)window.ActualWidth,(int)window.ActualHeight,"Assembly"+suffix);
                            commands.Single(b=>b.Content.ToString()=="放入时间轴").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }catch(Exception ex){fail=ex;}finally{if(window.IsVisible)window.Close();}
                    }));
                    Call("EditAssembly",page,null);if(fail!=null)throw fail;
                    Check(grid.Children.Count==3,"return to timeline after split");
                }
                var rows=(Array)V("assembly").GetType().GetField("Items",Flags).GetValue(V("assembly"));
                var last=rows.GetValue(rows.Length-1);var tile=(Border)grid.Children[grid.Children.Count-1];
                Call("InspectMix",last,tile,.5d);
                Check(((Button)V("CutMixHere")).IsEnabled&&Math.Abs((double)V("mixTime")-49.5)<.01,"main playhead position");
                Call("SplitMixHere",page,null);
                Check(grid.Children.Count==rows.Length+1&&Math.Abs(grid.ColumnDefinitions[grid.Children.Count-1].Width.Value-7.5)<.01,"main split on second media range");
                Call("ResetMix");Check(grid.Children.Count==0,"close releases strip "+i);
            }
            return 0;
        }catch(Exception ex){while(ex.InnerException!=null)ex=ex.InnerException;Console.WriteLine(ex.GetType().Name);Console.WriteLine(ex.Message);Console.WriteLine(ex.StackTrace);return 1;}
    }
}
'@
$source|Set-Content MixCheck.cs -Encoding utf8NoBOM
$fx='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$compiler=Get-Item 'C:\Program Files\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe'|Select-Object -Last 1
& $compiler.FullName /nologo /r:ModernWpf.dll /r:ModernWpf.Controls.dll "/r:$fx\WindowsBase.dll" "/r:$fx\PresentationCore.dll" "/r:$fx\PresentationFramework.dll" /r:System.Xaml.dll MixCheck.cs
if($LASTEXITCODE){throw 'UI test compile'}
Copy-Item kirakira.WPF.exe.config MixCheck.exe.config -Force
foreach($variant in "light","dark"){
 $a=@();if($variant -eq "dark"){$a+="dark"};$lines=& .\MixCheck.exe @a 2>&1
 if($LASTEXITCODE){"exit $LASTEXITCODE";if($LASTEXITCODE -ne 1 -and (Test-Path MixErr.txt)){Get-Content MixErr.txt -First 12};$lines|Select-Object -First 25;throw 'UI test failed'};"$variant $($lines.Count) passed"
}
} finally { Pop-Location }
