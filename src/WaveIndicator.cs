using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZapretDesktop
{
    internal sealed class WaveIndicator : ProgressBar
    {
        // WPF's animation clock is synchronised to presentation. The independent
        // transform keeps moving even while the UI thread prepares a connection.
        static readonly DependencyProperty TurnProperty=DependencyProperty.Register("Turn",typeof(double),typeof(WaveIndicator),
            new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        static readonly DependencyProperty BlendProperty=DependencyProperty.Register("Blend",typeof(double),typeof(WaveIndicator),
            new FrameworkPropertyMetadata(1d,FrameworkPropertyMetadataOptions.AffectsRender));
        readonly RotateTransform rotation=new RotateTransform();
        bool circular,managed,allowMotion,updating,driving;
        int state=-1,revision;
        double previousSpan,phaseBase;
        StreamGeometry fixedLine;
        double fixedWidth,fixedHeight;
        internal bool Circular {
            get { return circular; }
            set {
                circular=value;
                RenderTransformOrigin=new Point(.5,.5);
                RenderTransform=value ? (Transform)rotation : Transform.Identity;
                InvalidateVisual();
            }
        }
        bool Compact { get { return Width<64; } }
        double Turn { get { return (double)GetValue(TurnProperty); } }
        double Blend { get { return (double)GetValue(BlendProperty); } }
        double Phase { get { return phaseBase+WaveCurve.Drift(Turn,Compact); } }
        double Span {
            get {
                double target=IsIndeterminate ? WaveCurve.Coverage(Turn,Compact) : state==0 ? 0 : 1;
                return managed ? previousSpan+(target-previousSpan)*WaveCurve.Smooth(Blend) : target;
            }
        }

        internal void MoveTo(double value)
        {
            value=Math.Max(Minimum,Math.Min(Maximum,value));
            double previous=Value;
            this.Play(ValueProperty,null);
            Value=value;
            if (IsLoaded && SystemParameters.ClientAreaAnimation && Math.Abs(previous-value)>.15)
                this.Play(ValueProperty,new DoubleAnimation(previous,value,TimeSpan.FromMilliseconds(205)) {
                    EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut },FillBehavior=FillBehavior.Stop
                });
        }

        internal WaveIndicator()
        {
            OverridesDefaultStyle=true;
            Template=new ControlTemplate(typeof(ProgressBar));
            Height=12;
            IsHitTestVisible=false;
            SnapsToDevicePixels=false;
            UseLayoutRounding=false;
            SetResourceReference(ForegroundProperty,"AccentBrush");
            SetResourceReference(BackgroundProperty,"TonalBrush");
            Loaded+=(s,e)=>UpdateAnimation();
            Unloaded+=(s,e)=>StopMotion(IsIndeterminate);
            IsVisibleChanged+=(s,e)=>UpdateAnimation();
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property==IsIndeterminateProperty && rotation!=null) UpdateAnimation();
            if (e.Property==ValueProperty || e.Property==IsIndeterminateProperty || e.Property==MaximumProperty || e.Property==MinimumProperty)
                InvalidateVisual();
        }

        void StopMotion(bool pause=false)
        {
            double angle=rotation.Angle;
            double turn=pause ? Turn%1 : 0;
            if (!pause) phaseBase=Phase%WaveCurve.Tau;
            rotation.Play(RotateTransform.AngleProperty,null);
            rotation.Angle=angle%360;
            this.Play(TurnProperty,null); SetValue(TurnProperty,turn);
            this.Play(BlendProperty,null); SetValue(BlendProperty,1d);
            driving=false; revision++;
        }

        void Spin()
        {
            double period=Circular ? Compact ? 1.24 : WaveCurve.Period : 2.85;
            var duration=TimeSpan.FromSeconds(period);
            if (Circular) rotation.Play(RotateTransform.AngleProperty,
                new DoubleAnimation(rotation.Angle,rotation.Angle+360,duration){ RepeatBehavior=RepeatBehavior.Forever });
            this.Play(TurnProperty,new DoubleAnimation(Turn,Turn+1,duration){RepeatBehavior=RepeatBehavior.Forever});
            driving=true;
        }

        void UpdateAnimation()
        {
            if (updating) return;
            if (!IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation || managed && !allowMotion) {
                if (driving || Blend<1) StopMotion(IsIndeterminate);
                return;
            }
            if (IsIndeterminate && !driving) Spin();
            else if (!IsIndeterminate && driving) StopMotion();
        }

        static DoubleAnimation Coast(double from,double to,TimeSpan duration)
        {
            return new DoubleAnimation(from,to,duration) { EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut },
                FillBehavior=FillBehavior.Stop };
        }

        internal void SetConnection(bool changing,bool on,bool animate)
        {
            int target=changing ? 1 : on ? 2 : 0;
            if (managed && state==target && allowMotion==animate) return;
            updating=true;
            try {
                previousSpan=managed && Visibility==Visibility.Visible ? Span : 0;
                bool moving=driving;
                StopMotion();
                int current=revision;
                managed=true; allowMotion=animate; state=target;
                IsIndeterminate=changing;
                Visibility=Visibility.Visible;
                bool canAnimate=animate && IsLoaded && IsVisible && SystemParameters.ClientAreaAnimation;
                if (!canAnimate) {
                    if (target==0) Visibility=Visibility.Collapsed;
                    if (changing && !animate) { SetValue(TurnProperty,.21d); rotation.Angle=73; }
                    InvalidateVisual(); return;
                }
                var duration=TimeSpan.FromMilliseconds(changing ? 355 : on ? 465 : 350);
                if (changing) Spin();
                else if (moving) {
                    // The initial velocity matches Spin(), then eases to rest.
                    double distance=.5*duration.TotalSeconds/WaveCurve.Period;
                    double angle=rotation.Angle;
                    rotation.Angle=angle+distance*360;
                    rotation.Play(RotateTransform.AngleProperty,Coast(angle,rotation.Angle,duration));
                    SetValue(TurnProperty,distance);
                    this.Play(TurnProperty,Coast(0,distance,duration));
                }
                var reveal=new DoubleAnimation(0,1,duration){ FillBehavior=FillBehavior.Stop };
                if (target==0) reveal.Completed+=(s,e)=>{ if (revision==current && state==0) Visibility=Visibility.Collapsed; };
                this.Play(BlendProperty,reveal);
                InvalidateVisual();
            } finally { updating=false; }
        }

        static Pen Stroke(Brush brush,double thickness)
        {
            var pen=new Pen(brush,thickness) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round };
            if (pen.CanFreeze && brush.IsFrozen) pen.Freeze();
            return pen;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Foreground==null || ActualWidth<8 || ActualHeight<8) return;
            if (!Circular) { DrawLine(dc); return; }
            var center=new Point(ActualWidth*.5,ActualHeight*.5);
            double radius=Math.Min(center.X,center.Y)-(Compact ? 3 : 6);
            double span=Span;
            if (radius<=1 || span<.00001) return;
            if (span<.03) dc.PushOpacity(WaveCurve.Smooth(span/.03));
            dc.DrawGeometry(null,Stroke(Foreground,Compact ? 2.8 : 3.55),WaveCurve.Ring(center,radius,span,Phase));
            if (span<.03) dc.Pop();
        }

        void DrawLine(DrawingContext dc)
        {
            double length=ActualWidth-4,middle=ActualHeight*.5;
            double extent=length*Math.Max(0,Math.Min(1,(Value-Minimum)/Math.Max(.0001,Maximum-Minimum)));
            double remaining=IsIndeterminate || extent<1 ? 0 : extent+3;
            if (remaining<length) {
                dc.PushOpacity(.35);
                dc.DrawLine(Stroke(Foreground,1.3),new Point(2+remaining,middle),new Point(2+length,middle));
                dc.Pop();
            }
            var pen=Stroke(Foreground,2.7);
            if (IsIndeterminate) {
                bool still=!driving;
                double t=still ? .22 : Turn;
                var curve=WaveCurve.Line(length,middle,t*WaveCurve.Tau*3);
                for (int i=0;i<2;i++) {
                    double u=(t+i*.5)%1;
                    double start=WaveCurve.Smooth((u-.24)/.47);
                    double end=WaveCurve.Smooth(u/.475);
                    if (end<=start) continue;
                    ClipLine(dc,curve,pen,length*start,length*end);
                }
            } else if (extent>0) {
                if (fixedLine==null || fixedWidth!=ActualWidth || fixedHeight!=ActualHeight) {
                    fixedLine=WaveCurve.Line(length,middle,0);
                    fixedWidth=ActualWidth; fixedHeight=ActualHeight;
                }
                ClipLine(dc,fixedLine,pen,0,extent);
            }
        }

        void ClipLine(DrawingContext dc,StreamGeometry curve,Pen pen,double start,double end)
        {
            if (end-start<.1) return;
            double left=start<=0 ? 0 : 2+start;
            double right=end>=ActualWidth-4 ? ActualWidth : 2+end;
            dc.PushClip(new RectangleGeometry(new Rect(left,0,right-left,ActualHeight)));
            dc.DrawGeometry(null,pen,curve);
            dc.Pop();
        }
    }
}
