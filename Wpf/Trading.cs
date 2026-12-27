using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    record Candle(DateTimeOffset At,decimal Open,decimal High,decimal Low,decimal Close);
    record Series(string Pair,string Source,Candle[] Values);
    static decimal NumberOf(JsonElement value) => decimal.Parse(value.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture);
    static string Money(decimal amount) => amount.ToString(Math.Abs(amount)>=1 ? "#,0.######" : "0.############",CultureInfo.CurrentCulture);

    static async Task<Series> Candles(string pair,int period,CancellationToken token)
    {
        string[] intervals=["1m","15m","1h","4h"];
        int[] minutes=[1,15,60,240],counts=[60,96,168,180];
        bool binance=pair.EndsWith("/USDT",StringComparison.Ordinal);
        string symbol=pair.Replace("/","").Replace("BTC","XBT");
        string url=binance
            ? $"https://api.binance.com/api/v3/klines?symbol={pair.Replace("/","")}&interval={intervals[period]}&limit={counts[period]}"
            : $"https://api.kraken.com/0/public/OHLC?pair={symbol}&interval={minutes[period]}";
        var data=await Feed.Json(url,token);
        var rows=binance ? data : data.GetProperty("result").EnumerateObject().First(p=>p.Name!="last").Value;
        var values=rows.EnumerateArray().TakeLast(counts[period]).Select(row=>new Candle(
            DateTimeOffset.FromUnixTimeSeconds(row[0].GetInt64()/(binance?1000:1)),
            NumberOf(row[1]),NumberOf(row[2]),NumberOf(row[3]),NumberOf(row[4]))).ToArray();
        if(values.Length<2 || values.Any(c=>c.Low<=0 || c.Low>Math.Min(c.Open,c.Close) || c.High<Math.Max(c.Open,c.Close)))
            throw new InvalidDataException();
        return new(pair,binance?"Binance":"Kraken",values);
    }

    record HistoryPoint(DateTimeOffset At,decimal Value);

    static async Task<HistoryPoint[]> CryptoHistory(string id,int days,CancellationToken token)
    {
        var data=await Feed.Json($"https://api.coingecko.com/api/v3/coins/{id}/market_chart?vs_currency=usd&days={days}",token);
        return data.GetProperty("prices").EnumerateArray().Select(row=>new HistoryPoint(
            DateTimeOffset.FromUnixTimeMilliseconds(row[0].GetInt64()),NumberOf(row[1]))).ToArray();
    }

    FrameworkElement TradingChartView(string code, bool crypto)
    {
        var page=new StackPanel();
        var token=moduleWork!.Token;
        string symbol=crypto
            ? code+(code is "BNB" or "TON"?"/USDT":"/USD")
            : code switch
            {
                "USD" => "USD/RUB",
                "JPY" or "CAD" or "CHF" or "CNY" => "USD/"+code,
                _ => code+"/USD"
            };
        var nav=Columns(0,-1);
        Add(nav,Tool("\uE72B",T("Назад","Back"),()=>{ chart=null; ShowPage(-1); }),0);
        Add(nav,Text(symbol,12,bold:true),1);
        page.Children.Add(nav);
        var fiatQuote=crypto?null:cache.Currency?.Data.Rows.FirstOrDefault(q=>q.Code==code);
        var coinQuote=crypto?cache.Crypto?.Data.FirstOrDefault(q=>q.Code==code):null;
        if(fiatQuote!=null)
            page.Children.Add(Paragraph($"ЦБ · {fiatQuote.Nominal} {code} = {fiatQuote.Value:F2} ₽","Muted",10));
        if(coinQuote!=null)
            page.Children.Add(Paragraph($"1 {code} = ${coinQuote.Value.ToString(coinQuote.Value>=1?"N2":"F4")}","Muted",10));
        var line=Columns(0,-1);
        line.Margin=new(0,6,0,3);
        var periods=new StackPanel {Orientation=Orientation.Horizontal};
        Add(line,periods,0);
        var modes=new StackPanel {Orientation=Orientation.Horizontal,Margin=new(6,0,0,0)};
        Add(line,modes,1);
        page.Children.Add(line);
        var price=Text("",14,"Ink",true);
        var details=Paragraph("", "Muted",10);
        var graph=new CandleGraph {Height=145,Margin=new(0,4,0,0)};
        var hover=Paragraph("","Muted",10);
        graph.Hover=c=>hover.Text=c==null?"":graph.ShowLine?$"{c.At.LocalDateTime:dd.MM HH:mm}   {Money(c.Close)}":$"{c.At.LocalDateTime:dd.MM HH:mm}   O {Money(c.Open)}   H {Money(c.High)}   L {Money(c.Low)}   C {Money(c.Close)}";
        page.Children.Add(price);
        page.Children.Add(details);
        page.Children.Add(graph);
        page.Children.Add(hover);
        int period=1;
        bool showLine=true;
        CancellationTokenSource? chartRequest=null;
        async void LoadSeries()
        {
            chartRequest?.Cancel();
            chartRequest?.Dispose();
            graph.Data=null;
            graph.History=null;
            graph.ShowLine=showLine;
            price.Foreground=B("Ink");
            hover.Text=price.Text=details.Text="";
            if(token.IsCancellationRequested) return;
            chartRequest=CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct=chartRequest.Token;
            var path=Path.Combine(store.Folder,"Markets",symbol.Replace("/","-")+period+".json");
            details.Text=T("Загрузка…","Loading…");
            try
            {
                if(symbol is "USD/RUB" or "USD/CNY") throw new InvalidDataException();
                var result=await FetchMarket(path,()=>Candles(symbol,period,ct),ct);
                if(ct.IsCancellationRequested) return;
                var series=result.Value;
                var values=series.Values;
                var last=values[^1];
                decimal change=(last.Close/values[0].Open-1)*100;
                price.Text=$"{Money(last.Close)}   {change:+0.00;-0.00;0.00}%";
                price.Foreground=B(change>=0?"Gain":"Loss");
                details.Text=$"{series.Source} · {last.At.LocalDateTime:dd.MM HH:mm} · "+
                    (result.Cached?T("кеш","cached"):T("сеть","online"));
                graph.Data=values;
            }
            catch(Exception)
            {
                if(ct.IsCancellationRequested) return;
                details.Text=T("Нет данных OHLC","OHLC unavailable");
                if(!graph.ShowLine) return;
                TimeSpan span=period switch {0=>TimeSpan.FromHours(1),1=>TimeSpan.FromDays(1),2=>TimeSpan.FromDays(7),_=>TimeSpan.FromDays(30)};
                var id=code switch
                {
                    "BTC"=>"bitcoin","ETH"=>"ethereum","SOL"=>"solana","BNB"=>"binancecoin",
                    "XRP"=>"ripple","TON"=>"the-open-network","DOGE"=>"dogecoin",_=>null
                };
                try
                {
                    HistoryPoint[] history;
                    bool cached;
                    string source;
                    if(crypto && id!=null)
                    {
                        int days=Math.Max(1,(int)span.TotalDays);
                        var result=await FetchMarket(Path.Combine(store.Folder,"Markets",$"cg-{id}-{days}.json"),
                            ()=>CryptoHistory(id,days,ct),ct);
                        (history,cached)=result;
                        source="CoinGecko · "+code+"/USD";
                    }
                    else if(fiatQuote!=null)
                    {
                        var result=await FetchMarket(Path.Combine(store.Folder,"Markets",$"cbr-{code}.json"),
                            ()=>Feed.History(fiatQuote.Id,ct),ct);
                        history=result.Value.Select(p=>new HistoryPoint(
                            new DateTimeOffset(p.Date.ToDateTime(TimeOnly.MinValue)),(decimal)p.Value)).ToArray();
                        cached=result.Cached;
                        source=$"CBR · {fiatQuote.Nominal} {code}/RUB";
                    }
                    else return;
                    if(ct.IsCancellationRequested) return;
                    history=history.Where(p=>p.At>=DateTimeOffset.Now-span && p.Value>0).ToArray();
                    if(history.Length<2) { details.Text=T("Недостаточно данных за период","Not enough data for this period"); return; }
                    var last=history[^1];
                    price.Text=Money(last.Value);
                    details.Text=$"{source} · {last.At.LocalDateTime:dd.MM HH:mm} · "+
                        (cached?T("кеш","cached"):T("сеть","online"));
                    graph.History=history;
                    graph.InvalidateVisual();
                }
                catch(Exception) { if(!ct.IsCancellationRequested) details.Text=T("История недоступна","History unavailable"); }
            }
        }
        foreach(bool isLine in new[]{true,false})
        {
            var button=ActionButton(isLine?T("Линия","Line"):T("Свечи","Candles"),()=>{
                if(showLine==isLine) return;
                showLine=isLine;
                modes.Children[0].SetValue(Control.BackgroundProperty,B(showLine?"Hover":"Back"));
                modes.Children[1].SetValue(Control.BackgroundProperty,B(showLine?"Back":"Hover"));
                LoadSeries();
            });
            button.Padding=new(4,0,4,0);
            button.FontSize=11;
            button.Background=B(isLine?"Hover":"Back");
            modes.Children.Add(button);
        }
        string[] labels=Pref.Lang=="ru"?["1ч","24ч","7д","30д"]:["1h","24h","7d","30d"];
        foreach(var label in labels)
        {
            int index=periods.Children.Count;
            var button=ActionButton(label,()=>{
                period=index;
                foreach(Button choice in periods.Children)
                    choice.Background=choice.Content as string==label?B("Hover"):Brushes.Transparent;
                LoadSeries();
            });
            button.Padding=new(4,0,4,0);
            button.FontSize=11;
            if(index==period) button.Background=B("Hover");
            periods.Children.Add(button);
        }
        refreshModule=LoadSeries;
        page.Loaded+=(_,_)=>LoadSeries();
        page.Unloaded+=(_,_)=>{ chartRequest?.Cancel(); chartRequest?.Dispose(); chartRequest=null; };
        return Scroll(page);
    }

    static async Task<(T Value,bool Cached)> FetchMarket<T>(string path,Func<Task<T>> request,CancellationToken token) where T:class
    {
        try
        {
            var data=await Task.Run(request,token);
            token.ThrowIfCancellationRequested();
            try { Storage.Atomic(path,JsonSerializer.SerializeToUtf8Bytes(data)); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
            return (data,false);
        }
        catch(Exception) when(!token.IsCancellationRequested && File.Exists(path) && new FileInfo(path).Length<512000)
        {
            return (JsonSerializer.Deserialize<T>(await File.ReadAllBytesAsync(path,token))??throw new InvalidDataException(),true);
        }
    }

    sealed class CandleGraph : FrameworkElement
    {
        Candle[]? data;
        public Candle[]? Data {get=>data;set {data=value; InvalidateVisual();}}
        public Action<Candle?>? Hover;
        public bool ShowLine;
        public HistoryPoint[]? History;
        int cursor=-1;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if(ActualWidth<=0) return;
            if(History is {Length:>0} history)
            {
                var point=history[Math.Clamp((int)(e.GetPosition(this).X/ActualWidth*history.Length),0,history.Length-1)];
                Hover?.Invoke(new(point.At,0,0,0,point.Value));
                return;
            }
            if(data==null) return;
            cursor=Math.Clamp((int)(e.GetPosition(this).X/ActualWidth*data.Length),0,data.Length-1);
            Hover?.Invoke(data[cursor]);
            InvalidateVisual();
        }
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            cursor=-1;
            Hover?.Invoke(null);
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRoundedRectangle(B("Back"),null,new Rect(RenderSize),7,7);
            if(ShowLine)
            {
                var values=History?.Select(p=>p.Value).ToArray() ?? data?.Select(c=>c.Close).ToArray();
                if(values is not {Length:>=2} || ActualWidth<=0) return;
                decimal min=values.Min(),max=values.Max();
                Point At(int i)=>new(ActualWidth*(i+.5)/values.Length,
                    max==min?ActualHeight/2:6+(ActualHeight-12)*(double)((max-values[i])/(max-min)));
                var pen=new Pen(B("Ink"),1.5);
                for(int i=1;i<values.Length;i++) dc.DrawLine(pen,At(i-1),At(i));
                if(cursor>=0 && cursor<values.Length) dc.DrawEllipse(B("Ink"),null,At(cursor),3,3);
                return;
            }
            if(data==null || ActualWidth<=0) return;
            decimal low=data.Min(c=>c.Low),high=data.Max(c=>c.High);
            double Y(decimal v)=>6+(ActualHeight-12)*(double)((high-v)/Math.Max(.000000000001m,high-low));
            double dx=ActualWidth/data.Length;
            for(int i=0;i<data.Length;i++)
            {
                var c=data[i];
                double x=dx*(i+.5);
                var color=c.Close>=c.Open?Brushes.MediumSeaGreen:Brushes.IndianRed;
                if(i==cursor) dc.DrawLine(new Pen(B("Muted"),1),new(x,0),new(x,ActualHeight));
                dc.DrawLine(new Pen(color,Math.Min(1,dx*.7)),new(x,Y(c.High)),new(x,Y(c.Low)));
                dc.DrawRectangle(color,null,new Rect(x-dx*.36,Math.Min(Y(c.Open),Y(c.Close)),dx*.72,Math.Max(1,Math.Abs(Y(c.Close)-Y(c.Open)))));
            }
        }
    }
}
