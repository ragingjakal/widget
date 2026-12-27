using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Drawing=System.Drawing;
using Imaging=System.Drawing.Imaging;
using PointI=System.Drawing.Point;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    FrameworkElement PaintView()
    {
        var path=Path.Combine(store.Folder,"Paint","board.png");
        var page=new DockPanel();
        var tools=new WrapPanel();
        var options=new WrapPanel();
        var viewer=new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Background=B("Field")};
        var canvas=new Image {Stretch=Stretch.Fill,Cursor=Cursors.Cross,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center};
        viewer.Content=canvas;
        Dock(page,tools,System.Windows.Controls.Dock.Top);
        Dock(page,options,System.Windows.Controls.Dock.Top);
        page.Children.Add(viewer);
        var undo=new LinkedList<byte[]>();
        var redo=new LinkedList<byte[]>();
        long history=0;
        var ink=Drawing.Color.Black;
        var size=new Slider {Minimum=1,Maximum=54,Value=6,Width=68,ToolTip=T("Толщина","Thickness")};
        var words=new TextBox {Width=134,Height=26,Visibility=Visibility.Collapsed,MaxLength=140};
        var zoom=1d;
        string tool="pen";
        var board=new Drawing.Bitmap(960,640,Imaging.PixelFormat.Format32bppArgb);
        using(var g=Drawing.Graphics.FromImage(board)) g.Clear(Drawing.Color.White);
        byte[] Encode()
        {
            using var stream=new MemoryStream();
            board.Save(stream,Imaging.ImageFormat.Png);
            return stream.ToArray();
        }
        void Decode(byte[] png)
        {
            using var stream=new MemoryStream(png);
            using var source=Drawing.Image.FromStream(stream,true,true);
            if ((long)source.Width*source.Height>8_000_000 || source.Width>8192 || source.Height>8192)
                throw new InvalidDataException(T("Изображение больше 8 Мп","Image exceeds 8 MP"));
            var next=new Drawing.Bitmap(source.Width,source.Height,Imaging.PixelFormat.Format32bppArgb);
            using(var g=Drawing.Graphics.FromImage(next))
            {
                g.Clear(Drawing.Color.White);
                g.DrawImageUnscaled(source,0,0);
            }
            board.Dispose();
            board=next;
        }
        void Resize()
        {
            double scale=zoom*Math.Min(Math.Max(1,viewer.ActualWidth-16)/board.Width,Math.Max(1,viewer.ActualHeight-16)/board.Height);
            canvas.Width=Math.Max(1,board.Width*scale);
            canvas.Height=Math.Max(1,board.Height*scale);
            canvas.Clip=new RectangleGeometry(new Rect(0,0,canvas.Width,canvas.Height),12,12);
        }
        void Display()
        {
            var data=board.LockBits(new(0,0,board.Width,board.Height),Imaging.ImageLockMode.ReadOnly,Imaging.PixelFormat.Format32bppArgb);
            try
            {
                canvas.Source=BitmapSource.Create(board.Width,board.Height,96,96,PixelFormats.Bgra32,null,
                    data.Scan0,data.Stride*board.Height,data.Stride);
            }
            finally { board.UnlockBits(data); }
        }
        void PaintError(Exception ex) => MessageBox.Show(this,ex.Message,"Paint",MessageBoxButton.OK,MessageBoxImage.Warning);
        if(File.Exists(path))
        {
            try { Decode(File.ReadAllBytes(path)); }
            catch(Exception e) { PaintError(e); board.Dispose(); return Empty(T("Не удалось открыть рисунок","Cannot open drawing")); }
        }
        byte[] saved=Encode();
        var start=new PointI();
        var previous=new PointI();
        Drawing.Rectangle selection=default;
        bool dragging=false,moving=false;
        Drawing.Bitmap? basis=null;
        void Restore(byte[] bytes)
        {
            Decode(bytes);
            Resize();
            Display();
        }
        void Commit(LinkedList<byte[]>? stack=null)
        {
            selection=default;
            try
            {
                var png=Encode();
                if (png.AsSpan().SequenceEqual(saved)) { Display(); return; }
                Storage.Atomic(path,png,true);
                if(stack==null)
                {
                    history-=redo.Sum(x=>(long)x.Length);
                    redo.Clear();
                    stack=undo;
                }
                stack.AddLast(saved);
                history+=saved.Length;
                saved=png;
                while(history>48*1024*1024 || undo.Count+redo.Count>48)
                {
                    var oldest=undo.Count>0?undo:redo;
                    history-=oldest.First!.Value.Length;
                    oldest.RemoveFirst();
                }
            }
            catch(Exception e) { Restore(saved); PaintError(e); }
            Resize();
            Display();
        }
        void Travel(LinkedList<byte[]> source,LinkedList<byte[]> target)
        {
            if(source.Last==null || dragging) return;
            var bytes=source.Last.Value;
            try
            {
                Restore(bytes);
                Storage.Atomic(path,bytes,true);
                source.RemoveLast();
                history+=saved.Length-bytes.Length;
                target.AddLast(saved);
                saved=bytes;
                selection=default;
            }
            catch(Exception e) { Restore(saved); PaintError(e); }
        }
        Button Command(Panel panel,string title,Action action)
        {
            var b=ActionButton(title,action,title);
            b.FontSize=11;
            b.Height=25;
            b.Padding=new(5,1,5,1);
            panel.Children.Add(b);
            return b;
        }
        var picker=new ComboBox {Width=116,Height=26};
        var modes=new[]{"pen","brush","eraser","fill","pick","line","rect","ellipse","text","move"};
        picker.ItemsSource=Pref.Lang=="ru" ?
            new[]{"Карандаш","Кисть","Ластик","Заливка","Пипетка","Линия","Прямоугольник","Эллипс","Текст","Выделение"} :
            new[]{"Pencil","Brush","Eraser","Fill","Pick color","Line","Rectangle","Ellipse","Text","Select / move"};
        picker.SelectedIndex=0;
        picker.SelectionChanged+=(_,_)=>{
            tool=modes[picker.SelectedIndex];
            words.Visibility=tool=="text"?Visibility.Visible:Visibility.Collapsed;
            selection=default;
            Display();
        };
        tools.Children.Add(picker);
        Command(tools,"↶",()=>Travel(undo,redo)).ToolTip=T("Отменить","Undo");
        Command(tools,"↷",()=>Travel(redo,undo)).ToolTip=T("Повторить","Redo");
        Command(tools,"−",()=>{zoom=Math.Max(.5,zoom/1.3);Resize();});
        Command(tools,"+",()=>{zoom=Math.Min(12,zoom*1.3);Resize();});
        Command(tools,T("Очистить","Clear"),()=>{
            if(MessageBox.Show(this,T("Очистить рисунок?","Clear drawing?"),"Paint",MessageBoxButton.YesNo,
                MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            using(var g=Drawing.Graphics.FromImage(board)) g.Clear(Drawing.Color.White);
            Commit();
        });
        Command(tools,T("Открыть","Open"),()=>{
            var dialog=new OpenFileDialog {Filter="Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif"};
            if(dialog.ShowDialog(this)!=true) return;
            try
            {
                if(new FileInfo(dialog.FileName).Length>40_000_000) throw new InvalidDataException("40 MB max");
                Decode(File.ReadAllBytes(dialog.FileName));
                Commit();
            }
            catch(Exception e) { PaintError(e); }
        });
        Command(tools,"PNG",()=>{
            var dialog=new SaveFileDialog {Filter="PNG|*.png",FileName="Drawing.png"};
            if(dialog.ShowDialog(this)==true)
                try { Storage.Atomic(dialog.FileName,saved); } catch(Exception e) { PaintError(e); }
        });
        var swatch=new Border {Width=22,Height=22,BorderBrush=B("Muted"),BorderThickness=new(1),CornerRadius=new(5),Background=Brushes.Black};
        void Choose(Drawing.Color color)
        {
            ink=color;
            swatch.Background=new SolidColorBrush(Color.FromRgb(color.R,color.G,color.B));
        }
        swatch.MouseLeftButtonDown+=(_,_)=>{
            using var dialog=new System.Windows.Forms.ColorDialog {Color=ink,FullOpen=true};
            if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK) Choose(dialog.Color);
        };
        options.Children.Add(swatch);
        foreach(var color in new[]{Drawing.Color.Black,Drawing.Color.White,Drawing.Color.Crimson,Drawing.Color.Orange,
            Drawing.Color.Gold,Drawing.Color.ForestGreen,Drawing.Color.DodgerBlue,Drawing.Color.BlueViolet})
        {
            var b=Command(options,"",()=>Choose(color));
            b.Background=new SolidColorBrush(Color.FromRgb(color.R,color.G,color.B));
            b.Width=b.Height=17;
            b.Margin=new(2,3,2,3);
        }
        options.Children.Add(size);
        options.Children.Add(words);
        PointI At(MouseEventArgs e)
        {
            var p=e.GetPosition(canvas);
            return new(Math.Clamp((int)(p.X*board.Width/canvas.ActualWidth),0,board.Width-1),
                Math.Clamp((int)(p.Y*board.Height/canvas.ActualHeight),0,board.Height-1));
        }
        void Stroke(PointI end,bool final)
        {
            var rect=new Drawing.Rectangle(Math.Min(start.X,end.X),Math.Min(start.Y,end.Y),
                Math.Abs(end.X-start.X)+1,Math.Abs(end.Y-start.Y)+1);
            using(var g=Drawing.Graphics.FromImage(board))
            {
                if(basis!=null) g.DrawImageUnscaled(basis,0,0);
                g.SmoothingMode=Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float width=(float)size.Value*(tool=="brush"?2:tool=="eraser"?3:1);
                using var pen=new Drawing.Pen(tool=="eraser"?Drawing.Color.White:ink,width)
                    {StartCap=Drawing.Drawing2D.LineCap.Round,EndCap=Drawing.Drawing2D.LineCap.Round};
                switch(tool)
                {
                    case "line": g.DrawLine(pen,start,end); break;
                    case "rect": g.DrawRectangle(pen,rect); break;
                    case "ellipse": g.DrawEllipse(pen,rect); break;
                    case "text":
                        using(var font=new Drawing.Font("Segoe UI",Math.Max(10,width*3)))
                            g.DrawString(words.Text,font,pen.Brush,end);
                        break;
                    case "move":
                        if(moving)
                        {
                            g.FillRectangle(Drawing.Brushes.White,selection);
                            var dest=selection;
                            dest.Offset(end.X-start.X,end.Y-start.Y);
                            g.DrawImage(basis!,dest,selection,Drawing.GraphicsUnit.Pixel);
                        }
                        else
                        {
                            selection=rect;
                            using var outline=new Drawing.Pen(Drawing.Color.RoyalBlue,2){DashStyle=Drawing.Drawing2D.DashStyle.Dash};
                            g.DrawRectangle(outline,rect);
                        }
                        break;
                    default:
                        if(previous==end) g.FillEllipse(pen.Brush,end.X-width/2,end.Y-width/2,width,width);
                        else g.DrawLine(pen,previous,end);
                        break;
                }
            }
            previous=end;
            Display();
            if(final && tool=="move" && !moving)
            {
                using var g=Drawing.Graphics.FromImage(board);
                g.DrawImageUnscaled(basis!,0,0);
            }
        }
        canvas.MouseLeftButtonDown+=(_,e)=>{
            start=previous=At(e);
            if(tool=="pick") {Choose(board.GetPixel(start.X,start.Y));return;}
            if(tool=="fill") {Flood(board,start,ink);Commit();return;}
            moving=tool=="move" && selection.Contains(start);
            if(tool is "move" or "line" or "ellipse" or "rect" or "text") basis=(Drawing.Bitmap)board.Clone();
            dragging=canvas.CaptureMouse();
            if(dragging) Stroke(start,false);
        };
        canvas.MouseMove+=(_,e)=>{if(dragging) Stroke(At(e),false);};
        canvas.MouseLeftButtonUp+=(_,e)=>{
            if(!dragging) return;
            Stroke(At(e),true);
            dragging=false;
            canvas.ReleaseMouseCapture();
            basis?.Dispose();
            basis=null;
            if(tool!="move" || moving) Commit();
        };
        canvas.LostMouseCapture+=(_,_)=>{
            if(!dragging) return;
            dragging=false;
            basis?.Dispose();
            basis=null;
            Restore(saved);
        };
        viewer.SizeChanged+=(_,_)=>Resize();
        page.Unloaded+=(_,_)=>{basis?.Dispose();board.Dispose();};
        Display();
        return page;
    }

    static void Flood(Drawing.Bitmap board,PointI start,Drawing.Color color)
    {
        int w=board.Width,h=board.Height;
        var data=board.LockBits(new(0,0,w,h),Imaging.ImageLockMode.ReadWrite,Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var pixels=new int[w*h];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0,pixels,0,pixels.Length);
            int seed=start.Y*w+start.X,source=pixels[seed],target=color.ToArgb();
            if(source==target) return;
            var queue=new Queue<int>();
            void Visit(int index)
            {
                if(pixels[index]!=source) return;
                pixels[index]=target;
                queue.Enqueue(index);
            }
            Visit(seed);
            while(queue.TryDequeue(out int i))
            {
                if(i%w!=0) Visit(i-1);
                if(i%w!=w-1) Visit(i+1);
                if(i>=w) Visit(i-w);
                if(i<pixels.Length-w) Visit(i+w);
            }
            System.Runtime.InteropServices.Marshal.Copy(pixels,0,data.Scan0,pixels.Length);
        }
        finally { board.UnlockBits(data); }
    }
}
