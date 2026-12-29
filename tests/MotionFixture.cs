using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZapretDesktop;

// Offscreen only. Synthetic inputs on a preview shell, with no live settings or VPN calls.
internal static class MotionFixture
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    const BindingFlags Static=BindingFlags.Static|BindingFlags.NonPublic;
    static readonly Assembly AppAssembly=typeof(Shell).Assembly;
    static readonly List<Tuple<AnimationClock,double>> Clocks=new List<Tuple<AnimationClock,double>>();
    static Shell shell;
    static Button power;
    static FrameworkElement ring;
    static double time;
    static void Check(bool value,string label) { if (!value) throw new Exception(label); }
    static T Field<T>(string name) { return (T)typeof(Shell).GetField(name,Hidden).GetValue(shell); }
    static double Prop(string name) { return (double)ring.GetType().GetProperty(name,Hidden).GetValue(ring,null); }
    static double Rotation { get {return ((RotateTransform)ring.RenderTransform).Angle;} }
    static void Observe(AnimationClock clock)
    {
        Clocks.Add(Tuple.Create(clock,time));
        clock.Controller.Pause();
        clock.Controller.SeekAlignedToLastTick(TimeSpan.Zero,TimeSeekOrigin.BeginTime);
    }
    static void At(double seconds)
    {
        time=seconds;
        foreach (var item in Clocks.ToArray()) {
            double elapsed=Math.Max(0,time-item.Item2);
            item.Item1.Controller.SeekAlignedToLastTick(TimeSpan.FromTicks((long)Math.Round(elapsed*10000000)),TimeSeekOrigin.BeginTime);
        }
    }
    static void State(bool loading,bool active,string caption,string status)
    {
        typeof(Shell).GetMethod("PaintPower",Hidden).Invoke(shell,new object[]{loading,active,caption});
        power.IsEnabled=!loading;
        Field<TextBlock>("liveState").Text=status;
    }
    static void Press(bool pressed)
    {
        typeof(Shell).GetMethod("Respond",Static).Invoke(null,new object[]{power,pressed});
    }
    static double Periodic(double degrees) { return (degrees+1080+180)%360-180; }
    static void NewScreen()
    {
        Clocks.Clear();
        time=0;
        shell.Navigate("Home");
        shell.Window.UpdateLayout();
        shell.Window.Dispatcher.Invoke(DispatcherPriority.ContextIdle,new Action(()=>{}));
        power=Field<Button>("connect");
        ring=Field<FrameworkElement>("connectWave");
        Check(power.IsLoaded && power.IsVisible,"No live button");
    }

    static void Inspect(int rate)
    {
        NewScreen();
        State(true,false,"Подключаем…","Запуск VPN");
        double lastAngle=Rotation;
        double lastSpan=Prop("Span");
        double peak=0,step=0;
        int count=rate*6;
        for (int i=1;i<=count;i++) {
            At((double)i/rate);
            double angle=Rotation;
            double size=Prop("Span");
            double speed=Periodic(angle-lastAngle)*rate;
            Check(Math.Abs(speed-360/2.64)<.1,"Dropped step or discontinuity at "+i+" / "+rate+" Hz, speed "+speed);
            Check(size>=0 && size<=1 && (i<=rate*.36 || size>.24 && size<.53),"Invalid coverage");
            peak=Math.Max(peak,Math.Abs(speed-360/2.64));
            step=Math.Max(step,Math.Abs(lastSpan-size)); lastSpan=size; lastAngle=angle;
        }
        State(false,true,"Отключить","Включён только VPN");
        Check(Math.Abs(lastSpan-Prop("Span"))<.0001 && Math.Abs(Periodic(lastAngle-Rotation))<.001,"Arc jumped on success");
        for (int i=1;i<=rate;i++) {
            At(6+(double)i/rate);
            double size=Prop("Span");
            Check(size>=lastSpan-.00001 && size<=1.00001,"Nonmonotone ring completion");
            lastSpan=size;
        }
        double end=Rotation;
        At(8);
        Check(Prop("Span")==1 && Math.Abs(Periodic(end-Rotation))<.001,"Connected ring still moving");
        State(true,false,"Отключаем…","Завершаем сеанс");
        At(8.083);
        double cut=Prop("Span");
        State(false,false,"Подключить","Готов к запуску");
        Check(Math.Abs(Prop("Span")-cut)<.0001,"Jump on quick stop");
        At(8.7);
        Check(Prop("Span")<.0001,"Arc did not disappear");
        State(true,false,"Подключаем…","Запуск VPN");
        At(8.76); cut=Prop("Span");
        State(false,true,"Отключить","Включён только VPN");
        Check(Math.Abs(Prop("Span")-cut)<.0001,"Jump on quick start");
        At(9.4); Check(Prop("Span")==1,"Interrupted start did not settle");
        Console.WriteLine("PASS {0} Hz, {1} timestamps, wraps and interrupted transitions, max span delta {2:0.0000}, speed error {3:0.0000}",rate,count,step,peak);
    }

    static void CheckResume()
    {
        NewScreen();
        // Loading can begin at sign-in while the home page is hidden in the tray.
        var hero=(FrameworkElement)power.Parent;
        hero.Visibility=Visibility.Hidden;
        State(true,false,"Подключаем…","Запуск VPN");
        At(.4);
        hero.Visibility=Visibility.Visible;
        shell.Window.UpdateLayout();
        double start=Rotation;
        At(.65);
        Check(Math.Abs(Periodic(Rotation-start)-90/2.64)<.1,"Spinner frozen on first restore from tray");
        double span=Prop("Span"),phase=Prop("Phase");
        hero.Visibility=Visibility.Hidden;
        double pause=Rotation;
        At(1);
        Check(Math.Abs(Periodic(Rotation-pause))<.01,"Hidden spinner still rotating");
        hero.Visibility=Visibility.Visible;
        shell.Window.UpdateLayout();
        Check(Math.Abs(Periodic(Rotation-pause))<.01,"Rotation jumped after resume");
        Check(Math.Abs(Prop("Span")-span)<.00001 && Math.Abs(Math.Sin(Prop("Phase"))-Math.Sin(phase))<.00001,
            "Wave shape jumped after resume");
        At(1.25);
        Check(Math.Abs(Periodic(Rotation-pause)-90/2.64)<.1,"Rotation did not resume");
        State(false,true,"Отключить","Включён только VPN");
        At(2);
        Check(Prop("Span")==1,"Restored spinner did not form a ring");
        Console.WriteLine("PASS startup while hidden, pause, resume and completion");
    }

    static void CheckSessionClock()
    {
        NewScreen();
        At(.32);
        var label=Field<TextBlock>("sessionDuration");
        var state=typeof(Shell).GetMethod("ShowConnectionState",Hidden);
        Action<bool,bool,bool> update=(z,v,outside)=>state.Invoke(shell,new object[]{z,v,outside});
        Check(!label.IsVisible,"Unexpected idle time");
        update(false,false,true);
        Check(!label.IsVisible,"External process was timed");
        update(true,false,false);
        State(false,true,"Отключить","Zapret работает");
        At(.4); shell.Window.UpdateLayout();
        Check(label.IsVisible && label.Opacity>0 && label.Opacity<1,"No timer entrance");
        At(.7); shell.Window.UpdateLayout();
        var action=(ContentPresenter)power.Template.FindName("ActionText",power);
        var center=label.TranslatePoint(new Point(label.ActualWidth/2,label.ActualHeight/2),power);
        Check(power.IsAncestorOf(label) && !label.IsHitTestVisible && Math.Abs(center.X-power.ActualWidth/2)<1.1 &&
            center.Y>power.ActualHeight*.66 && center.Y<power.ActualHeight*.81 &&
            label.TranslatePoint(new Point(),power).Y>action.TranslatePoint(new Point(0,action.ActualHeight),power).Y,
            "Clock must be centered inside the button below the action");
        var watch=Field<Stopwatch>("connectionSession");
        Check(watch.IsRunning && label.Text.Length>=8,"No Zapret duration");
        label.Text="120:59:59"; shell.Window.UpdateLayout();
        double before=label.TranslatePoint(new Point(label.ActualWidth/2,label.ActualHeight/2),power).X;
        update(true,true,false);
        update(false,true,false);
        Check(watch.IsRunning && label.Text=="120:59:59" && Math.Abs(center.X-before)<1.1,"Session reset on partial health update");
        update(false,false,false);
        At(.72); update(false,true,false); At(1);
        Check(label.IsVisible && label.Opacity==1 && watch.IsRunning,"Interrupted hide lost the active timer");
        update(false,false,false); At(1.35);
        Check(!label.IsVisible && !watch.IsRunning && watch.Elapsed==TimeSpan.Zero,"Clock not cleared on stop");
        Console.WriteLine("PASS centered clock, idle, external, Zapret, VPN, partial session, long hours and interrupted fade");
    }

    static void Pump(int milliseconds)
    {
        var frame=new DispatcherFrame();
        var end=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(milliseconds)};
        end.Tick+=(s,e)=>frame.Continue=false;
        try { end.Start(); Dispatcher.PushFrame(frame); }
        finally { end.Stop(); }
    }

    static void SampleSessionTimer()
    {
        NewScreen();
        var state=typeof(Shell).GetMethod("ShowConnectionState",Hidden);
        var attach=typeof(Shell).GetMethod("AttachSessionTimer",Hidden);
        Action<bool> online=on=>state.Invoke(shell,new object[]{false,on,false});
        var label=Field<TextBlock>("sessionDuration");
        attach.Invoke(shell,new object[]{label});
        online(true);
        var tick=Field<DispatcherTimer>("sessionTick");
        var watch=Field<Stopwatch>("connectionSession");
        Check(label.IsVisible && tick.IsEnabled && watch.IsRunning,"Clock not scheduled for a visible connection");
        string start=label.Text;
        Pump(1150);
        Check(label.Text!=start && label.Text.Length>=8,"Real session second not rendered");
        shell.Window.Hide();
        Check(!tick.IsEnabled && watch.IsRunning,"Hiding the window should pause only the label");
        string paused=label.Text;
        Pump(1080);
        Check(!tick.IsEnabled && label.Text==paused,"Hidden timer redrew");
        shell.Window.Show(); shell.Window.UpdateLayout();
        Check(tick.IsEnabled && watch.ElapsedMilliseconds>=2000 && label.Text!=paused,"Lost time after tray restore");
        shell.Navigate("Settings");
        Check(!tick.IsEnabled,"Timer leaked outside the home page");
        online(false);
        Console.WriteLine("PASS live session seconds, hidden window, restore and page cleanup");
    }

    static void SampleDialogLifecycle()
    {
        foreach (var choice in new bool?[]{true,false,null}) {
            var dialog=(Window)typeof(Shell).GetMethod("ResetSurface",Hidden).Invoke(shell,null);
            Check(!dialog.ShowActivated && !dialog.ShowInTaskbar && dialog.Left<0,"Modal window not isolated");
            int attempts=0,closes=0;
            bool vetoed=false,animated=false;
            dialog.Closing+=(s,e)=>{ if (++attempts==1) e.Cancel=true; };
            dialog.Closed+=(s,e)=>closes++;
            var timeout=new DispatcherTimer {Interval=TimeSpan.FromSeconds(3)};
            bool expired=false;
            timeout.Tick+=(s,e)=>{ expired=true; dialog.Hide(); };
            dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                dialog.Close();
                vetoed=dialog.IsVisible && ((Border)dialog.Content).Child.IsHitTestVisible;
                if (!vetoed) return;
                if (choice.HasValue) dialog.DialogResult=choice;
                else dialog.Close();
                animated=dialog.IsVisible && !((Border)dialog.Content).Child.IsHitTestVisible;
                if (dialog.IsVisible) dialog.Close();
            }));
            timeout.Start();
            bool? returned=dialog.ShowDialog();
            timeout.Stop();
            Check(!expired && vetoed && animated && !dialog.IsVisible && attempts==2 && closes==1 &&
                returned==(choice ?? false),"Modal dismissal failed for "+choice+": "+returned+" veto "+vetoed+
                " animated "+animated+" attempts "+attempts+" closed "+closes+" timed out "+expired);
        }
        Console.WriteLine("PASS animated dialogs, cancellation guard, confirmation, cancel button, close and repeated dismiss");
    }

    static void CheckGestures()
    {
        NewScreen();
        shell.OpenStrategySheet();
        shell.Window.UpdateLayout();
        var sheet=Field<Border>("strategySheet");
        var y=(TranslateTransform)sheet.RenderTransform;
        double start=y.Y;
        At(.092);
        Check(y.Y>0 && y.Y<start,"Sheet did not slide up from the selector");
        double caught=y.Y+36;
        typeof(Shell).GetMethod("SetSheetOffset",Hidden).Invoke(shell,new object[]{caught});
        At(.164);
        Check(Math.Abs(caught-y.Y)<.01,"Old animation continued during gesture");
        typeof(Shell).GetMethod("SnapSheetOpen",Hidden).Invoke(shell,null);
        Check(Math.Abs(caught-y.Y)<.01,"Jump when gesture released");
        At(.75);
        Check(Math.Abs(y.Y)<.01,"Sheet did not settle");
        var header=(StackPanel)((Border)((DockPanel)sheet.Child).Children[0]).Child;
        var searchContainer=(Grid)header.Children[header.Children.Count-1];
        var search=(TextBox)((StackPanel)searchContainer.Children[0]).Children[1];
        var top=searchContainer.TranslatePoint(new Point(),shell.Window);
        search.Text="Finland";
        ChooseTab(0); shell.Window.UpdateLayout();
        Check(search.Text=="" && (top-searchContainer.TranslatePoint(new Point(),shell.Window)).Length<.5,"Jumping tabs or filter leaked from VPN");
        search.Text="general";
        ChooseTab(1); shell.Window.UpdateLayout();
        Check(search.Text=="Finland" && (top-searchContainer.TranslatePoint(new Point(),shell.Window)).Length<.5,"Server filter not restored or tab shifted");
        typeof(Shell).GetMethod("CloseStrategySheet",Hidden).Invoke(shell,null);
        At(.9); Check(y.Y>0 && y.Y<start,"Sheet did not glide down");
        At(1.3);
        shell.Navigate("Tests"); shell.Window.UpdateLayout();
        var nav=(TranslateTransform)((Border)shell.Window.FindName("NavSelection")).RenderTransform;
        var highlight=(Border)shell.Window.FindName("NavSelection");
        var layout=(Grid)shell.Window.FindName("PageLayout");
        double target=nav.X;
        Check(target>85 && target<100,"Navigation does not select destination on click");
        At(1.375);
        Check(Math.Abs(nav.X-target)<.01 && Math.Abs(nav.Y)<=2.5 && highlight.Opacity>.36 && highlight.Opacity<1,"Tab overshot destination");
        var matrix=layout.RenderTransform.Value;
        Check(matrix.OffsetX==0 && matrix.OffsetY>0 && matrix.OffsetY<=8 && layout.Opacity<1,"Missing or oversized page motion");
        shell.Navigate("Settings");
        Check(nav.X>250 && highlight.Opacity<1,"Quick navigation did not select target immediately");
        shell.Window.UpdateLayout();
        At(1.9); Check(nav.X>250 && highlight.Opacity==1 && layout.RenderTransform.Value.IsIdentity && layout.Opacity==1,"Navigation did not settle");
        var section=typeof(Shell).GetNestedType("SettingsTab",BindingFlags.NonPublic);
        Action<string> open=key=>{
            typeof(Shell).GetMethod("ShowSettings",Hidden).Invoke(shell,new object[]{Enum.Parse(section,key)});
            shell.Window.UpdateLayout();
            shell.Window.Dispatcher.Invoke(DispatcherPriority.ContextIdle,new Action(()=>{}));
        };
        Func<double> tab=()=>((TranslateTransform)((Border)Field<Grid>("settingsSegments").Children[1]).RenderTransform).X;
        open("Vpn");
        At(1.97);
        double mid=tab();
        Check(mid>205 && Field<Grid>("settingsSegments").Children[1].Opacity<1,"Expected a short fade on the selected settings tab");
        var settingsMatrix=Field<ScrollViewer>("settingsScroll").RenderTransform.Value;
        Check(settingsMatrix.OffsetX==0 && settingsMatrix.OffsetY>0 && settingsMatrix.OffsetY<=5,"Unexpected settings transition");
        open("Zapret");
        Check(tab()>90 && tab()<124,"Wrong settings destination on rapid input");
        At(2.4); Check(tab()>90 && tab()<124 && Field<Grid>("settingsSegments").Children[1].Opacity==1,"Settings fade did not finish");
        Console.WriteLine("PASS drag takeover, snap, slide down, steady search, short page motion and rapid tab selection");
        if (SystemParameters.WheelScrollLines!=0) CheckWheel();
    }

    static void CheckWheel()
    {
        var settings=Field<ScrollViewer>("settingsScroll");
        var viewport=(IScrollInfo)settings.Content;
        Check(settings.ScrollableHeight>80,"No scrollable settings");
        Action<int> wheel=delta=>{
            // Keyboard.Modifiers is global even for a synthetic offscreen wheel.
            // A real Ctrl/Shift key temporarily leaves scrolling to the editor.
            var wait=Stopwatch.StartNew();
            while (true) {
                bool modified=Keyboard.Modifiers!=ModifierKeys.None;
                var e=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){RoutedEvent=UIElement.PreviewMouseWheelEvent};
                settings.RaiseEvent(e);
                if (e.Handled) break;
                Check((modified || Keyboard.Modifiers!=ModifierKeys.None) && wait.ElapsedMilliseconds<5000,"Wheel did not reach viewer");
                System.Threading.Thread.Sleep(35);
            }
        };
        Action<double> seek=seconds=>{
            At(seconds);
            shell.Window.Dispatcher.Invoke(DispatcherPriority.ContextIdle,new Action(()=>{}));
            shell.Window.UpdateLayout();
        };
        wheel(-120);
        seek(2.46);
        double first=viewport.VerticalOffset;
        Check(first>0 && first<settings.ScrollableHeight,"No smooth wheel movement");
        wheel(-120); seek(2.51);
        double second=viewport.VerticalOffset;
        Check(second>first,"Consecutive ticks did not accumulate");
        wheel(120); seek(2.59);
        Check(viewport.VerticalOffset<second,"Wheel did not reverse");
        var down=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseDownEvent};
        settings.RaiseEvent(down);
        double handoff=viewport.VerticalOffset;
        seek(2.99); Check(Math.Abs(handoff-viewport.VerticalOffset)<1.001,"Wheel fought direct input");
        var editor=new TextBox();
        var outer=(ScrollViewer)AppAssembly.GetType("ZapretDesktop.MouseScrolling").GetMethod("CreateViewer",Static).Invoke(null,new object[]{editor});
        editor.Height=1800; outer.Width=320;outer.Height=400;
        outer.Measure(new Size(320,400)); outer.Arrange(new Rect(0,0,320,400)); outer.UpdateLayout();
        var inside=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=UIElement.PreviewMouseWheelEvent};
        editor.RaiseEvent(inside);
        Check(!inside.Handled && outer.VerticalOffset==0,"Wheel intercepted over editor");
        Console.WriteLine("PASS wheel accumulation, reversal, drag interruption and nested editor");
    }
    sealed class Document : FrameworkElement
    {
        public int Measures,Arranges;
        protected override Size MeasureOverride(Size size) { Measures++; return new Size(280,18000); }
        protected override Size ArrangeOverride(Size size) { Arranges++; return size; }
    }

    static void CheckWheelBursts()
    {
        var document=new Document();
        var viewer=(ScrollViewer)AppAssembly.GetType("ZapretDesktop.MouseScrolling").GetMethod("CreateViewer",Static).Invoke(null,new object[]{document});
        var scroll=(IScrollInfo)viewer.Content;
        var wheel=scroll.GetType().GetMethod("Wheel",Hidden);
        Action<int> input=delta=>wheel.Invoke(scroll,new object[]{delta});
        viewer.Width=320; viewer.Height=400;
        viewer.Measure(new Size(320,400)); viewer.Arrange(new Rect(0,0,320,400)); viewer.UpdateLayout();
        Check(scroll.ScrollOwner==viewer && scroll.ExtentHeight==18000 && scroll.ViewportHeight>0,"Scroll owner or document size");
        int lines=SystemParameters.WheelScrollLines;
        double unit=lines<0 ? scroll.ViewportHeight : Math.Min(scroll.ViewportHeight,lines*18.0);
        int layout=document.Arranges,measures=document.Measures;
        foreach (int rate in new[]{60,90,120,144,240}) {
            Clocks.Clear(); time=0;
            scroll.SetVerticalOffset(0);
            double previous=0,peak=0; int inputs=0;
            for (int i=0;i<rate*2;i++) {
                At((double)i/rate);
                if (time>=inputs*.05 && inputs<25) {
                    double before=scroll.VerticalOffset;
                    input(-120); inputs++;
                    Check(Math.Abs(scroll.VerticalOffset-before)<.001,"Wheel event jumped instantly");
                }
                viewer.UpdateLayout();
                double step=scroll.VerticalOffset-previous;
                Check(step>=-.00001 && scroll.VerticalOffset<=inputs*unit+.001,"Wheel moved the wrong way");
                if (time>.25 && time<1.20) Check(step>0,"Wheel paused during continuous movement");
                peak=Math.Max(peak,step);
                previous=scroll.VerticalOffset;
            }
            Check(Math.Abs(previous-25*unit)<.001,"Wheel distance changed at "+rate+" Hz");
            Check(peak*rate<unit*28,"Unusually large step at "+rate+" Hz");
        }
        // Uniform wheel input should result in close to uniform motion, including
        // a slower series of one notch every 6-7 frames at 60 Hz. Exclude the
        // natural acceleration at entry and deceleration after release.
        double low=1,high=1;
        foreach (int rate in new[]{60,90,120,144,180,240}) {
            foreach (int interval in new[]{50,67,83,100,117,125}) {
                int spacing=(int)Math.Round(rate*interval/1000.0);
                Clocks.Clear(); time=0;
                scroll.SetVerticalOffset(0);
                double previous=0;
                for (int i=0;i<rate*2;i++) {
                    At((double)i/rate);
                    if (i%spacing==0 && time<1.4) input(-120);
                    var current=scroll.VerticalOffset;
                    if (time>.3 && time<1.35) {
                        double ratio=(current-previous)*spacing/unit;
                        low=Math.Min(low,ratio); high=Math.Max(high,ratio);
                    }
                    previous=current;
                }
            }
        }
        Console.WriteLine("INFO repeated notches (50-125 ms, 60-240 Hz), steady speed range {0:P1} to {1:P1} of mean",low,high);
        Check(low>.84 && high<1.16,"Wheel speed fluctuates on regularly spaced notches");
        Check(document.Arranges==layout && document.Measures==measures,"Document layout ran during scroll");
        scroll.SetVerticalOffset(0); input(-15); At(2.01); input(-15); At(2.02); input(-90);
        At(2.25); Check(Math.Abs(scroll.VerticalOffset-unit)<.001,"High resolution wheel lost partial deltas");
        scroll.SetVerticalOffset(1); input(120); At(2.6); Check(scroll.VerticalOffset==0,"Top overscroll");
        scroll.SetVerticalOffset(scroll.ExtentHeight-scroll.ViewportHeight-1); input(-120); At(2.9);
        Check(scroll.VerticalOffset==scroll.ExtentHeight-scroll.ViewportHeight,"Bottom overscroll");
        scroll.SetVerticalOffset(0);
        input(-120); At(2.93); scroll.PageDown(); double page=scroll.VerticalOffset;
        At(3.3); Check(scroll.VerticalOffset==page && page>=scroll.ViewportHeight,"PageDown did not take over");
        Console.WriteLine("PASS 25 repeated notches at 60/90/120/144/240 Hz, exact distances, zero extra document layouts, fractional input, edges and paging");
    }

    static void SampleWheelPlayback()
    {
        if (SystemParameters.WheelScrollLines==0) return;
        shell.Navigate("Settings");
        shell.Window.UpdateLayout();
        var viewer=Field<ScrollViewer>("settingsScroll");
        var scroll=(IScrollInfo)viewer.Content;
        int lines=SystemParameters.WheelScrollLines;
        double unit=lines<0 ? scroll.ViewportHeight : Math.Min(scroll.ViewportHeight,lines*18.0);
        double expected=Math.Min(scroll.ExtentHeight-scroll.ViewportHeight,unit);
        var frame=new DispatcherFrame();
        int moving=0;
        double last=0;
        EventHandler rendering=(s,e)=>{
            double position=scroll.VerticalOffset;
            if (position>last && position<expected) moving++;
            last=position;
        };
        var finish=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(600)};
        finish.Tick+=(s,e)=>frame.Continue=false;
        CompositionTarget.Rendering+=rendering;
        try { scroll.MouseWheelDown(); finish.Start(); Dispatcher.PushFrame(frame); }
        finally { finish.Stop(); CompositionTarget.Rendering-=rendering; }
        shell.Window.UpdateLayout();
        Check(expected>0 && Math.Abs(scroll.VerticalOffset-expected)<.01 && Math.Abs(viewer.VerticalOffset-expected)<.01,
            "Live wheel failed to settle: "+scroll.VerticalOffset+" / "+viewer.VerticalOffset+" expected "+expected);
        // A manually subscribed rendering callback can mask an idle clock bug.
        // Repeat without one, just as on a stationary settings page.
        scroll.MouseWheelUp();
        Pump(420);
        Check(scroll.VerticalOffset==0 && viewer.VerticalOffset==0,"Wheel needed an external rendering listener");
        Console.WriteLine("PASS live wheel, {0} intermediate render samples, offset {1:F2} and idle return",moving,expected);
    }

    static void SamplePlayback()
    {
        NewScreen();
        State(true,false,"Подключаем…","Запуск VPN");
        var watch=Stopwatch.StartNew();
        var times=new List<double>();
        var frame=new DispatcherFrame();
        int frozen=0; double previousAngle=-1000,previousTime=-1;
        EventHandler rendering=(s,e)=>{
            var now=((RenderingEventArgs)e).RenderingTime.TotalMilliseconds;
            if (watch.ElapsedMilliseconds<250 || previousTime==now) return;
            if (previousTime>=0) {
                times.Add(now-previousTime);
                if (Math.Abs(Periodic(Rotation-previousAngle))<.000001) frozen++;
            }
            previousAngle=Rotation; previousTime=now;
        };
        var finish=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(3.75)};
        finish.Tick+=(s,e)=>frame.Continue=false;
        CompositionTarget.Rendering+=rendering;
        try { finish.Start(); Dispatcher.PushFrame(frame); }
        finally { finish.Stop(); CompositionTarget.Rendering-=rendering; }
        if (times.Count>0) {
            double total=0; foreach (double dt in times) total+=dt;
            times.Sort();
            Console.WriteLine("INFO live WPF rendering callbacks: {0} frames; {1:F1}/s; median {2:F2} ms; p95 {3:F2} ms; max {4:F2} ms; stationary frames {5}.",
                times.Count,1000*times.Count/total,times[times.Count/2],times[(int)(.95*times.Count)],times[times.Count-1],frozen);
            Check(frozen<times.Count/4,"Repeated stationary frames in live playback");
        } else Console.WriteLine("INFO offscreen composition not available in this session.");
        State(false,true,"Отключить","Включён только VPN");
    }

    static void ChooseTab(int index)
    {
        var sheet=Field<Border>("strategySheet");
        var header=(StackPanel)((Border)((DockPanel)sheet.Child).Children[0]).Child;
        var controls=(StackPanel)((Grid)header.Children[header.Children.Count-1]).Children[0];
        var tabs=(Grid)controls.Children[0];
        ((Button)tabs.Children[2+index]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static IScrollInfo SheetScroll()
    {
        var panel=(DockPanel)Field<Border>("strategySheet").Child;
        return (IScrollInfo)((ScrollViewer)panel.Children[1]).Content;
    }
    static Border DemoCard()
    {
        var scroll=SheetScroll();
        var rows=(StackPanel)scroll.GetType().GetProperty("Body",Hidden).GetValue(scroll,null);
        return rows.Children.OfType<Border>().Where(b=>b.Child is Grid).ElementAt(1);
    }
    static void Render(string encoder,string output)
    {
        NewScreen();
        At(1);
        var view=(FrameworkElement)shell.Window.Content;
        int w=(int)Math.Round(view.ActualWidth)*2,h=(int)Math.Round(view.ActualHeight)*2;
        byte[] frame=new byte[w*h*4];
        string args="-v error -f rawvideo -pixel_format bgra -video_size "+w+"x"+h+
            " -framerate 60 -i pipe:0 -an -c:v libx264 -preset veryfast -crf 15 -pix_fmt yuv420p -movflags +faststart -y \""+output+"\"";
        var info=new ProcessStartInfo(encoder,args) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
        if (Console.InputEncoding.CodePage==65001) Console.InputEncoding=new System.Text.UTF8Encoding(false);
        using (var enc=Process.Start(info)) {
            using (var stream=enc.StandardInput.BaseStream) {
                Window dialog=null;
                const int frames=1260;
                for (int i=0;i<frames;i++) {
                    At(1+i/60.0);
                    if (i==21 || i==305) Press(true);
                    if (i==28 || i==312) Press(false);
                    if (i==28) State(true,false,"Подключаем…","Запуск VPN");
                    if (i==172) {
                        typeof(Shell).GetMethod("ShowConnectionState",Hidden).Invoke(shell,new object[]{false,true,false});
                        State(false,true,"Отключить","Включён только VPN");
                        Field<TextBlock>("vpnHome").Text="Trojan · VPN включён · 39 мс";
                        Field<TextBlock>("vpnHome").Foreground=(Brush)shell.Window.FindResource("AccentBrush");
                    }
                    if (i>=172 && i<312) Field<TextBlock>("sessionDuration").Text="00:00:0"+((i-172)/60);
                    if (i==312) {
                        typeof(Shell).GetMethod("ShowConnectionState",Hidden).Invoke(shell,new object[]{false,false,false});
                        State(true,true,"Отключаем…","Завершаем сеанс");
                    }
                    if (i==347) {
                        State(false,false,"Подключить","Готов к запуску");
                        Field<TextBlock>("vpnHome").Text="Trojan · VPN выключен · 39 мс";
                        Field<TextBlock>("vpnHome").Foreground=(Brush)shell.Window.FindResource("Muted");
                    }
                    if (i==374) typeof(Shell).GetMethod("PreviewMode",Hidden).Invoke(shell,new object[]{"Both"});
                    if (i==415) shell.OpenStrategySheet();
                    if (i>=465 && i<=514 && (i-465)%7==0) SheetScroll().MouseWheelDown();
                    if (i==547 && SystemParameters.WheelScrollLines!=0) Check(SheetScroll().VerticalOffset>0,"Strategy list did not move");
                    if (i>=566 && i<=615 && (i-566)%7==0) SheetScroll().MouseWheelUp();
                    if (i==650) Check(SheetScroll().VerticalOffset<.01,"Strategy list missed its original position");
                    if (i==657 || i==717) DemoCard().RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){
                        RoutedEvent=i==657 ? UIElement.MouseEnterEvent : UIElement.MouseLeaveEvent});
                    if (i==672 || i==698) {
                        var grid=(Grid)DemoCard().Child;
                        ((Button)grid.Children[i==672 ? 2 : 1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    if (i==752) ChooseTab(1);
                    if (i==837) typeof(Shell).GetMethod("CloseStrategySheet",Hidden).Invoke(shell,null);
                    if (i==881) shell.Navigate("Settings");
                    if (i==940) {
                        var section=typeof(Shell).GetNestedType("SettingsTab",BindingFlags.NonPublic);
                        typeof(Shell).GetMethod("ShowSettings",Hidden).Invoke(shell,new object[]{Enum.Parse(section,"Zapret")});
                    }
                    if (i==1000) shell.Navigate("Strategies");
                    if (i==1065) {
                        dialog=(Window)typeof(Shell).GetMethod("EditorStrategyPicker",Hidden).Invoke(shell,
                            new object[]{Field<Strategy>("selected"),(Action<Strategy>)(s=>{})});
                        Check(!dialog.ShowActivated && !dialog.ShowInTaskbar && dialog.Left<0,"Dialog is not isolated");
                        dialog.Show();
                        dialog.Dispatcher.Invoke(DispatcherPriority.Loaded,new Action(()=>{}));
                        dialog.UpdateLayout();
                        view=(FrameworkElement)dialog.Content;
                    }
                    if (i==1140) dialog.Close();
                    if (i==1148) {
                        dialog.Dispatcher.Invoke(DispatcherPriority.ContextIdle,new Action(()=>{}));
                        Check(!dialog.IsVisible,"Exit animation did not close the picker");
                        dialog=null;
                        view=(FrameworkElement)shell.Window.Content;
                    }
                    if (i==1190) shell.Navigate("Home");
                    shell.Window.UpdateLayout();
                    if (dialog!=null) dialog.UpdateLayout();
                    Check(Math.Round(view.ActualWidth)*2==w && Math.Round(view.ActualHeight)*2==h,"Inconsistent demo content size");
                    var image=new RenderTargetBitmap(w,h,192,192,PixelFormats.Pbgra32);
                    image.Render(view); image.CopyPixels(frame,w*4,0);
                    stream.Write(frame,0,frame.Length);
                }
            }
            enc.WaitForExit();
            Check(enc.ExitCode==0,"Encoder failed");
        }
        Console.WriteLine("PASS 1260 WPF frames at 60 fps, {0}x{1}",w,h);
    }

    [STAThread] public static int Main(string[] args)
    {
        try {
            var app=new Application();
            AppAssembly.GetType("ZapretDesktop.ApplicationPaths").GetField("DataDirectory").SetValue(null,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"motion-data"));
            shell=new Shell(true);
            shell.Window.ShowInTaskbar=false;
            shell.Window.Left=-20000;
            shell.Window.Top=0;
            shell.Window.WindowStartupLocation=WindowStartupLocation.Manual;
            shell.Window.ShowActivated=false;
            shell.Window.Show();
            shell.Window.Dispatcher.Invoke(DispatcherPriority.Loaded,new Action(()=>{}));
            shell.PreviewVpn(true);
            shell.Navigate("Home"); shell.Window.UpdateLayout(); typeof(Shell).GetMethod("PreviewMode",Hidden).Invoke(shell,new object[]{"Vpn"});
            if (!SystemParameters.ClientAreaAnimation) {
                shell.PreviewConnecting(); shell.PreviewActiveButton();
                Console.WriteLine("PASS reduced motion, system animations disabled");
                return 0;
            }
            var observe=AppAssembly.GetType("ZapretDesktop.MotionClocks").GetProperty("Observe",Static);
            observe.SetValue(null,(Action<AnimationClock>)(clock=>{}),null);
            SamplePlayback();
            SampleWheelPlayback();
            SampleDialogLifecycle();
            SampleSessionTimer();
            observe.SetValue(null,(Action<AnimationClock>)Observe,null);
            try {
                foreach (int rate in new[]{60,90,120,144,165,180,240}) Inspect(rate);
                CheckResume();
                CheckSessionClock();
                CheckGestures();
                if (SystemParameters.WheelScrollLines!=0) CheckWheelBursts();
                if (args.Length==2) Render(args[0],args[1]);
            } finally { observe.SetValue(null,null,null); }
            shell.Window.Close(); app.Shutdown();
            return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
    }
}
