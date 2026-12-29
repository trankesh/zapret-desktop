using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZapretDesktop
{
    // The preview harness can inspect and seek the same clocks at fixed frame
    // times. The desktop uses ordinary independently animated WPF properties.
    internal static class MotionClocks
    {
        internal static Action<AnimationClock> Observe { get; set; }
        internal static void Play(this IAnimatable target,DependencyProperty property,AnimationTimeline timeline)
        {
            if (timeline==null || Observe==null) { target.BeginAnimation(property,timeline); return; }
            var clock=timeline.CreateClock();
            target.ApplyAnimationClock(property,clock);
            Observe(clock);
        }
    }

    // Animate the rendered surface, never the hit rectangle or neighbouring controls.
    internal sealed class CornerMotion : AnimationTimeline
    {
        internal double StartRadius, EndRadius;
        public override Type TargetPropertyType { get { return typeof(CornerRadius); } }
        protected override Freezable CreateInstanceCore() { return new CornerMotion {StartRadius=StartRadius,EndRadius=EndRadius}; }
        public override object GetCurrentValue(object origin,object destination,AnimationClock clock)
        {
            double t=1-(clock.CurrentProgress ?? 1);
            return new CornerRadius(EndRadius+(StartRadius-EndRadius)*t*t*t);
        }
    }

    // A modal close must preserve DialogResult and any veto (for example
    // while Windows is applying DNS settings). Run handlers once, then let
    // WPF perform the real close as soon as the short exit animation ends.
    internal sealed class SurfaceWindow : Window
    {
        internal Func<bool> AllowMotion;
        internal FrameworkElement Body;
        bool leaving,finishing,closed;
        bool? result;
        System.Windows.Threading.DispatcherTimer fallback;
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (finishing) return;
            if (leaving) { e.Cancel=true; return; }
            base.OnClosing(e);
            if (e.Cancel || Body==null || !IsVisible || !IsLoaded || Dispatcher.HasShutdownStarted ||
                AllowMotion==null || !AllowMotion()) return;
            leaving=true; e.Cancel=true; result=DialogResult;
            Body.IsHitTestVisible=false;
            PreviewKeyDown+=(s,key)=>key.Handled=true;
            var shift=Body.RenderTransform as TranslateTransform;
            if (shift==null || shift.IsFrozen) Body.RenderTransform=shift=new TranslateTransform();
            double y=shift.Y,alpha=Body.Opacity;
            shift.Y=8;
            Body.Opacity=.16;
            var exit=new DoubleAnimation(alpha,.16,TimeSpan.FromMilliseconds(115)) {
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseIn},FillBehavior=FillBehavior.Stop
            };
            exit.Completed+=(s,args)=>Dispatcher.BeginInvoke(new Action(Finish));
            // Never strand a dialog if composition stops (e.g. a locked session).
            fallback=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(260)};
            fallback.Tick+=(s,args)=>Finish();
            fallback.Start();
            shift.Play(TranslateTransform.YProperty,new DoubleAnimation(y,8,exit.Duration) {
                EasingFunction=exit.EasingFunction,FillBehavior=FillBehavior.Stop
            });
            Body.Play(UIElement.OpacityProperty,exit);
        }
        void Finish()
        {
            if (finishing || closed) return;
            finishing=true;
            if (fallback!=null) fallback.Stop();
            if (result.HasValue && DialogResult!=result) DialogResult=result;
            else Close();
        }
        protected override void OnClosed(EventArgs e)
        {
            closed=true;
            if (fallback!=null) fallback.Stop();
            base.OnClosed(e);
        }
    }

    public sealed partial class Shell
    {
        bool Motion { get { return (!preview || MotionClocks.Observe!=null) && SystemParameters.ClientAreaAnimation; } }
        static DoubleAnimation Glide(double from,double to,int duration,bool settle)
        {
            IEasingFunction curve=settle ? (IEasingFunction)new BackEase {Amplitude=.22,EasingMode=EasingMode.EaseOut} :
                new CubicEase {EasingMode=EasingMode.EaseOut};
            return new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(duration)) {EasingFunction=curve,FillBehavior=FillBehavior.Stop};
        }
        static DoubleAnimationUsingKeyFrames Travel(double from,double to,int milliseconds,bool leaving=false)
        {
            var motion=new DoubleAnimationUsingKeyFrames {FillBehavior=FillBehavior.Stop};
            motion.KeyFrames.Add(new LinearDoubleKeyFrame(from,TimeSpan.Zero));
            var curve=leaving ? new KeySpline(.32,0,.58,1) : new KeySpline(.21,.025,.12,1);
            motion.KeyFrames.Add(new SplineDoubleKeyFrame(to,TimeSpan.FromMilliseconds(milliseconds),curve));
            return motion;
        }
        // Change the selected segment immediately, then let the highlight
        // settle within that segment. Distant targets never sweep past others.
        static void SettleMark(FrameworkElement mark)
        {
            var offset=(TranslateTransform)mark.RenderTransform;
            mark.Play(UIElement.OpacityProperty,Glide(.48,1,165,false));
            offset.Play(TranslateTransform.YProperty,Glide(2.5,0,205,true));
            var shape=mark as Border;
            if (shape!=null) {
                var radius=(CornerRadius)shape.GetAnimationBaseValue(Border.CornerRadiusProperty);
                shape.Play(Border.CornerRadiusProperty,new CornerMotion {
                    StartRadius=radius.TopLeft+5,EndRadius=radius.TopLeft,
                    Duration=TimeSpan.FromMilliseconds(205),FillBehavior=FillBehavior.Stop
                });
            }
        }
        static void MarkTab(FrameworkElement mark,double destination,bool animate)
        {
            var offset=(TranslateTransform)mark.RenderTransform;
            if (Math.Abs(offset.X-destination)<.1) return;
            offset.X=destination;
            if (animate) SettleMark(mark);
        }
        void TabFade(UIElement content)
        {
            Enter(content,5,185);
        }
        void Enter(UIElement content,double distance,int duration)
        {
            if (!Motion) return;
            var shift=new TranslateTransform();
            content.RenderTransform=shift;
            shift.Play(TranslateTransform.YProperty,Travel(distance,0,duration));
            content.Play(UIElement.OpacityProperty,Glide(.56,1,duration-25,false));
        }
        void EnterPage(bool back)
        {
            if (!Motion) return;
            double distance=back ? -6 : 8;
            Enter(Find<Grid>("PageLayout"),distance,225);
            var brand=Find<Grid>("HeaderBar");
            if (brand.Visibility==Visibility.Visible) Enter(brand,distance,225);
        }

        static void Respond(Button button,bool down)
        {
            if (!button.IsLoaded || button.Template==null || !SystemParameters.ClientAreaAnimation) return;
            var shape=button.Template.FindName("Shape",button) as Border;
            bool circle=shape==null;
            if (circle) shape=button.Template.FindName("Hero",button) as Border;
            if (shape==null) return;
            FrameworkElement targetSurface=shape;
            if (circle && button.Parent is Grid) targetSurface=(Grid)button.Parent;
            var scale=targetSurface.RenderTransform as ScaleTransform;
            if (scale==null || scale.IsFrozen) {
                targetSurface.RenderTransformOrigin=new Point(.5,.5);
                targetSurface.RenderTransform=scale=new ScaleTransform();
            }
            double start=scale.ScaleX,end=down ? circle ? .965 : .975 : 1;
            scale.ScaleX=scale.ScaleY=end;
            scale.Play(ScaleTransform.ScaleXProperty,Glide(start,end,down ? 100 : 285,!down));
            scale.Play(ScaleTransform.ScaleYProperty,Glide(start,end,down ? 100 : 285,!down));
            if (circle) return;
            foreach (var target in new[]{shape,button.Template.FindName("State",button) as Border}) {
                if (target==null) continue;
                double before=target.CornerRadius.TopLeft;
                target.CornerRadius=new CornerRadius(down ? 7 : 12);
                target.Play(Border.CornerRadiusProperty,new CornerMotion {
                    StartRadius=before,EndRadius=down ? 7 : 12,Duration=TimeSpan.FromMilliseconds(down ? 100 : 255),FillBehavior=FillBehavior.Stop
                });
            }
        }
        static void HookPress(Button b)
        {
            b.PreviewMouseLeftButtonDown+=(s,e)=>Respond(b,true);
            b.LostMouseCapture+=(s,e)=>Respond(b,false);
            b.PreviewKeyDown+=(s,e)=>{ if (e.Key==Key.Space && !e.IsRepeat) Respond(b,true); };
            b.PreviewKeyUp+=(s,e)=>{ if (e.Key==Key.Space) Respond(b,false); };
            b.LostKeyboardFocus+=(s,e)=>{ if (b.IsPressed) Respond(b,false); };
        }

        int lastSettingsSection=-1;
        Grid settingsSegments;
        Grid Segments(int index,params Button[] buttons)
        {
            var tabs=ButtonGrid(buttons.Length,buttons);
            tabs.Height=48;
            var track=new Border {CornerRadius=new CornerRadius(15),Background=Tone("RaisedBrush"),IsHitTestVisible=false};
            Grid.SetColumnSpan(track,buttons.Length); tabs.Children.Insert(0,track);
            var active=new Border { CornerRadius=new CornerRadius(12),Background=Tone("TonalBrush"),HorizontalAlignment=HorizontalAlignment.Left,
                Margin=new Thickness(4),IsHitTestVisible=false,RenderTransform=new TranslateTransform() };
            Grid.SetColumnSpan(active,buttons.Length); tabs.Children.Insert(1,active);
            foreach (var b in buttons) {
                b.ClearValue(FrameworkElement.StyleProperty);
                b.MinHeight=40; b.Padding=new Thickness(2,2,2,2);
                b.Margin=new Thickness(4); b.Background=Brushes.Transparent;
                b.VerticalContentAlignment=VerticalAlignment.Center;
            }
            tabs.Tag=index;
            tabs.SizeChanged+=(s,e)=>SetSegment(tabs,(int)tabs.Tag,false);
            SetSegment(tabs,index,false);
            return tabs;
        }
        void SetSegment(Grid tabs,int index,bool animate=true)
        {
            var active=(Border)tabs.Children[1];
            var buttons=tabs.Children.OfType<Button>().ToArray();
            for (int i=0;i<buttons.Length;i++) {
                bool on=i==index;
                buttons[i].Foreground=on ? Tone("OnTonalBrush") : Muted;
                buttons[i].FontWeight=on ? FontWeights.SemiBold : FontWeights.Regular;
                System.Windows.Automation.AutomationProperties.SetItemStatus(buttons[i],on ? "Выбрано" : "");
            }
            tabs.Tag=index;
            double width=tabs.ColumnDefinitions[index].ActualWidth;
            if (width<8) return;
            double offset=0;
            for (int i=0;i<index;i++) offset+=tabs.ColumnDefinitions[i].ActualWidth;
            active.Width=width-8;
            MarkTab(active,offset,Motion && animate);
        }
    }
}
