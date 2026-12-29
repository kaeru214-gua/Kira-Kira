using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using kirakira.WPF.Services;

namespace kirakira.WPF.Controls
{
    public static class AnniversaryTheme
    {
        static readonly string[] Names={"original","bella","diana","eileen"};
        static readonly Color[] Colors={default,Color.FromRgb(219,125,116),Color.FromRgb(231,153,176),Color.FromRgb(87,102,144)};
        static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"icon-theme.txt");
        static int Read()
        {
            try { if(File.Exists(FileName)) {int index=Array.IndexOf(Names,File.ReadAllText(FileName).Trim());if(index>=0)return index;} }
            catch(Exception ex){Serilog.Log.Warning(ex,"读取图标主题失败");}
            return 0;
        }
        public static int Index {get;private set;}=Read();
        public static Color Accent(Color fallback)=>Index==0?fallback:Colors[Index];
        internal static Uri TrayUri => new Uri("pack://application:,,,/kirakira.WPF;component/Resources/AppIcons/" + Names[Index] + ".ico");
        internal static event EventHandler IconChanged;
        internal static void ApplyAppIcon()
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 256;
            image.UriSource = new Uri("pack://application:,,,/kirakira.WPF;component/Resources/AppIcons/" + Names[Index] + ".round.png");
            image.EndInit();
            image.Freeze();
            Application.Current.Resources["KirakiraAppIcon"] = image;
            IconChanged?.Invoke(null, EventArgs.Empty);
            string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if(!string.IsNullOrEmpty(desktop))
            {
                SyncShortcut(Path.Combine(desktop,"kirakira.lnk"));
                SyncShortcut(Path.Combine(desktop,"Kira Kira.lnk"));
            }
            SyncShortcut(AdditionalShortcut);
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        static extern void SHChangeNotify(int eventId, uint flags, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string path, IntPtr unused);

        internal static string AdditionalShortcut { get; set; }
        static void SyncShortcut(string path)
        {
            if(!File.Exists(path)) return;
            dynamic shell=null, link=null;
            try
            {
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
                link=shell.CreateShortcut(path);
                if(!string.Equals((string)link.TargetPath,typeof(AnniversaryTheme).Assembly.Location,StringComparison.OrdinalIgnoreCase)) return;

                string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"kirakira","AppIcons");
                Directory.CreateDirectory(folder);
                using var stream=Application.GetResourceStream(TrayUri).Stream;
                using var buffer=new MemoryStream();
                stream.CopyTo(buffer);
                var bytes=buffer.ToArray();
                // A new resource gets a new filename so Explorer cannot reuse stale pixels.
                using var hash=System.Security.Cryptography.SHA256.Create();
                string id=BitConverter.ToString(hash.ComputeHash(bytes),0,8).Replace("-","");
                string icon=Path.Combine(folder,Names[Index]+"-"+id+".ico");
                bool missing=!File.Exists(icon);
                if(missing) File.WriteAllBytes(icon,bytes);
                if(!missing && string.Equals(((string)link.IconLocation).Replace(", 0",",0"),icon+",0",StringComparison.OrdinalIgnoreCase)) return;
                link.IconLocation=icon+",0";
                link.Save();
                SHChangeNotify(0x2000,0x0005,path,IntPtr.Zero); // UPDATEITEM, PATHW
            }
            catch(Exception ex) { Serilog.Log.Warning(ex,"同步快捷方式图标失败 {Shortcut}",path); }
            finally
            {
                if(link!=null)System.Runtime.InteropServices.Marshal.ReleaseComObject((object)link);
                if(shell!=null)System.Runtime.InteropServices.Marshal.ReleaseComObject((object)shell);
            }
        }
        public static void Select(int index)
        {
            if(index<0||index>=Names.Length||index==Index)return;
            Directory.CreateDirectory(Path.GetDirectoryName(FileName));
            kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(FileName,Names[index]);
            Index=index;
            ApplyAppIcon();
            MacTheme.Apply();
        }
    }

    // The fixed host is also the fabric mask. Only fit the client symbol,
    // never its theme accessories, to the shared player size.
    public sealed class NavigationBody : Decorator
    {
        public NavigationBody()
        {
            Width=Height=34;
            Loaded+=(_,__)=>Fit();
        }
        protected override Size ArrangeOverride(Size size)
        {
            var final=base.ArrangeOverride(size);
            Fit();
            return final;
        }
        private void Fit()
        {
            if(Child==null)return;
            var bounds=VisualTreeHelper.GetDescendantBounds(Child);
            if(bounds.IsEmpty || bounds.Width<=0 || bounds.Height<=0)return;
            var offset=VisualTreeHelper.GetOffset(Child);
            double scale=AnniversaryArt.BodySize/Math.Max(bounds.Width,bounds.Height);
            var matrix=new Matrix(scale,0,0,scale,
                Width/2-offset.X-(bounds.Left+bounds.Width/2)*scale,
                Height/2-offset.Y-(bounds.Top+bounds.Height/2)*scale);
            if(Child.RenderTransform?.Value!=matrix)Child.RenderTransform=new MatrixTransform(matrix);
        }
    }

    public sealed class ThemeGlyph : Decorator
    {
        private int icon;
        public int Icon {get=>icon;set{icon=value;InvalidateVisual();}}
        public double GlyphSize {get;set;}=26;
        public static readonly DependencyProperty ActiveProperty=DependencyProperty.Register(nameof(Active),typeof(bool),typeof(ThemeGlyph),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
        public bool Active {get=>(bool)GetValue(ActiveProperty);set=>SetValue(ActiveProperty,value);}
        // A separate non-interactive visual paints above the stock template without
        // changing its measure, geometry, foreground bindings or input handling.
        private sealed class Overlay : DrawingVisual
        {
            protected override HitTestResult HitTestCore(PointHitTestParameters point)=>null;
        }
        readonly Overlay ornament=new Overlay();
        protected override int VisualChildrenCount=>base.VisualChildrenCount+1;
        protected override Visual GetVisualChild(int index)=>index==base.VisualChildrenCount?ornament:base.GetVisualChild(index);
        public ThemeGlyph()
        {
            AddVisualChild(ornament);
            Loaded+=(_,__)=>{MacTheme.Changed-=Changed;MacTheme.Changed+=Changed;Changed(null,EventArgs.Empty);};
            Unloaded+=(_,__)=>MacTheme.Changed-=Changed;
            IsEnabledChanged+=(_,__)=>InvalidateVisual();
            MouseEnter+=(_,__)=>{InvalidateVisual();if(Icon==60)Animate();};
            MouseLeave+=(_,__)=>InvalidateVisual();
            RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        }
        DockIcon FindDock()
        {
            DependencyObject p=this;
            while(p!=null && !(p is DockIcon))p=VisualTreeHelper.GetParent(p);
            return p as DockIcon;
        }
        void Animate()
        {
            if(AnniversaryTheme.Index==0||!SystemParameters.ClientAreaAnimation)return;
            var reveal=new RectangleGeometry(new Rect(0,0,120,49));
            Clip=reveal;
            reveal.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(new Rect(0,0,0,49),new Rect(0,0,120,49),TimeSpan.FromMilliseconds(480)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
            var t=new TranslateTransform();RenderTransform=t;
            var bounce=new DoubleAnimationUsingKeyFrames();
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(-2,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360)),new BackEase{EasingMode=EasingMode.EaseOut}));
            t.BeginAnimation(TranslateTransform.YProperty,bounce);
        }
        void Changed(object sender,EventArgs e)
        {
            if(Icon<7 && FindDock() is DockIcon dock)
                Icon=dock.Name switch{"DockPlayback"=>1,"DockDynamics"=>2,"DockUser"=>3,"DockSchedule"=>4,"DockToolbox"=>5,"DockSettings"=>6,_=>0};
            if (Icon == 3 && Child != null)
            {
                int theme = AnniversaryTheme.Index;
                Child.Clip = theme == 0 ? null : AnniversaryArt.ProfileClip(theme);
                // Reserve room for the feather above and the ribbon above the label.
                if (FindDock() is DockIcon profile)
                {
                    Margin = theme == 0 ? default : new Thickness(0, 9, 0, 4);
                    profile.Height = 60 + Margin.Top + Margin.Bottom;
                }
            }
            if(Child!=null && AnniversaryArt.IsTransport(Icon))Child.Opacity=0;
            if(Child!=null && Icon==53)Child.Opacity=AnniversaryTheme.Index==0?1:0;
            if(Icon==60 && AnniversaryTheme.Index==0)Clip=null;
            InvalidateMeasure();InvalidateVisual();if(Icon==60)Animate();
        }
        protected override Size MeasureOverride(Size available)
        {
            var original=base.MeasureOverride(available);
            return Icon==60 ? new Size(120,49) : original;
        }
        static readonly ImageSource[] hats = new ImageSource[4];
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            using var top=ornament.RenderOpen();
            // 日月与设置的模板已包含完整主题图案，无需再叠加装饰。
            if (AnniversaryArt.IsUtility(Icon)) return;
            int theme=AnniversaryTheme.Index;
            if(theme==0 && Icon!=60 && !AnniversaryArt.IsTransport(Icon))return;
            bool active=Active || (Icon!=54 && IsMouseOver);
            if(Icon==53)
            {
                if(hats[theme]==null)
                {
                    var name=new[]{"","bella","diana","eileen"}[theme];
                    var image=new System.Windows.Media.Imaging.BitmapImage();
                    image.BeginInit();
                    image.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth=192;
                    image.UriSource=new Uri("pack://application:,,,/kirakira.WPF;component/Resources/Playback/"+name+".png");
                    image.EndInit();
                    image.Freeze();
                    hats[theme]=image;
                }
                double x=theme==1 ? .565 : theme==2 ? .495 : .541;
                double y=theme==1 ? .733 : theme==2 ? .761 : .681;
                top.DrawImage(hats[theme],new Rect(ActualWidth/2-GlyphSize*x,ActualHeight/2-GlyphSize*y,GlyphSize,GlyphSize));
                return;
            }
            if(AnniversaryArt.IsTransport(Icon))
            {
                double size=AnniversaryArt.CanvasSize;
                top.DrawImage(AnniversaryArt.Get(theme,Icon,true,Active),
                    new Rect((ActualWidth-size)/2,(ActualHeight-size)/2,size,size));
                return;
            }
            var art=AnniversaryArt.Get(theme,Icon,MacTheme.IsDark,active);
            var width=Math.Min(ActualWidth,Icon==60?120:GlyphSize);
            var height=Math.Min(ActualHeight,Icon==60?49:GlyphSize);
            if(width<=0 || height<=0)return;
            if(!IsEnabled)top.PushOpacity(.46);
            // Use the actual client template as an alpha mask, including its holes,
            // rounded stroke caps and the four independent blades of the windmill.
            if(Icon!=60 && Child!=null && Child.RenderSize.Width>0 && Child.RenderSize.Height>0)
            {
                var bounds=new Rect(Child.RenderSize);
                var mask=new VisualBrush(Child) { ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=bounds, Stretch=Stretch.Fill, AutoLayoutContent=false };
                if (Icon == 3)
                {
                    // The fabric extends beyond the host. Keep its cutout on the original face.
                    mask.ViewportUnits = BrushMappingMode.Absolute;
                    mask.Viewport = bounds;
                }
                top.PushOpacityMask(mask);
                top.DrawImage(AnniversaryArt.Get(theme,Icon+100,MacTheme.IsDark,active),
                    Icon == 3 ? AnniversaryArt.ProfileFabric : bounds);
                if(AnniversaryArt.IsNavigation(Icon) && MacTheme.IsDark)
                    top.DrawRectangle(new SolidColorBrush(Color.FromArgb(96,255,255,255)),null,bounds);
                top.Pop();
            }
            if(AnniversaryArt.IsNavigation(Icon) && Icon != 3)
                width=height=(Icon==61?36:34)*AnniversaryArt.CanvasSize/48;
            top.DrawImage(art, Icon == 3 ? AnniversaryArt.ProfileBounds(theme)
                : new Rect((ActualWidth-width)/2,(ActualHeight-height)/2,width,height));
            if(!IsEnabled)top.Pop();
        }
    }
}
