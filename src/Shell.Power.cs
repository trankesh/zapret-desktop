using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        bool disconnecting;
        Border powerHalo;

        static Brush ShiftColor(Brush current,Brush destination,bool animate)
        {
            var a=current as SolidColorBrush;
            var b=destination as SolidColorBrush;
            if (!animate || a==null || b==null || a.Color==b.Color) return destination;
            var start=a.Color;
            var end=b.Color;
            if (end.A==0) { end=start; end.A=0; }
            if (start.A==0) { start=end; start.A=0; }
            var result=new SolidColorBrush(end);
            result.Play(SolidColorBrush.ColorProperty,new ColorAnimation(start,end,TimeSpan.FromMilliseconds(310)){
                EasingFunction=new QuadraticEase {EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop
            });
            return result;
        }

        void PowerCaption(string text,bool animate)
        {
            string previous=connect.Content as string;
            if (previous==text) return;
            connect.Content=text;
            if (!animate || String.IsNullOrEmpty(previous)) return;
            var old=connect.Template.FindName("PriorAction",connect) as TextBlock;
            var current=connect.Template.FindName("ActionText",connect) as ContentPresenter;
            if (current==null || old==null) return;
            old.Text=previous;
            var outgoing=new TranslateTransform();
            var incoming=new TranslateTransform();
            old.RenderTransform=outgoing;
            current.RenderTransform=incoming;
            // Fade through: outgoing and incoming glyphs never overlap.
            old.Play(UIElement.OpacityProperty,new DoubleAnimation(current.Opacity,0,TimeSpan.FromMilliseconds(85)) {
                FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseIn}
            });
            outgoing.Play(TranslateTransform.YProperty,new DoubleAnimation(0,-9,TimeSpan.FromMilliseconds(105)) {
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseIn},FillBehavior=FillBehavior.Stop
            });
            incoming.Play(TranslateTransform.YProperty,Glide(21,0,290,false));
            var reveal=new DoubleAnimationUsingKeyFrames {FillBehavior=FillBehavior.Stop};
            reveal.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.Zero));
            reveal.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.FromMilliseconds(85)));
            reveal.KeyFrames.Add(new EasingDoubleKeyFrame(1,TimeSpan.FromMilliseconds(245),new QuadraticEase{EasingMode=EasingMode.EaseOut}));
            current.Play(UIElement.OpacityProperty,reveal);
        }

        void PaintPower(bool working,bool on,string text)
        {
            bool animate=Motion && connect.IsLoaded && connect.IsVisible;
            string state=working ? "Loading" : on ? "Active" : "Idle";
            if (!Object.Equals(state,connect.Tag)) {
                connect.Tag=state;
                connect.Background=ShiftColor(connect.Background,Tone(on && !working ? "TonalBrush" : "ContainerBrush"),animate);
                connect.BorderBrush=ShiftColor(connect.BorderBrush,on && !working ? Brushes.Transparent : Tone("OutlineBrush"),animate);
                connect.Foreground=ShiftColor(connect.Foreground,on || working ? Accent : Color("#DBE3DF"),animate);
                var halo=powerHalo;
                double before=halo.Opacity;
                halo.Play(UIElement.OpacityProperty,null);
                halo.Opacity=on && !working ? .38 : .24;
                if (animate && working) {
                    halo.Play(UIElement.OpacityProperty,new DoubleAnimation(before,.56,TimeSpan.FromMilliseconds(1150)) {
                        EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut },
                        AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever
                    });
                } else if (animate) halo.Play(UIElement.OpacityProperty,Glide(before,halo.Opacity,380,false));
                // The window can still be in the tray or loading at sign-in.
                // Let the indicator start its clock when the window becomes visible.
                connectWave.SetConnection(working,on,Motion);
            }
            PowerCaption(text,animate);
        }
    }
}
