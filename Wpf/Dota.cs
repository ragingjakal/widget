using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;
using Side = System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    const string Midway = "https://battlepass.ru/dota2/temnyy-karnaval/balagan-bezumiya/";
    sealed record Hero(string Name, string Alias, string? Asset = null)
    {
        public string Slug => Name.ToLowerInvariant().Replace("&","and").Replace(' ','-');
        public string Portrait => Asset ?? Slug.Replace('-','_');
        public bool Matches(string query) => Name.Contains(query,StringComparison.OrdinalIgnoreCase)
            || Alias.Contains(query,StringComparison.OrdinalIgnoreCase);
    }

    static readonly Hero[] Heroes = [
        new("Arc Warden","арк варден"), new("Axe","акс"), new("Bex & Bogg","бекс и богг","bex"),
        new("Crystal Maiden","цм кристал мейден"), new("Dark Seer","дарк сир"),
        new("Dawnbreaker","даунбрейкер"), new("Dazzle","даззл"), new("Gyrocopter","гирокоптер"),
        new("Hoodwink","белка худвинк"), new("Invoker","инвокер"), new("Keeper of the Light","котл кипер"),
        new("Kez","кез"), new("Kunkka","кунка"), new("Largo","ларго"),
        new("Legion Commander","лк легионка"), new("Lina","лина"), new("Marci","марси"),
        new("Mars","марс"), new("Mirana","мирана"), new("Muerta","муэрта"), new("Oracle","оракл"),
        new("Snapfire","бабка снэпфаер снапфаер"), new("Sniper","снайпер"), new("Spirit Breaker","бара"),
        new("Techies","минёр течис"), new("Timbersaw","тимбер","shredder"),
        new("Troll Warlord","тролль"), new("Ursa","урса"), new("Venomancer","веномансер"),
        new("Void Spirit","войд спирит"), new("Windranger","вр виндрангер","windrunner")
    ];

    // One session-local copy per hero. No game assets shipped with the widget.
    static readonly HttpClient portraits = new(new HttpClientHandler
        { AllowAutoRedirect = false, MaxConnectionsPerServer = 3, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 512 * 1024 };
    readonly Dictionary<string,Task<BitmapSource?>> portraitCache = new();
    string heroQuery = "";
    Hero? lastHero;

    static async Task<BitmapSource?> Portrait(string asset,CancellationToken token)
    {
        try
        {
            var bytes = await portraits.GetByteArrayAsync(
                $"https://cdn.cloudflare.steamstatic.com/apps/dota2/images/dota_react/heroes/{asset}.png",token);
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 96;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; }
    }

    FrameworkElement DotaView()
    {
        var root = new DockPanel();
        var title = Columns(-1,0);
        Add(title,Text(T("Балаган безумия","Midway of Madness"),13,bold:true),0);
        var note = Text(T("Сборки и статистика открываются в браузере. Актуальность — на сайте.",
            "Builds and stats open in your browser. Check freshness on the site."),11,"Muted");
        note.TextWrapping = TextWrapping.Wrap;
        void Open(string path)
        {
            if (offline) return;
            try { Process.Start(new ProcessStartInfo(Midway+path) { UseShellExecute = true }); }
            catch (Exception) { note.Text = T("Не удалось открыть браузер. ","Browser unavailable. ")+Midway+path; }
        }
        Add(title,ActionButton("Battlepass.ru ↗",()=>Open("geroi"),Midway+"geroi"),1);
        Dock(root,title,Side.Top);
        var search = new TextBox { Text = heroQuery, Height = 27, MaxLength = 48 };
        var row = Columns(0,-1,0);
        Add(row,Text(T("Герой  ","Hero  ")),0);
        Add(row,search,1);
        Add(row,ActionButton("×",()=>search.Clear(),T("Очистить","Clear")),2);
        Dock(root,row,Side.Top);
        var body = new StackPanel();
        var scroll = Scroll(body);
        root.Children.Add(scroll);
        var links = new WrapPanel();
        void Link(string label,string path)
        {
            var b = ActionButton(label,()=>Open(path),Midway+path);
            b.FontSize = 11;
            links.Children.Add(b);
        }
        Link(T("Шестерёнки","Cogs"),"uluchsheniya");
        Link(T("Реликвии","Relics"),"relikvii");
        Link(T("Сувениры","Souvenirs"),"suveniry");
        Link(T("Примочки","Upgrades"),"primochki");
        Link(T("Предметы","Items"),"predmety");
        body.Children.Add(links);
        body.Children.Add(note);
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Columns=1 };
        body.Children.Add(cards);
        cards.SizeChanged += (_,_) => cards.Columns = Math.Max(1,(int)(cards.ActualWidth/204));
        void Filter()
        {
            cards.Children.Clear();
            scroll.ScrollToTop();
            foreach (var hero in Heroes.Where(h=>h.Matches(heroQuery.Trim())).OrderByDescending(h=>h==lastHero))
            {
                var line = Columns(46,-1,18);
                var tile = new Border { Width=42, Height=25, Background=B("Line"), CornerRadius=new(4),
                    Child=IconText("\uE91B",13,"Muted") };
                if (!offline) tile.Loaded += async (_,_) =>
                {
                    if (!portraitCache.TryGetValue(hero.Portrait,out var pending))
                        portraitCache[hero.Portrait] = pending = Portrait(hero.Portrait,shutdown.Token);
                    if (await pending is {} bitmap) tile.Child = new Image { Source=bitmap };
                };
                Add(line,tile,0);
                Add(line,Text(" "+hero.Name,12,bold:true),1);
                Add(line,Text("↗",13,"Muted"),2);
                var path = "geroi/"+hero.Slug;
                var button = ActionButton(line,()=> { lastHero=hero; Open(path); Filter(); },hero.Name+" · "+Midway+path);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Height = 36;
                var card = Card(button,hero==lastHero?"Hover":"Field",2);
                card.Margin = new(2);
                cards.Children.Add(card);
            }
            if (cards.Children.Count == 0) cards.Children.Add(Text(T("Герой не найден","No heroes found")));
        }
        search.TextChanged += (_,_) => { heroQuery=search.Text; Filter(); };
        search.KeyDown += (_,e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && cards.Children.Count==1 &&
                cards.Children[0] is Border { Child: Button b }) b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Filter();
        return root;
    }
}
