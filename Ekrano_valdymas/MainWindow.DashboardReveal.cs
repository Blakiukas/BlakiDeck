using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace Ekrano_valdymas;

public partial class MainWindow
{
    private readonly TranslateTransform dashboardRevealTranslation = new();
    private RectangleGeometry? dashboardRevealClip;
    private EventHandler? dashboardRevealStart;
    private bool dashboardRevealRegion;
    private Window? dashboardRevealCover;
    private double dashboardRevealProgress=1;
    private bool? compactTransitionTarget;
    private Image? moduleTransitionImage;
    private string? moduleSnapshotKey;
    private System.Windows.Threading.DispatcherOperation? moduleSnapshotPreparation;
    private bool showingModuleSnapshot;

    private string ModuleSnapshotKey => $"{widgetsGrid.RenderSize}|{ActualWidth}|{VisualTreeHelper.GetDpi(this).DpiScaleX}|{CommonMetal.FinishName}|{CommonMetal.NoSkin}|{activeDashboardLayoutTab}|{string.Join(',',selectedModules)}";
    private void QueueModuleSnapshot()
    {
        if(!IsLoaded || musicConsoleEnabled || compactTransitionTarget.HasValue || moduleSnapshotPreparation!=null || widgetsGrid.ActualHeight<=0 || moduleSnapshotKey==ModuleSnapshotKey)return;
        moduleSnapshotPreparation=Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>
        {
            moduleSnapshotPreparation=null;
            if(!IsLoaded || musicConsoleEnabled || compactTransitionTarget.HasValue)return;
            CaptureModuleSnapshot();
        }));
    }
    private void CaptureModuleSnapshot()
    {
        if(widgetsGrid.Parent is not Grid parent || widgetsGrid.ActualWidth<=0 || widgetsGrid.ActualHeight<=0)return;
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX*ActualWidth/1920;
        if(scale<=0)return;
        double opacity=widgetsGrid.Opacity;
        try
        {
            widgetsGrid.Opacity=1;
            CommonMetal.RefreshVisibleTree(widgetsGrid);
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(widgetsGrid.ActualWidth*scale),
                (int)Math.Ceiling(widgetsGrid.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            // A relative VisualBrush normalizes the arranged visual's content
            // bounds; no parent row offset belongs in the saved module image.
            var visual=new DrawingVisual();
            using(var drawing=visual.RenderOpen())
                drawing.DrawRectangle(new VisualBrush(widgetsGrid){Stretch=Stretch.Fill},null,
                    new Rect(0,0,widgetsGrid.ActualWidth,widgetsGrid.ActualHeight));
            bitmap.Render(visual);bitmap.Freeze();
            if(moduleTransitionImage==null)
            {
                moduleTransitionImage=new Image{IsHitTestVisible=false,Visibility=Visibility.Hidden,Stretch=Stretch.Fill,VerticalAlignment=VerticalAlignment.Top};
                Grid.SetRow(moduleTransitionImage,2);parent.Children.Add(moduleTransitionImage);
            }
            moduleTransitionImage.Source=bitmap;
            moduleSnapshotKey=ModuleSnapshotKey;
        }
        finally{widgetsGrid.Opacity=opacity;}
    }
    private void ShowModuleSnapshot(bool expanding)
    {
        if(musicConsoleEnabled)return;
        // Both directions use the prepared surface. A synchronous readback on
        // collapse would merely move the first-use pause onto the other button.
        if(moduleTransitionImage?.Source==null || musicConsoleEnabled)return;
        moduleTransitionImage.Height=widgetsGrid.Height;
        moduleTransitionImage.Margin=widgetsGrid.Margin;
        CommonMetal.SetRetainPreparedSurface(widgetsGrid,true);
        widgetsGrid.Opacity=0;
        moduleTransitionImage.Visibility=Visibility.Visible;
        showingModuleSnapshot=true;
    }
    private void PreserveCompactFrame()
    {
        var dpi=VisualTreeHelper.GetDpi(this);
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(this);bitmap.Freeze();
        if(!GetWindowRect(new WindowInteropHelper(this).Handle,out NativeRect rect))return;
        dashboardRevealCover=new Window { Owner=this,ShowInTaskbar=false,ShowActivated=false,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Background=Brushes.Transparent,IsHitTestVisible=false,Width=ActualWidth,Height=ActualHeight,Left=Left,Top=Top,Content=new Image{Source=bitmap,Stretch=Stretch.Fill} };
        dashboardRevealCover.Show();
        SetWindowPos(new WindowInteropHelper(dashboardRevealCover).Handle,IntPtr.Zero,rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top,SwpNoActivate);
    }
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window,IntPtr region,bool redraw);
    [DllImport("gdi32.dll",EntryPoint="DeleteObject")] private static extern bool DeleteRevealRegion(IntPtr region);

    private void StopDashboardReveal()
    {
        if(dashboardRevealStart!=null)CompositionTarget.Rendering-=dashboardRevealStart;
        dashboardRevealStart=null;
        if(showingModuleSnapshot)
        {
            moduleTransitionImage!.Visibility=Visibility.Hidden;
            showingModuleSnapshot=false;
            widgetsGrid.Opacity=isCompact?0:1;
            CommonMetal.SetRetainPreparedSurface(widgetsGrid,isCompact&&!musicConsoleEnabled);
        }
        dashboardRevealCover?.Close();dashboardRevealCover=null;
        dashboardRevealTranslation.Y=0;
        if(ReferenceEquals(dashboardCanvas.Clip,dashboardRevealClip))dashboardCanvas.Clip=null;
        dashboardRevealClip=null;
        if(ReferenceEquals(dashboardCanvas.RenderTransform,dashboardRevealTranslation))
            dashboardCanvas.RenderTransform=Transform.Identity;
        if(dashboardRevealRegion)SetWindowRgn(new WindowInteropHelper(this).Handle,IntPtr.Zero,true);
        dashboardRevealRegion=false;
    }

    // Keep the native window's old compact surface from flashing at the top
    // during resize; reveal rigid content without resizing the Viewbox per frame.
    private void RevealDashboard(long version,Action? completed,NativeRect bounds,bool expanding=true,double startProgress=0)
    {
        double width=dashboardCanvas.Width,height=dashboardCanvas.Height;
        double rail=Math.Min(CompactCanvasHeight,height);
        if(width<=0||height<=rail){completed?.Invoke();return;}
        var clip=new RectangleGeometry(new Rect(0,0,width,rail));
        dashboardRevealClip=clip;
        dashboardCanvas.Clip=clip;
        dashboardCanvas.RenderTransform=dashboardRevealTranslation;
        double offset=compactDockEdge==DockEdge.Bottom?height-rail:0;
        int pixelWidth=bounds.Right-bounds.Left,pixelHeight=bounds.Bottom-bounds.Top;
        void Frame(double progress)
        {
            dashboardRevealProgress=progress;
            double exposed=rail+(height-rail)*progress;
            dashboardRevealTranslation.Y=offset*(1-progress);
            clip.Rect=new Rect(0,0,width,exposed);
            if(progress>0 || !expanding)return;
            int visible=(int)Math.Ceiling(pixelHeight*exposed/height);
            var region=CreateRectRgn(0,compactDockEdge==DockEdge.Bottom?pixelHeight-visible:0,pixelWidth,
                compactDockEdge==DockEdge.Bottom?pixelHeight:visible);
            if(SetWindowRgn(new WindowInteropHelper(this).Handle,region,true)==0)DeleteRevealRegion(region);
            else dashboardRevealRegion=true;
        }
        Frame(startProgress);
        ShowModuleSnapshot(expanding);
        TimeSpan? previous=null;
        Action<double>? pageTransition=null;
        double elapsed=0;
        dashboardRevealStart=(_,args)=>
        {
            if(version!=compactTransitionVersion)return;
            var now=((RenderingEventArgs)args).RenderingTime;
            if(!previous.HasValue)
            {
                pageTransition=UpdateWebPageLayout(true);
            }
            // Layout/skin preparation may block a frame. Do not skip half of
            // the visible transition when that happens.
            if(previous.HasValue)elapsed+=Math.Clamp((now-previous.Value).TotalMilliseconds,0,25);
            previous=now;
            if(elapsed>=25)
            {
                dashboardRevealCover?.Close();dashboardRevealCover=null;
                if(dashboardRevealRegion)SetWindowRgn(new WindowInteropHelper(this).Handle,IntPtr.Zero,true);
                dashboardRevealRegion=false;
            }
            double t=Math.Min(1,elapsed/420);
            double eased=(1-Math.Cos(Math.PI*t))/2;
            Frame(startProgress+((expanding?1d:0d)-startProgress)*eased);
            pageTransition?.Invoke(eased);
            if(t>=1){StopDashboardReveal();compactTransitionTarget=null;completed?.Invoke();UpdateWebPageLayout();}
        };
        CompositionTarget.Rendering+=dashboardRevealStart;
    }
}
