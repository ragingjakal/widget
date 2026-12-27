using System.Diagnostics;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    sealed class SnowLayer : FrameworkElement
    {
        struct Flake
        {
            public bool Landed;
            public double X, Y, Speed, Radius, Wind, Phase, Frequency, Swing, Alpha;
        }

        readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
        readonly Stopwatch elapsed = new();
        readonly Random random = new();
        readonly Flake[] flakes = new Flake[72];
        readonly double[] heights = new double[129];
        readonly double[] limits = new double[129];
        readonly double[] targetDepth = new double[129];
        Point? previous;
        public bool Blizzard;
        public double PanelDepth = 50;
        double phase;
        double Limit(int i) => Blizzard ? ActualHeight :
            Math.Min(ActualHeight,PanelDepth + 10 - limits[i]);
        public bool Covered(Point p)
        {
            if (!enabled || !Blizzard || ActualWidth <= 0) return false;
            double x = Math.Clamp(p.X*128/ActualWidth,0,128);
            int i = Math.Min(127,(int)x);
            return ActualHeight-p.Y <= heights[i]+(heights[i+1]-heights[i])*(x-i);
        }
        double idle;
        StreamGeometry? bank;
        int count;
        bool enabled, paused;
        public bool Paused
        {
            set { if (paused != value) { paused = value; Update(); } }
        }
        internal bool Running => timer.IsEnabled;
        public bool Light;
        public bool Enabled { set { if (enabled != value) { enabled = value; Update(); } else InvalidateVisual(); } }

        public SnowLayer()
        {
            ClipToBounds = true;
            IsHitTestVisible = false;
            IsVisibleChanged += (_,_) => Update();
            SizeChanged += (_,e) =>
            {
                if (e.PreviousSize.Width > 0 && e.PreviousSize.Height > 0)
                    for (int i=0;i<count;i++)
                    {
                        flakes[i].X *= ActualWidth/e.PreviousSize.Width;
                        flakes[i].Y *= ActualHeight/e.PreviousSize.Height;
                    }
                Release();
                bank = null;
            };
            for (int i=0;i<limits.Length;i+=8) limits[i] = Range(0,14);
            for (int i=0;i<limits.Length-1;i++)
            {
                int left = i/8*8;
                double t = (i-left)/8d;
                limits[i] = limits[left] + (limits[left+8]-limits[left])*t*t*(3-2*t);
            }
            timer.Tick += (_,_) => Step();
        }

        double Range(double low,double high) => low + random.NextDouble()*(high-low);
        void Update()
        {
            if (enabled && !paused && IsVisible && SystemParameters.ClientAreaAnimation)
            {
                elapsed.Restart();
                timer.Start();
            }
            else
            {
                timer.Stop();
                elapsed.Reset();
                Release();
                if (!enabled)
                {
                    count = 0;
                    Array.Clear(heights);
                    Array.Clear(targetDepth);
                    bank = null;
                }
            }
            InvalidateVisual();
        }

        Flake Spawn(bool initial) => new()
        {
            X = Range(0,ActualWidth), Y = initial ? Range(-8,ActualHeight) : -Range(2,22),
            Radius = Range(.55,1.8), Speed = Range(20,58), Wind = Range(-5,5),
            Swing = Range(3,14), Phase = Range(0,Math.Tau), Frequency = Range(.5,1.8),
            Alpha = Range(.28,.87)
        };

        void ChangeDepth(double x,double radius,double amount)
        {
            double pos = x*128/ActualWidth, reach = Math.Max(2,radius*128/ActualWidth);
            for (int i=Math.Max(0,(int)(pos-reach)); i<=Math.Min(128,pos+reach); i++)
            {
                double d = (i-pos)/reach;
                targetDepth[i] = Math.Clamp(targetDepth[i] + amount*(1-d*d)*(1-d*d),0,Limit(i));
            }
        }

        public Action Snapshot()
        {
            var surface = heights.ToArray();
            var depth = targetDepth.ToArray();
            return () =>
            {
                surface.CopyTo(heights,0);
                depth.CopyTo(targetDepth,0);
                bank = null;
                InvalidateVisual();
            };
        }

        public void Release()
        {
            previous = null;
        }

        public void Sweep(Point p)
        {
            if (!enabled || ActualWidth < 1) return;
            if (p.X < 0 || p.X > ActualWidth || p.Y > ActualHeight) { Release(); return; }
            double dx = ActualWidth/128, radius = Math.Max(23,dx*2);
            var from = previous ?? p;
            previous = p;
            idle = 0;
            double left = Math.Min(from.X,p.X), right = Math.Max(from.X,p.X);
            for (int i=Math.Max(0,(int)((left-radius)/dx)); i<=Math.Min(128,(right+radius)/dx); i++)
            {
                double x = i*dx;
                double t = right-left < .1 ? 1 : Math.Clamp((x-from.X)/(p.X-from.X),0,1);
                double y = from.Y+(p.Y-from.Y)*t;
                double d = (x-Math.Clamp(x,left,right))/radius;
                double cut = Math.Max(0,ActualHeight-y-18);
                double weight = Math.Min(1,1.35*Math.Pow(1-d*d,2));
                targetDepth[i] -= Math.Max(0,targetDepth[i]-cut)*weight;
                if (!timer.IsEnabled) heights[i] = targetDepth[i];
            }
            if (!timer.IsEnabled) { bank = null; InvalidateVisual(); }
        }

        void Settle(double dt)
        {
            if ((idle += dt) > .18) Release();
            for (int i=0;i<heights.Length;i++)
            {
                // Равномерный мелкий снег заполняет просветы, отдельные хлопья дают рельеф.
                const double rate = 1.15;
                targetDepth[i] = Math.Min(Limit(i),targetDepth[i]+dt*rate*(1+.09*Math.Sin(i*.21+phase*.6)));
                heights[i] = Math.Min(ActualHeight,heights[i]);
                double delta = targetDepth[i]-heights[i];
                if (Math.Abs(delta) < .001) { heights[i] = targetDepth[i]; continue; }
                heights[i] += delta*(1-Math.Exp(-dt*(delta < 0 ? 24 : 4)));
                bank = null;
            }
        }

        void Step()
        {
            double dt = Math.Min(.12,elapsed.Elapsed.TotalSeconds);
            elapsed.Restart();
            if (ActualWidth < 1 || ActualHeight < 1) return;
            phase += dt;
            Settle(dt);
            int target = Math.Clamp((int)(ActualWidth*ActualHeight/3600),16,flakes.Length);
            while (count < target) flakes[count++] = Spawn(true);
            count = target;
            for (int i=0;i<count;i++)
            {
                ref var f = ref flakes[i];
                // Keep the particle lifetime independent of the height of the bank.
                if (f.Landed)
                {
                    f.Y += f.Speed*dt;
                    if (f.Y >= ActualHeight) f = Spawn(false);
                    continue;
                }
                f.Phase += f.Frequency*dt;
                f.X += (f.Wind+Math.Sin(f.Phase)*f.Swing)*dt;
                f.Y += f.Speed*dt;
                if (f.X < -2 || f.X > ActualWidth+2) { f = Spawn(false); continue; }
                int index = Math.Clamp((int)Math.Round(f.X*128/ActualWidth),0,128);
                if (f.Y + f.Radius < ActualHeight-heights[index]) continue;
                ChangeDepth(f.X,Range(18,34),Range(.45,1.05));
                f.Landed = true;
            }
            InvalidateVisual();
        }

        StreamGeometry Surface()
        {
            var shape = new StreamGeometry();
            using (var ctx = shape.Open())
            {
                double dx = ActualWidth/128;
                Point At(int i) => new(i*dx,ActualHeight-heights[i]);
                ctx.BeginFigure(new Point(0,ActualHeight),true,true);
                ctx.LineTo(At(0),false,false);
                for (int i=1;i<128;i++)
                    ctx.QuadraticBezierTo(At(i),new Point((i+.5)*dx,
                        ActualHeight-(heights[i]+heights[i+1])*.5),false,true);
                ctx.LineTo(At(128),false,true);
                ctx.LineTo(new Point(ActualWidth,ActualHeight),false,false);
            }
            shape.Freeze();
            return shape;
        }

        static readonly Pen wire = new(new SolidColorBrush(Color.FromRgb(35,76,54)),1);
        static readonly Brush[] bulbs = [Brushes.Salmon, Brushes.Gold, Brushes.Turquoise, Brushes.CornflowerBlue, Brushes.Plum];
        void Lights(DrawingContext dc)
        {
            int n = Math.Max(8,(int)(ActualWidth/24));
            Point At(int i) => new(i*ActualWidth/n,2+5*Math.Pow(Math.Sin(i*Math.PI/6),2));
            for (int i=1;i<=n;i++)
            {
                var p = At(i);
                dc.DrawLine(wire,At(i-1),p);
                if (i==n) break;
                var color = bulbs[i%bulbs.Length];
                p.Y += 2;
                dc.PushOpacity(.83+.16*Math.Sin(phase*1.6+i*7));
                dc.PushOpacity(.13);
                dc.DrawEllipse(color,null,p,5,5.5);
                dc.Pop();
                dc.DrawEllipse(color,null,p,2,2.6);
                dc.Pop();
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!enabled || paused) return;
            Lights(dc);
            for (int i=0;i<count;i++)
            {
                ref var f = ref flakes[i];
                if (f.Landed) continue;
                dc.PushOpacity(f.Alpha);
                dc.DrawEllipse(Light ? Brushes.SlateGray : Brushes.White,null,new Point(f.X,f.Y),f.Radius,f.Radius);
                dc.Pop();
            }
            dc.DrawGeometry(Light ? Brushes.LightSteelBlue : Brushes.WhiteSmoke,null,bank ??= Surface());
        }
    }
}
