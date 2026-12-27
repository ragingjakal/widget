using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    static readonly HttpClient shopImages=new(new HttpClientHandler {AllowAutoRedirect=false})
        {Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=4_000_000};
    static readonly SemaphoreSlim imageSlots=new(5);
    static readonly Dictionary<string,BitmapSource> thumbnails=new();

    static async Task LoadArt(Image image,string url,CancellationToken token)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="https" ||
            uri.Host is not ("fortnite-api.com" or "cdn.fortnite-api.com" or "cdn.source.gs" or "itemshop.gg")) return;
        try
        {
            await imageSlots.WaitAsync(token);
            try
            {
                if (!thumbnails.TryGetValue(url,out var art))
                {
                    var bytes=await shopImages.GetByteArrayAsync(uri,token);
                    art=await Task.Run(()=>{
                        if(bytes.Length>=12 && bytes.AsSpan(8,4).SequenceEqual("WEBP"u8))
                        {
                            using var encoded=SkiaSharp.SKData.CreateCopy(bytes);
                            using var codec=SkiaSharp.SKCodec.Create(encoded);
                            if(codec==null || (long)codec.Info.Width*codec.Info.Height>4_194_304) throw new InvalidDataException();
                            int h=Math.Max(1,codec.Info.Height*260/codec.Info.Width);
                            using var original=SkiaSharp.SKBitmap.Decode(codec);
                            using var resized=original.Resize(new SkiaSharp.SKImageInfo(260,h,SkiaSharp.SKColorType.Bgra8888,
                                SkiaSharp.SKAlphaType.Premul),new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear));
                            var decoded=BitmapSource.Create(260,h,96,96,PixelFormats.Pbgra32,null,resized.GetPixels(),resized.ByteCount,resized.RowBytes);
                            decoded.Freeze();
                            return decoded;
                        }
                        using var data=new MemoryStream(bytes);
                        var bitmap=new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption=BitmapCacheOption.OnLoad;
                        bitmap.DecodePixelWidth=260;
                        bitmap.StreamSource=data;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        return bitmap;
                    },token);
                    if (thumbnails.Count>=72) thumbnails.Remove(thumbnails.Keys.First());
                    thumbnails[url]=art;
                }
                if (!token.IsCancellationRequested) image.Source=art;
            }
            finally { imageSlots.Release(); }
        }
        catch(Exception) { } // Text and pricing remain usable without art.
    }

    FrameworkElement ShopView()
    {
        var root=new DockPanel();
        var token=moduleWork!.Token;
        var search=new TextBox {Height=28,MaxLength=80,ToolTip=T("Поиск по магазину","Search shop")};
        System.Windows.Automation.AutomationProperties.SetName(search,(string)search.ToolTip);
        var hint=Text(T("Поиск по магазину","Search shop"),11,"Muted");
        hint.IsHitTestVisible=false;
        hint.Margin=new(9,0,0,0);
        var bar=new Grid();
        bar.Children.Add(search);
        bar.Children.Add(hint);
        Dock(root,bar,System.Windows.Controls.Dock.Top);
        var footer=new StackPanel();
        Dock(root,footer,System.Windows.Controls.Dock.Bottom);
        var body=new StackPanel();
        var scroll=Scroll(body);
        root.Children.Add(scroll);
        var cards=new List<(Image Image,string Url,int Width,Border Card)>();
        var loaded=new HashSet<Image>();
        var debounce=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(165)};
        ShopFeed.Rotation? rotation=null;
        bool busy=false;
        var timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};
        var retry=DateTimeOffset.MinValue;
        void VisibleArt()
        {
            if (!VisualActive || token.IsCancellationRequested) return;
            foreach(var (image,url,_,_) in cards)
            {
                if (!image.IsLoaded || !image.IsArrangeValid) continue;
                double y=image.TranslatePoint(new Point(),scroll).Y;
                if(y < -220 || y>scroll.ActualHeight+100)
                {
                    image.Source=null;
                    loaded.Remove(image);
                }
                else if (loaded.Add(image)) _=LoadArt(image,url,token);
            }
        }
        void Layout()
        {
            double width=Math.Max(100,scroll.ViewportWidth-2);
            int cols=Math.Clamp((int)(width/124),1,6);
            foreach(var (_,_,span,card) in cards) card.Width=Math.Max(90,Math.Floor(width/cols)*Math.Min(span,cols)-6);
            Dispatcher.InvokeAsync(VisibleArt,DispatcherPriority.Background);
        }
        void Draw()
        {
            if (rotation==null) return;
            body.Children.Clear();
            footer.Children.Clear();
            cards.Clear();
            loaded.Clear();
            if(rotation.Stale || rotation.Expires<=DateTimeOffset.UtcNow)
                footer.Children.Add(Text(T("Устаревшие данные · ","Stale data · ")+rotation.Date.Split('T')[0],10,"Warning"));
            if(Uri.TryCreate(rotation.Attribution,UriKind.Absolute,out var url) && url.Scheme=="https" && url.Host=="itemshop.gg")
                footer.Children.Add(ActionButton("Data from itemshop.gg",()=>TryAction(()=>Process.Start(
                    new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true}))));
            string query=search.Text.Trim();
            WrapPanel? row=null;
            string? last=null;
            foreach(var hit in rotation.Items.Select(item=>(item,rank:item.Terms.Min(term=>ShopFeed.Score(term,query))))
                .Where(x=>x.rank<99).OrderBy(x=>x.rank))
            {
                var item=hit.item;
                if(row==null || last!=item.Section)
                {
                    last=item.Section;
                    if(last!="") body.Children.Add(new TextBlock {Text=last,FontWeight=FontWeights.Bold,FontSize=14,
                        TextWrapping=TextWrapping.Wrap,Margin=new(4,10,0,4)});
                    row=new WrapPanel();
                    body.Children.Add(row);
                }
                var image=new Image {Stretch=Stretch.Uniform,Height=106};
                var grid=new Grid();
                grid.Children.Add(image);
                var art=new Border {Background=new LinearGradientBrush(Tint("#1465A5"),Tint("#13224C"),65),
                    CornerRadius=new(8,8,0,0),Child=grid};
                var stack=new StackPanel();
                stack.Children.Add(art);
                var title=Text(item.Name,12,"Ink",true);
                title.TextWrapping=TextWrapping.Wrap;
                title.MaxHeight=34;
                title.Margin=new(6,4,5,0);
                stack.Children.Add(title);
                var price=Text(item.Price,11,"Gain",true);
                price.Margin=new(6,1,5,0);
                stack.Children.Add(price);
                var end=Text(item.Ends,10,"Muted");
                end.Margin=new(6,0,5,5);
                stack.Children.Add(end);
                var tile=Card(stack,"Field",0);
                tile.Margin=new(3);
                tile.ToolTip=new TextBlock {Text=item.Name+"\n"+item.Contents+"\n"+item.Price+" · "+item.Ends,
                    MaxWidth=310,TextWrapping=TextWrapping.Wrap};
                cards.Add((image,item.Image,item.Width,tile));
                row.Children.Add(tile);
            }
            if(cards.Count==0) body.Children.Add(Paragraph(T("Ничего не найдено","No matches"),"Muted"));
            body.Children.Add(Paragraph("Portions of the materials used are trademarks and/or copyrighted works of Epic Games, Inc. All rights reserved by Epic. This material is not official and is not endorsed by Epic.","Muted",10));
            Layout();
        }
        async void Reload()
        {
            if(busy || offline || token.IsCancellationRequested || !VisualActive) return;
            busy=true;
            try
            {
                var result=await Task.Run(()=>ShopFeed.Load(store.Folder,Pref.Lang,token),token);
                if(token.IsCancellationRequested) return;
                rotation=result;
                Draw();
            }
            catch(Exception) when(!token.IsCancellationRequested)
            {
                body.Children.Clear();
                body.Children.Add(Paragraph(T("Магазин недоступен. Повторить — F5.","Shop unavailable. Press F5 to retry."),"Warning"));
            }
            catch(Exception) when(token.IsCancellationRequested) { }
            finally
            {
                busy=false;
                var now=DateTimeOffset.UtcNow;
                retry=rotation!=null && rotation.Expires>now && !rotation.Stale ? rotation.Expires : now.AddMinutes(2);
            }
        }
        search.TextChanged+=(_,_)=>{
            hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            debounce.Stop();
            debounce.Start();
        };
        debounce.Tick+=(_,_)=>{debounce.Stop();scroll.ScrollToTop();Draw();};
        scroll.ScrollChanged+=(_,e)=>{ if(e.ViewportWidthChange!=0) Layout(); else VisibleArt(); };
        timer.Tick+=(_,_)=>{
            if(VisualActive && DateTimeOffset.UtcNow>=retry && (rotation==null || rotation.Stale || rotation.Expires<=DateTimeOffset.UtcNow)) Reload();
        };
        body.Children.Add(Paragraph(T("Загрузка…","Loading…")));
        root.Loaded+=(_,_)=>{timer.Start();Reload();};
        root.Unloaded+=(_,_)=>{timer.Stop();debounce.Stop();};
        refreshModule=Reload;
        return root;
    }
}
