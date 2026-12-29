using System;
using System.Windows;
using System.Windows.Media;

namespace ZapretDesktop
{
    // One analytic curve is used for the moving arc and the connected ring.
    // The local angle travels with the spinner. A slower phase change makes
    // individual crests roll along it without shimmering at the leading edge.
    internal static class WaveCurve
    {
        internal const double Tau=2*Math.PI;
        internal const double Period=2.64;
        internal static double Smooth(double t)
        {
            if (t<=0) return 0;
            if (t>=1) return 1;
            return t*t*(3-2*t);
        }
        internal static double Coverage(double turn,bool compact)
        {
            return compact ? .65-.115*Math.Cos(Tau*turn) : .39-.126*Math.Cos(Tau*turn);
        }
        internal static double Drift(double turn,bool compact) { return turn*Tau*(compact ? 1 : 6); }

        // Cubic Hermite segments use the exact derivative at both ends. The
        // taper at the caps disappears continuously as the two ends meet.
        static Point Sample(Point center,double radius,bool compact,double angle,double half,double phase,out Vector tangent)
        {
            int lobes=compact ? 4 : 16;
            double amplitude=compact ? .77 : 2.85;
            double taper=compact ? .68 : .37;
            double t=Math.Max(0,Math.Min(1,(half-Math.Abs(angle))/taper));
            double close=Smooth((half/Math.PI-.79)/.21);
            double envelope=close+(1-close)*Smooth(t);
            double slope=(1-close)*6*t*(1-t)*(angle>0 ? -1 : 1)/taper;
            double theta=angle*lobes+phase;
            double ripple=Math.Sin(theta);
            double r=radius+amplitude*envelope*ripple;
            double dr=amplitude*(lobes*envelope*Math.Cos(theta)+slope*ripple);
            double sin=Math.Sin(angle),cos=Math.Cos(angle);
            tangent=new Vector(dr*sin+r*cos,-dr*cos+r*sin);
            return new Point(center.X+r*sin,center.Y-r*cos);
        }

        internal static StreamGeometry Ring(Point center,double radius,double span,double phase)
        {
            bool compact=radius<25;
            double half=Math.Min(1,Math.Max(0,span))*Math.PI;
            int steps=Math.Max(4,(int)Math.Ceiling(half/Math.PI*(compact ? 24 : 96)));
            double width=2*half/steps;
            var geometry=new StreamGeometry();
            using (var path=geometry.Open()) {
                Vector v;
                Point start=Sample(center,radius,compact,-half,half,phase,out v);
                Point p=start;
                path.BeginFigure(p,false,span>=1);
                for (int i=1;i<=steps;i++) {
                    Vector w;
                    Point q=Sample(center,radius,compact,-half+i*width,half,phase,out w);
                    if (span>=1 && i==steps) q=start;
                    path.BezierTo(p+v*(width/3),q-w*(width/3),q,true,true);
                    v=w; p=q;
                }
            }
            geometry.Freeze();
            return geometry;
        }

        internal static StreamGeometry Line(double length,double middle,double phase)
        {
            var geometry=new StreamGeometry();
            double step=length/Math.Max(4,Math.Ceiling(length/4.5));
            using (var path=geometry.Open()) {
                var p=new Point(2,middle);
                path.BeginFigure(p,false,false);
                double previous=0;
                for (int i=1;;i++) {
                    double x=Math.Min(length,i*step);
                    double t=Math.Min(1,Math.Min(x,length-x)/Math.Min(20,length*.25));
                    double slope=6*t*(1-t)*(x<length*.5 ? 1 : -1)/Math.Min(20,length*.25);
                    double a=x*.255-phase;
                    double derivative=2.7*(Math.Cos(a)*.255*Smooth(t)+Math.Sin(a)*slope);
                    var q=new Point(2+x,middle+2.7*Smooth(t)*Math.Sin(a));
                    double h=(q.X-p.X)/3;
                    path.BezierTo(new Point(p.X+h,p.Y+h*previous),new Point(q.X-h,q.Y-h*derivative),q,true,true);
                    if (x>=length-.00001) break;
                    p=q; previous=derivative;
                }
            }
            geometry.Freeze();
            return geometry;
        }
    }
}
