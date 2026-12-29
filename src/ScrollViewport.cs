using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZapretDesktop
{
    // Keep ScrollViewer's keyboard, focus and accessibility semantics. The
    // document is arranged at its full height once, then moved visually.
    internal sealed class ScrollViewport : Decorator, IScrollInfo
    {
        readonly TranslateTransform shift=new TranslateTransform();
        readonly Border document;
        readonly List<Pulse> pulses=new List<Pulse>();
        AnimationClock clock;
        double extent,viewport,width,target;
        internal UIElement Body { get { return document.Child; } }

        internal ScrollViewport(UIElement content)
        {
            ClipToBounds=true;
            Child=document=new Border {
                Child=content,RenderTransform=shift,Background=Brushes.Transparent
            };
            Unloaded+=(s,e)=>Stop();
            IsVisibleChanged+=(s,e)=>{ if (!IsVisible) Stop(); };
        }

        protected override Size MeasureOverride(Size size)
        {
            document.Measure(new Size(size.Width,Double.PositiveInfinity));
            return new Size(Math.Min(size.Width,document.DesiredSize.Width),Math.Min(size.Height,document.DesiredSize.Height));
        }
        protected override Size ArrangeOverride(Size size)
        {
            double length=Math.Max(size.Height,document.DesiredSize.Height);
            if (viewport!=size.Height || width!=size.Width || extent!=length) {
                viewport=size.Height; width=size.Width; extent=length;
                if (target>Limit || VerticalOffset>Limit) SetVerticalOffset(Math.Min(Limit,VerticalOffset));
                Changed();
            }
            document.Arrange(new Rect(0,0,size.Width,length));
            return size;
        }
        double Limit { get { return Math.Max(0,extent-viewport); } }
        double Clamp(double value) { return Math.Max(0,Math.Min(Limit,value)); }
        void Changed() { if (ScrollOwner!=null) ScrollOwner.InvalidateScrollInfo(); }

        // A wheel notch adds a short pulse, without restarting an ease-out on
        // every input event. Displacement and velocity are continuous at both
        // ends. The integral of each pulse equals the requested distance.
        struct Pulse
        {
            internal double Start,Length,Distance;
            internal double Remaining(double now)
            {
                double t=Math.Max(0,(now-Start)/Length);
                if (t>=1) return 0;
                double u=1-t;
                // The normalized velocity 4t(1-t)²(1+5t) spreads the impulse
                // across adjacent notches without a sudden change in speed.
                return Distance*(1+3*t+4*t*t)*u*u*u;
            }
        }
        internal void Wheel(int delta)
        {
            int lines=SystemParameters.WheelScrollLines;
            if (lines==0 || delta==0 || Limit<=0) return;
            double unit=lines<0 ? viewport : Math.Min(viewport,lines*18.0);
            double distance=-(double)delta*unit/120.0;
            if (!SystemParameters.ClientAreaAnimation) { SetVerticalOffset(VerticalOffset+distance); return; }
            // On reversal, take over at the exact displayed position. Avoid
            // draining an earlier burst in the opposite direction first.
            if (clock!=null && (target-VerticalOffset)*distance<0) Stop();
            double next=Clamp(target+distance);
            if (next==target) return;
            bool begin=clock==null;
            double now=begin ? 0 : Milliseconds;
            // Discrete wheels need overlap even at ~8 notches per second.
            // High-resolution devices already send many small inputs.
            double length=delta>-120 && delta<120 ? 86 : 212;
            int last=pulses.Count-1;
            if (last>=0 && pulses[last].Start==now && pulses[last].Length==length) {
                var current=pulses[last]; current.Distance+=next-target; pulses[last]=current;
            } else pulses.Add(new Pulse {Start=now,Length=length,Distance=next-target});
            target=next;
            if (!begin) return;
            // One WPF clock per burst. Sample absolute time, including after a
            // missed frame or a change of monitor refresh rate. No idle timer.
            clock=new DoubleAnimation {Duration=Duration.Forever}.CreateClock();
            clock.CurrentTimeInvalidated+=Frame;
            if (MotionClocks.Observe!=null) MotionClocks.Observe(clock);
        }
        double Milliseconds { get { return (clock.CurrentTime ?? TimeSpan.Zero).TotalMilliseconds; } }
        void Frame(object sender,EventArgs args)
        {
            if (clock==null || clock!=sender) return;
            double time=Milliseconds;
            double value=target;
            for (int i=pulses.Count-1;i>=0;i--) {
                double distance=pulses[i].Remaining(time);
                if (distance==0) pulses.RemoveAt(i);
                else value-=distance;
            }
            shift.Y=-Clamp(value);
            if (pulses.Count==0) Stop();
        }
        internal void Stop()
        {
            var active=clock;
            if (active==null) return;
            clock=null; target=VerticalOffset;
            pulses.Clear();
            active.CurrentTimeInvalidated-=Frame;
            active.Controller.Remove();
            Changed();
        }

        public ScrollViewer ScrollOwner { get; set; }
        public bool CanVerticallyScroll { get; set; }
        public bool CanHorizontallyScroll { get; set; }
        public double ExtentWidth { get { return width; } }
        public double ViewportWidth { get { return width; } }
        public double ExtentHeight { get { return extent; } }
        public double ViewportHeight { get { return viewport; } }
        public double HorizontalOffset { get { return 0; } }
        public double VerticalOffset { get { return -shift.Y; } }
        public void SetVerticalOffset(double value)
        {
            Stop();
            target=Clamp(value);
            if (VerticalOffset==target) return;
            shift.Y=-target;
            Changed();
        }
        public void LineUp() { SetVerticalOffset(VerticalOffset-18); }
        public void LineDown() { SetVerticalOffset(VerticalOffset+18); }
        public void PageUp() { SetVerticalOffset(VerticalOffset-viewport); }
        public void PageDown() { SetVerticalOffset(VerticalOffset+viewport); }
        public void MouseWheelUp() { Wheel(120); }
        public void MouseWheelDown() { Wheel(-120); }
        public void SetHorizontalOffset(double value) {}
        public void LineLeft() {}
        public void LineRight() {}
        public void PageLeft() {}
        public void PageRight() {}
        public void MouseWheelLeft() {}
        public void MouseWheelRight() {}
        public Rect MakeVisible(Visual visual,Rect rectangle)
        {
            if (visual==null || rectangle.IsEmpty || !IsAncestorOf(visual)) return Rect.Empty;
            var bounds=visual.TransformToAncestor(this).TransformBounds(rectangle);
            double before=VerticalOffset;
            if (bounds.Top<0 && bounds.Bottom<=viewport) SetVerticalOffset(before+bounds.Top);
            else if (bounds.Bottom>viewport && bounds.Top>=0) SetVerticalOffset(before+bounds.Bottom-viewport);
            bounds.Offset(0,before-VerticalOffset);
            bounds.Intersect(new Rect(0,0,width,viewport));
            return bounds;
        }
    }
}
