using System.Diagnostics;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    sealed class SnowLayer : FrameworkElement
    {
        struct Flake
        {
            public double X, Y, Speed, Radius, Wind, Phase, Frequency, Swing, Alpha;
        }

        readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
        readonly Stopwatch elapsed = new();
        readonly Random random = new();
        readonly Flake[] flakes = new Flake[72];
        readonly double[] heights = new double[129];
        readonly double[] limits = new double[129];
        readonly double[] targetDepth = new double[129];
        double? previousX;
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
        public bool Enabled { set { enabled = value; Update(); } }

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
            for (int i=0;i<limits.Length;i+=8) limits[i] = Range(9.5,14.5);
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
            Radius = Range(.55,1.8), Speed = Range(15,48), Wind = Range(-5,5),
            Swing = Range(3,14), Phase = Range(0,Math.Tau), Frequency = Range(.5,1.8),
            Alpha = Range(.28,.87)
        };

        void ChangeDepth(double x,double radius,double amount)
        {
            double pos = x*128/ActualWidth, reach = Math.Max(2,radius*128/ActualWidth);
            for (int i=Math.Max(0,(int)(pos-reach)); i<=Math.Min(128,pos+reach); i++)
            {
                double d = (i-pos)/reach;
                targetDepth[i] = Math.Clamp(targetDepth[i] + amount*(1-d*d)*(1-d*d),0,limits[i]);
            }
        }

        public void Release()
        {
            previousX = null;
        }

        public void Sweep(Point p)
        {
            if (!timer.IsEnabled || ActualWidth < 1) return;
            if (p.X < 0 || p.X > ActualWidth || p.Y > ActualHeight) { Release(); return; }
            double dx = ActualWidth/128;
            int index = Math.Clamp((int)Math.Round(p.X/dx),0,128);
            if (ActualHeight-p.Y > heights[index]+1.5) { Release(); return; }
            if (previousX is not double start) { previousX = p.X; return; }
            double travel = p.X-start;
            if (Math.Abs(travel) < .5) return;
            previousX = p.X;
            idle = 0;

            // Интегрируем по пройденному отрезку, включая промежутки между событиями мыши.
            double brush = Math.Max(7,dx*1.5);
            double left = Math.Min(start,p.X), right = Math.Max(start,p.X);
            for (int i=Math.Max(0,(int)((left-brush)/dx)); i<=Math.Min(128,(right+brush)/dx); i++)
            {
                double x = i*dx;
                double overlap = Math.Min(x+brush,right)-Math.Max(x-brush,left);
                if (overlap <= 0) continue;
                double take = Math.Min(targetDepth[i],heights[i])*(1-Math.Exp(-1.25*overlap/brush));
                targetDepth[i] -= take;
            }
        }

        void Settle(double dt)
        {
            if ((idle += dt) > .18) Release();
            for (int i=0;i<heights.Length;i++)
            {
                // Равномерный мелкий снег заполняет просветы, отдельные хлопья дают рельеф.
                targetDepth[i] = Math.Min(limits[i],targetDepth[i]+dt*.65);
                double delta = targetDepth[i]-heights[i];
                if (Math.Abs(delta) < .001) continue;
                heights[i] += delta*(1-Math.Exp(-dt*(delta < 0 ? 24 : 4)));
                bank = null;
            }
        }

        void Step()
        {
            double dt = Math.Min(.12,elapsed.Elapsed.TotalSeconds);
            elapsed.Restart();
            if (ActualWidth < 1 || ActualHeight < 1) return;
            Settle(dt);
            int target = Math.Clamp((int)(ActualWidth*ActualHeight/5200),16,flakes.Length);
            while (count < target) flakes[count++] = Spawn(true);
            count = target;
            for (int i=0;i<count;i++)
            {
                ref var f = ref flakes[i];
                f.Phase += f.Frequency*dt;
                f.X += (f.Wind+Math.Sin(f.Phase)*f.Swing)*dt;
                f.Y += f.Speed*dt;
                if (f.X < -2 || f.X > ActualWidth+2) { f = Spawn(false); continue; }
                int index = Math.Clamp((int)Math.Round(f.X*128/ActualWidth),0,128);
                if (f.Y + f.Radius < ActualHeight-heights[index]) continue;
                ChangeDepth(f.X,Range(18,34),Range(.45,1.05));
                f = Spawn(false);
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

        protected override void OnRender(DrawingContext dc)
        {
            if (!timer.IsEnabled) return;
            for (int i=0;i<count;i++)
            {
                ref var f = ref flakes[i];
                dc.PushOpacity(f.Alpha);
                dc.DrawEllipse(Light ? Brushes.SlateGray : Brushes.White,null,new Point(f.X,f.Y),f.Radius,f.Radius);
                dc.Pop();
            }
            dc.DrawGeometry(Light ? Brushes.LightSteelBlue : Brushes.WhiteSmoke,null,bank ??= Surface());
        }
    }
}
