using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace kirakira.WPF
{
    internal sealed class ReturnToTop : Adorner
    {
        private readonly Button button;
        private ReturnToTop(ScrollViewer viewer) : base(viewer)
        {
            button=new Button {Width=40,Height=40,Padding=new Thickness(0),FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Content="\uE74A",ToolTip="\u56de\u5230\u9876\u90e8",Cursor=System.Windows.Input.Cursors.Hand};
            button.SetResourceReference(StyleProperty,"ClientFloat");
            button.Click+=(_,__)=>viewer.ScrollToTop();
            AddVisualChild(button);
            AddLogicalChild(button);
        }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => button;
        protected override Size MeasureOverride(Size constraint)
        {
            button.Measure(new Size(48,48));
            return AdornedElement.RenderSize;
        }
        protected override Size ArrangeOverride(Size size)
        {
            button.Arrange(new Rect(Math.Max(0,size.Width-(AdornedElement is ScrollViewer {Tag:"AccountList"}?42:56)),Math.Max(0,size.Height-(AdornedElement is ScrollViewer {Tag:"AccountList"}?128:62)),40,48));
            return size;
        }

        private static void HorizontalWheel(object sender,System.Windows.Input.MouseWheelEventArgs e)
        {
            var viewer=(ScrollViewer)sender;
            if(viewer.ScrollableWidth<=0 || viewer.ScrollableHeight>0 || viewer.TemplatedParent is TextBoxBase)return;
            viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset-e.Delta);
            e.Handled=true;
        }

        internal static void Register()
        {
            EventManager.RegisterClassHandler(typeof(ScrollViewer),LoadedEvent,new RoutedEventHandler((sender,e)=>{
                var viewer=(ScrollViewer)sender;
                if(viewer.VerticalScrollBarVisibility!=ScrollBarVisibility.Disabled)
                    viewer.SetCurrentValue(ScrollViewer.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Hidden);
                if(viewer.HorizontalScrollBarVisibility!=ScrollBarVisibility.Disabled)
                    viewer.SetCurrentValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Hidden);
                viewer.PreviewMouseWheel-=HorizontalWheel;
                viewer.PreviewMouseWheel+=HorizontalWheel;
                if(viewer.TemplatedParent is TextBoxBase || viewer.TemplatedParent is ComboBox ||
                    viewer.TemplatedParent is PasswordBox || viewer.Tag as string=="OwnTopButton")return;
                var layer=AdornerLayer.GetAdornerLayer(viewer);
                if(layer==null)return;
                ReturnToTop top=null;
                void Update()
                {
                    bool show=viewer.ActualHeight>=140 && viewer.ActualWidth>=120 &&
                        viewer.VerticalOffset>0 && viewer.VerticalOffset>=Math.Min(viewer.ScrollableHeight,viewer.ViewportHeight*.55);
                    if(show && top==null) {top=new ReturnToTop(viewer);layer.Add(top);}
                    if(top!=null)top.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                }
                void Scrolled(object s,ScrollChangedEventArgs args){if(args.OriginalSource==viewer)Update();}
                void Unload(object s,RoutedEventArgs args){
                    viewer.ScrollChanged-=Scrolled; viewer.Unloaded-=Unload;
                    if(top!=null)layer.Remove(top);
                }
                viewer.ScrollChanged+=Scrolled;
                viewer.Unloaded+=Unload;
                Update();
            }));
        }
    }
}