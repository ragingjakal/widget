using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    static readonly string[] Fiat=["USD","EUR","RUB","GBP","JPY","CNY","CAD","CHF","AUD"];
    static readonly string[] Coins=["BTC","ETH","SOL","BNB","XRP","TON","ADA","DOGE","LTC"];
    record Candle(DateTimeOffset At,decimal Open,decimal High,decimal Low,decimal Close);
    record Series(string Pair,string Source,Candle[] Values);
    record Conversion(DateTimeOffset At,Dictionary<string,decimal> Rates);

    static decimal NumberOf(JsonElement value) => decimal.Parse(value.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture);
    static string Money(decimal amount) => amount.ToString(Math.Abs(amount)>=1 ? "#,0.######" : "0.############",CultureInfo.CurrentCulture);
    static async Task<Conversion> Rates(CancellationToken token)
    {
        var response=await Feed.Json("https://api.coinbase.com/v2/exchange-rates?currency=USD",token);
        var rates=response.GetProperty("data").GetProperty("rates");
        var result=new Dictionary<string,decimal> {["USD"]=1};
        foreach(string symbol in Fiat.Concat(Coins))
            if(rates.TryGetProperty(symbol,out var value) && NumberOf(value)>0) result[symbol]=NumberOf(value);
        if(result.Count<2) throw new InvalidDataException();
        return new(DateTimeOffset.UtcNow,result);
    }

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

    FrameworkElement TradingView(bool crypto)
    {
        var page=new StackPanel();
        var token=moduleWork!.Token;
        string[] symbols=Fiat.Concat(Coins).ToArray();
        ComboBox Pick(string[] options,string initial,string name)
        {
            var picker=new ComboBox {ItemsSource=options,SelectedItem=initial,Height=27,IsEditable=true,
                IsTextSearchEnabled=true,IsTextSearchCaseSensitive=false,ToolTip=name};
            System.Windows.Automation.AutomationProperties.SetName(picker,name);
            return picker;
        }
        var from=Pick(symbols,crypto?"BTC":"USD",T("Из валюты","From"));
        var to=Pick(symbols,crypto?"USD":"RUB",T("В валюту","To"));
        var amount=new TextBox {Text="1",Height=27,MaxLength=27};
        var output=new TextBox {Height=27,MaxLength=27};
        var converter=Columns(-1,34,-1);
        converter.RowDefinitions.Add(new());
        converter.RowDefinitions.Add(new());
        Add(converter,from,0);
        Add(converter,to,2);
        Add(converter,amount,0,1);
        Add(converter,output,2,1);
        bool changing=false,reverse=false;
        Conversion? rates=null;
        var stamp=Paragraph("","Muted",10);
        bool cached=false;
        void Calculate()
        {
            if(changing) return;
            changing=true;
            var input=reverse?output:amount;
            var target=reverse?amount:output;
            var a=(reverse?to:from).SelectedItem as string;
            var b=(reverse?from:to).SelectedItem as string;
            try
            {
                target.Clear();
                if(rates==null || a==null || b==null || !rates.Rates.TryGetValue(a,out var left) ||
                    !rates.Rates.TryGetValue(b,out var right)) return;
                string prefix=cached?T("Кеш · ","Cache · "):"";
                if(a!="USD" && b!="USD" && a!=b) prefix+=T("≈ Кросс · ","≈ Cross · ");
                stamp.Text=prefix+T("Coinbase · получено ","Coinbase · fetched ")+rates.At.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
                if(decimal.TryParse(input.Text.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number))
                {
                    decimal converted=number/left*right;
                    target.Text=converted.ToString(Math.Abs(converted)>=1?"0.######":"0.###############");
                }
            }
            catch(OverflowException) { stamp.Text=T("Слишком большая сумма","Amount too large"); }
            finally { changing=false; }
        }
        amount.TextChanged+=(_,_)=>{if(!changing){reverse=false; Calculate();}};
        output.TextChanged+=(_,_)=>{if(!changing){reverse=true; Calculate();}};
        from.SelectionChanged+=(_,_)=>Calculate();
        to.SelectionChanged+=(_,_)=>Calculate();
        var swap=ActionButton("⇄",()=>{
            changing=true;
            (from.SelectedItem,to.SelectedItem)=(to.SelectedItem,from.SelectedItem);
            changing=false;
            Calculate();
        },T("Поменять местами","Swap"));
        Grid.SetRowSpan(swap,2);
        Add(converter,swap,1);
        page.Children.Add(converter);
        page.Children.Add(stamp);
        var pairs=crypto ? Coins.Select(x=>x+(x is "BNB" or "TON"?"/USDT":"/USD")).Concat(["ETH/BTC","BTC/EUR","SOL/EUR"]).ToArray()
            : new[]{"EUR/USD","GBP/USD","USD/JPY","EUR/GBP","USD/CAD","USD/CHF","AUD/USD","USD/RUB","USD/CNY"};
        var pair=Pick(pairs,pairs[0],T("Поиск пары","Search pair"));
        var line=Columns(-1,0);
        line.Margin=new(0,6,0,3);
        Add(line,pair,0);
        var periods=new StackPanel {Orientation=Orientation.Horizontal};
        Add(line,periods,1);
        page.Children.Add(line);
        var price=Text("",14,"Ink",true);
        var details=Paragraph("", "Muted",10);
        var graph=new CandleGraph {Height=145,Margin=new(0,4,0,0)};
        var hover=Paragraph("","Muted",10);
        graph.Hover=c=>hover.Text=c==null?"":$"{c.At.LocalDateTime:dd.MM HH:mm}   O {Money(c.Open)}   H {Money(c.High)}   L {Money(c.Low)}   C {Money(c.Close)}";
        page.Children.Add(price);
        page.Children.Add(details);
        page.Children.Add(graph);
        page.Children.Add(hover);
        var list=new StackPanel();
        page.Children.Add(list);
        var legacy=new Expander {Header=crypto?T("Другие котировки","More quotes"):T("Курсы ЦБ и история","CBR rates and history"),
            Foreground=B("Ink"),Margin=new(0,8,0,4)};
        legacy.Expanded+=(_,_)=>{
            legacy.Content=crypto?CryptoView():RatesView();
            ((FrameworkElement)legacy.Content).Height=220;
        };
        page.Children.Add(legacy);
        int period=1;
        CancellationTokenSource? chartRequest=null;
        void Spot(string symbol)
        {
            if(rates!=null && rates.Rates.TryGetValue(symbol.Split('/')[1],out var value))
                price.Text=symbol+"   "+Money(value);
        }
        async void LoadSeries()
        {
            chartRequest?.Cancel();
            chartRequest?.Dispose();
            graph.Data=null;
            price.Foreground=B("Ink");
            hover.Text=price.Text=details.Text="";
            if(pair.SelectedItem is not string symbol || token.IsCancellationRequested) return;
            if(symbol is "USD/RUB" or "USD/CNY")
            {
                Spot(symbol);
                graph.Visibility=Visibility.Collapsed;
                details.Text=T("Coinbase · только курс, OHLC недоступны","Coinbase · spot only, OHLC unavailable");
                return;
            }
            graph.Visibility=Visibility.Visible;
            chartRequest=CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct=chartRequest.Token;
            var path=Path.Combine(store.Folder,"Markets",symbol.Replace("/","-")+period+".json");
            details.Text=T("Загрузка…","Loading…");
            try
            {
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
            catch(Exception) { if(!ct.IsCancellationRequested) details.Text=T("Нет данных OHLC","OHLC unavailable"); }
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
        pair.SelectionChanged+=(_,_)=>LoadSeries();
        bool loadingRates=false;
        async void Reload()
        {
            if(offline || loadingRates || token.IsCancellationRequested) return;
            loadingRates=true;
            LoadSeries();
            try
            {
                var result=await FetchMarket(Path.Combine(store.Folder,"Markets","conversion.json"),()=>Rates(token),token);
                if(token.IsCancellationRequested) return;
                rates=result.Value;
                cached=result.Cached;
                Calculate();
                if(pair.SelectedItem is "USD/RUB" or "USD/CNY") Spot((string)pair.SelectedItem);
                list.Children.Clear();
                foreach(var code in crypto?Coins:Fiat.Where(code=>code!="USD"))
                    if(rates.Rates.TryGetValue(code,out var value))
                    {
                        var button=ActionButton(crypto?$"{code}   {Money(1/value)} USD":$"1 USD   {Money(value)} {code}",()=>{
                            from.SelectedItem=crypto?code:"USD";
                            to.SelectedItem=crypto?"USD":code;
                            var match=pairs.FirstOrDefault(x=>x.Split('/').Contains(code));
                            if(match!=null) pair.SelectedItem=match;
                        });
                        list.Children.Add(button);
                    }
            }
            catch(Exception) { if(!token.IsCancellationRequested) stamp.Text=T("Курсы недоступны","Rates unavailable"); }
            finally { loadingRates=false; }
        }
        refreshModule=Reload;
        page.Loaded+=(_,_)=>Reload();
        page.Unloaded+=(_,_)=>chartRequest?.Dispose();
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
        int cursor=-1;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if(data==null || ActualWidth<=0) return;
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
