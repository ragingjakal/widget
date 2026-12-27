using System.IO;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using Side = System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    CheckBox? holidaySwitch;
    Action? restoreSnow;
    void StopHoliday()
    {
        restoreSnow = null;
        Pref.Snow = Pref.Blizzard = false;
        if (preview != null) preview.Snow = preview.Blizzard = false;
        if (holidaySwitch != null) holidaySwitch.IsChecked = false;
        snow.Blizzard=false;
        SetHoliday(false);
    }

    async Task LocateCity()
    {
        var original=Pref;
        try
        {
            var location=await Feed.Json("https://ipwho.is/?fields=success,city,latitude,longitude&lang="+Pref.Lang,shutdown.Token);
            if (!location.GetProperty("success").GetBoolean()) throw new InvalidDataException();
            var city=location.GetProperty("city").GetString();
            var lat=location.GetProperty("latitude").GetDouble();
            var lon=location.GetProperty("longitude").GetDouble();
            if (string.IsNullOrWhiteSpace(city) || lat is < -90 or > 90 || lon is < -180 or > 180)
                throw new InvalidDataException();
            if (settings || shuttingDown || original!=Pref || Pref.City.Length>0 || Pref.Lat!=null) return;
            Pref.City=city;
            Pref.Lat=lat;
            Pref.Lon=lon;
            Save();
            Refresh();
        }
        catch (Exception)
        {
            if (!settings && !shuttingDown && Pref==original && Pref.City.Length==0) OpenSettings();
        }
    }

    void OpenSettings()
    {
        if (settings) return;
        Save();
        settings = true;
        restoreSnow = Pref.Snow ? snow.Snapshot() : null;
        RenderShell();
        ShowPage(1);
        if (cache.Currency == null) Refresh();
    }

    void CloseSettings()
    {
        refreshCatalog = null;
        settings = false;
        if (preview != Pref) restoreSnow?.Invoke();
        restoreSnow = null;
        preview = null;
        holidaySwitch = null;
        Theme();
        RenderShell();
        ShowPage(-1);
    }

    void ApplyProfile()
    {
        generation++;
        errors.Clear();
        loading.Clear();
        chart = null;
        if (!Pref.Modules.Contains(active)) active = Pref.Modules[0];
        Listen();
        Topmost = Pref.Topmost;
        TrayMenu();
        CloseSettings();
        CheckReminders();
        Refresh();
    }

    static CheckBox Check(string title, bool value) => new() { Content = title, IsChecked = value, FontSize = 11.5 };

    FrameworkElement SettingsView()
    {
        int version = pageVersion;
        var draft = preview = Pref.Copy();
        var root = new DockPanel();
        var buttons = Columns(-1,-1.3);
        buttons.Margin = new(0,5,0,2);
        var cancel = ActionButton(T("Отмена","Cancel"),CloseSettings);
        cancel.Margin = new(0,0,5,0);
        cancel.Background = B("Field");
        Add(buttons,cancel,0);
        var save = ActionButton(T("Сохранить","Save"), primary:true);
        save.Height = 28;
        Add(buttons,save,1);
        Dock(root,buttons,Side.Bottom);
        var warning = Text("",11,"Warning");
        warning.Visibility = Visibility.Collapsed;
        Dock(root,warning,Side.Bottom);
        var list = new StackPanel { Margin = new(2,0,4,0) };
        root.Children.Add(Scroll(list));
        if (Pref.Modules.Contains("weather") && Pref.Lat == null)
        {
            var hint = Text(T("Укажите город ниже или отключите погоду", "Enter a city below or disable Weather"), 11, "Muted");
            hint.TextWrapping = TextWrapping.Wrap;
            list.Children.Add(hint);
        }
        void Heading(string label)
        {
            var t = Text(label, 12.5, bold:true);
            t.Margin = new(2,6,0,4);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            list.Children.Add(t);
        }
        Heading(T("Модули","Modules"));
        var boxes = new Dictionary<string,CheckBox>();
        var modules = new UniformGrid { Columns=2, MaxWidth=490 };
        modules.SizeChanged+=(_,_)=>modules.Columns=modules.ActualWidth<286 ? 1 : 2;
        foreach (var key in Preferences.Tabs)
        {
            var box=Check(NameOf(key),draft.Modules.Contains(key));
            box.Margin=new(6,3,6,3);
            AutomationProperties.SetAutomationId(box,"module-"+key);
            boxes.Add(key,box);
            modules.Children.Add(box);
        }
        list.Children.Add(Card(modules));
        void Section(string key, FrameworkElement content)
        {
            var block = new StackPanel { Margin = new(0,7,0,1) };
            var title = Text(NameOf(key),12.5,bold:true);
            title.Margin = new(2,0,0,4);
            block.Children.Add(title);
            block.Children.Add(content);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            var card = Card(block);
            card.Margin=new(0,5,0,0);
            list.Children.Add(card);
            void ToggleSection() => card.Visibility = boxes[key].IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            boxes[key].Checked += (_, _) => ToggleSection();
            boxes[key].Unchecked += (_, _) => ToggleSection();
            ToggleSection();
        }

        var currencies = draft.Currencies.ToList();
        Section("currency",CurrencyPicker(currencies));
        var location = Columns(-1,0);
        var city = new TextBox { Text = draft.City, Height = 28, ToolTip = T("Название города","City name") };
        AutomationProperties.SetName(city,T("Город","City"));
        Add(location,city,0);
        Add(location,ActionButton(T("Сброс","Reset"), () => city.Text = T("Москва","Moscow")),1);
        Section("weather",location);
        var metrics = new UniformGrid { Columns = 2 };
        var sensors = new Dictionary<string,CheckBox>();
        foreach (string key in Preferences.Metrics)
        {
            var item = Check(NameOf(key),draft.MetricsShown.Contains(key));
            sensors[key] = item;
            metrics.Children.Add(item);
        }
        Section("system",metrics);
        var probe = Check(T("Пинг шлюза каждые 2 с","Ping gateway every 2 s"), draft.ProbeGateway);
        Section("network", probe);
        Section("timer",AlarmOptions(draft));
        var taskTools = Check(T("Фильтр и отмена удаления","Filter and undo delete"),draft.TaskTools);
        Section("tasks",taskTools);
        var privacy = new StackPanel();
        var capture=Check(T("Записывать буфер","Capture clipboard"),draft.ClipConsent ?? true);
        var background=Check(T("В трее и при сворачивании","In tray and minimized"),draft.ClipBackground);
        privacy.Children.Add(capture);
        privacy.Children.Add(background);
        var hide = Check(T("Скрывать текст и пути","Hide text and paths"),draft.HideClips);
        privacy.Children.Add(hide);
        var notice = Text(T("До 100 записей в памяти, включая личные данные. Сбор не зависит от профиля. Перед копированием паролей включите паузу.",
            "Up to 100 items in memory, including private data. Capture applies to all profiles. Pause before copying passwords."),11,"Muted");
        notice.TextWrapping = TextWrapping.Wrap;
        privacy.Children.Add(notice);
        Heading(NameOf("clipboard"));
        list.Children.Add(Card(privacy));
        Heading(T("Вид и язык","Appearance and language"));
        var snowMode = holidaySwitch = Check(T("Новогодний режим","Holiday mode"),draft.Snow);
        var presses = new Queue<long>(5);
        bool pressed = false;
        snowMode.PreviewMouseLeftButtonDown += (_,_) => pressed = true;
        snowMode.PreviewMouseLeftButtonUp += (_,_) =>
            Dispatcher.InvokeAsync(() => pressed = false);
        snowMode.PreviewKeyDown += (_,e) => pressed = !e.IsRepeat && e.Key == System.Windows.Input.Key.Space;
        snowMode.LostKeyboardFocus += (_,_) => pressed = false;
        var message = Text("",11,"Gain");
        message.Visibility = Visibility.Collapsed;
        void PreviewHoliday(object sender,RoutedEventArgs args)
        {
            draft.Snow = snowMode.IsChecked == true;
            if (!draft.Snow) draft.Blizzard = false;
            snow.Blizzard = draft.Blizzard;
            SetHoliday(draft.Snow);
        }
        snowMode.Checked += PreviewHoliday;
        snowMode.Unchecked += PreviewHoliday;
        snowMode.Click += (_,_) =>
        {
            if (pressed)
            {
                long now = Environment.TickCount64;
                if (presses.TryPeek(out long first) && now-first > 1000) presses.Clear();
                presses.Enqueue(now);
            }
            pressed = false;
            draft.Blizzard = presses.Count == 5;
            if (draft.Blizzard)
            {
                presses.Clear();
                snowMode.IsChecked = true;
                message.Text = T("Метель! Выключить можно в трее.","Blizzard! Turn it off in the tray.");
            }
            message.Visibility = draft.Blizzard ? Visibility.Visible : Visibility.Collapsed;
            snow.Blizzard = draft.Blizzard;
        };
        snowMode.Unchecked += (_,_) => message.Visibility = Visibility.Collapsed;
        var top = Check(T("Поверх всех окон","Always on top"), draft.Topmost);
        list.Children.Add(ThemePicker(draft));
        list.Children.Add(snowMode);
        var snowHeight = new ComboBox
        {
            ItemsSource = new[]{T("Малый","Small"),T("Средний","Medium"),T("Большой","Large")},
            SelectedIndex = Math.Clamp(draft.SnowHeight,0,2),
            ToolTip = T("Высота сугробов","Snow depth")
        };
        AutomationProperties.SetName(snowHeight,T("Высота сугробов","Snow depth"));
        snowHeight.SelectionChanged += (_,_) => snow.Level = draft.SnowHeight = snowHeight.SelectedIndex;
        list.Children.Add(snowHeight);
        list.Children.Add(message);
        list.Children.Add(top);
        Heading(T("Только просмотр","View only"));
        var shortcutEnabled = Check(T("Глобальная клавиша","Global shortcut"),draft.ViewShortcut.Length>0);
        var shortcut = new TextBox { Height=27, MaxLength=32, IsEnabled=shortcutEnabled.IsChecked==true,
            Text=draft.ViewShortcut.Length==0 ? "Ctrl+Alt+W" : draft.ViewShortcut };
        shortcutEnabled.Click += (_,_) => shortcut.IsEnabled = shortcutEnabled.IsChecked==true;
        list.Children.Add(shortcutEnabled);
        list.Children.Add(shortcut);
        var hintText = Text(T("Ctrl или Alt + A–Z, 0–9 или F1–F11. Можно добавить Shift. Выход — щелчок по значку в трее.",
            "Ctrl or Alt + A–Z, 0–9 or F1–F11. Shift optional. Click the tray icon to exit."),11,"Muted");
        hintText.TextWrapping = TextWrapping.Wrap;
        list.Children.Add(hintText);
        if (draft.ViewShortcut.Length>0 && hotkeyId==0)
            list.Children.Add(Text(T("Клавиша недоступна","Shortcut unavailable"),11,"Warning"));
        var language = Columns(-1,-1);
        var ru = ActionButton("Русский");
        var en = ActionButton("English");
        ru.Click += (_,_) => SetLanguage("ru");
        en.Click += (_,_) => SetLanguage("en");
        void SetLanguage(string lang)
        {
            draft.Lang = lang;
            ru.Background = lang == "ru" ? B("Hover") : Brushes.Transparent;
            en.Background = lang == "en" ? B("Hover") : Brushes.Transparent;
        }
        SetLanguage(draft.Lang);
        Add(language,ru,0);
        Add(language,en,1);
        list.Children.Add(Card(language, "Back",2));
        Heading(T("Версии","Versions"));
        list.Children.Add(Card(UpdatePanel(SaveDraft), "Back", 6));
        void Warn(string message)
        {
            warning.Text = message;
            warning.Visibility = Visibility.Visible;
        }
        save.Click += async (_, _) => await SaveDraft();
        async Task<bool> SaveDraft()
        {
            draft.Modules = Preferences.Tabs.Where(k => boxes[k].IsChecked == true).ToArray();
            if (draft.Modules.Length == 0) { Warn(T("Включите хотя бы один модуль","Enable at least one module")); return false; }
            draft.Currencies = currencies.ToArray();
            draft.MetricsShown = sensors.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToArray();
            draft.ProbeGateway = probe.IsChecked == true;
            draft.Topmost = top.IsChecked == true;
            draft.Snow = snowMode.IsChecked == true;
            draft.TaskTools = taskTools.IsChecked == true;

            draft.ClipBackground = background.IsChecked==true;
            draft.HideClips = hide.IsChecked == true;
            if (draft.Modules.Contains("weather"))
            {
                string query = city.Text.Trim();
                if (query.Length == 0) { city.BringIntoView(); city.Focus(); Warn(T("Введите название города","Enter a city")); return false; }
                if (query != Pref.City || Pref.Lat == null || Pref.Lon == null)
                {
                    save.IsEnabled = list.IsEnabled = false;
                    save.Content = T("Поиск…","Searching…");
                    draft.City = query;
                    try
                    {
                        bool found = await Feed.FindCity(draft,shutdown.Token);
                        if (pageVersion != version || shuttingDown) return false;
                        if (!found) { Warn(T("Город не найден","City not found")); return false; }
                    }
                    catch (Exception)
                    {
                        Warn(T("Не удалось найти город. Проверьте сеть.","City lookup failed. Check your connection."));
                        return false;
                    }
                    finally
                    {
                        save.IsEnabled = list.IsEnabled = true;
                        save.Content = T("Сохранить","Save");
                    }
                }
            }
            draft.Width = Pref.Width;
            draft.Height = Pref.Height;
            draft.X = Pref.X;
            draft.Y = Pref.Y;
            var old = Pref;
            draft.ViewShortcut = shortcutEnabled.IsChecked==true ? shortcut.Text.Trim() : "";
            if (shortcutEnabled.IsChecked==true && draft.ViewShortcut.Length==0)
            { Warn(T("Введите сочетание клавиш","Enter a shortcut")); return false; }
            bool Commit()
            {
                if (capture.IsChecked == true && old.ClipConsent != true)
                {
                    bool agreed = MessageBox.Show(this,T(
                        "Разрешить виджету хранить до 100 скопированных записей в памяти?",
                        "Allow the widget to keep up to 100 copied items in memory?"),
                        NameOf("clipboard"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)
                        == MessageBoxResult.Yes;
                    capture.IsChecked = agreed;
                }
                draft.ClipConsent = capture.IsChecked == true;
                profile.Settings = draft;
                if (Save()) return true;
                profile.Settings = old;
                return false;
            }
            if (!BindShortcut(draft.ViewShortcut,Commit,Warn)) { shortcut.BringIntoView(); return false; }
            if (old.City != draft.City || old.Lat != draft.Lat || old.Lon != draft.Lon)
            {
                cache.Weather = null;
                try { store.SaveCache(cache); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { cacheFailed = true; }
            }
            ApplyProfile();
            return true;
        }
        return root;
    }

    FrameworkElement CurrencyPicker(List<string> selected)
    {
        var root = new StackPanel();
        var line = Columns(-1,0);
        var search = new TextBox { Height = 26 };
        var hint = Text(T("Код или название","Code or name"),11,"Muted");
        hint.IsHitTestVisible = false;
        hint.Margin = new(9,0,0,0);
        AutomationProperties.SetName(search,hint.Text);
        Add(line,search,0);
        Add(line,hint,0);
        Add(line,ActionButton(T("Сброс","Reset"), () =>
        {
            selected.Clear();
            selected.AddRange(Preferences.Defaults);
            search.Clear();
            refreshCatalog?.Invoke();
        }),1);
        root.Children.Add(line);
        var grid = new UniformGrid { Columns = 3, MaxWidth=360 };
        root.Children.Add(grid);
        var nav = Columns(28,0,28);
        nav.HorizontalAlignment=HorizontalAlignment.Center;
        int page = 0;
        var prev = Tool("\uE76B",T("Предыдущая","Previous"), () => { page--; refreshCatalog?.Invoke(); });
        var next = Tool("\uE76C",T("Следующая","Next"), () => { page++; refreshCatalog?.Invoke(); });
        var count = Text("",11,"Muted");
        count.HorizontalAlignment = HorizontalAlignment.Center;
        Add(nav,prev,0);
        Add(nav,count,1);
        Add(nav,next,2);
        var total=Text("",11,"Muted");
        total.HorizontalAlignment=HorizontalAlignment.Center;
        root.Children.Add(nav);
        root.Children.Add(total);
        var order = selected.Concat(Preferences.Defaults).Distinct().ToList();
        void Render()
        {
            var catalog = cache.Currency?.Data.Rows.ToDictionary(q => q.Code) ?? new();
            string query = search.Text.Trim();
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var matches = order.Concat(catalog.Keys).Distinct().Where(code =>
            {
                var quote = catalog.GetValueOrDefault(code);
                return $"{code} {quote?.Name} {quote?.En}".Contains(query, StringComparison.OrdinalIgnoreCase);
            }).ToArray();
            int last = Math.Max(0,(matches.Length - 1) / 9);
            page = Math.Clamp(page,0,last);
            grid.Children.Clear();
            void Count()
            {
                count.Text = matches.Length == 0 ? T("Нет","None") : $"{page+1}/{last+1}";
                total.Text = T("Выбрано ","Selected ")+selected.Count;
            }
            foreach (string code in matches.Skip(page * 9).Take(9))
            {
                var box = Check(code,selected.Contains(code));
                box.ToolTip = catalog.TryGetValue(code, out var q) ? QuoteName(q) : code;
                box.Click += (_, _) =>
                {
                    if (box.IsChecked == true) selected.Add(code);
                    else selected.Remove(code);
                    Count();
                };
                grid.Children.Add(box);
            }
            prev.IsEnabled = page > 0;
            next.IsEnabled = page < last;
            Count();
        }
        search.TextChanged += (_,_) => { page = 0; Render(); };
        refreshCatalog = Render;
        Render();
        return root;
    }
}
