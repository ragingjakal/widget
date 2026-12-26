using System.IO;
using Microsoft.Win32;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using Side = System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    void OpenSettings()
    {
        if (settings) return;
        Save();
        settings = true;
        RenderShell();
        ShowPage(1);
        if (cache.Currency == null) Refresh();
    }

    void CloseSettings()
    {
        refreshCatalog = null;
        settings = false;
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
        Theme();
        Listen();
        Topmost = Pref.Topmost;
        TrayMenu();
        CloseSettings();
        CheckReminders();
        Refresh();
    }

    void ImportFolder(string folder)
    {
        if (!Legacy.Exists(folder))
        {
            MessageBox.Show(this,T("В этой папке нет файлов данных Python.","No Python data files found in this folder."),Title);
            return;
        }
        var prompt = T("Перенести данные Python? Совпадающие разделы текущего профиля будут заменены. Перед импортом сохранится резервная копия.",
            "Import Python data? Matching profile sections will be replaced. The current profile will be backed up first.");
        if (MessageBox.Show(this,prompt + "\n\n" + folder,Title,MessageBoxButton.YesNo,MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var (candidate, importedCache) = Legacy.Import(folder,profile,cache,VisualTreeHelper.GetDpi(this).DpiScaleX);
            if (!Save()) return;
            store.Backup();
            store.Save(candidate);
            profile = candidate;
            cache = importedCache;
            countdown.Reset();
            ApplyGeometry();
            try { store.SaveCache(cache); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { cacheFailed = true; }
            if (settings) ApplyProfile();
            else { Theme(); TrayMenu(); active = Pref.Modules[0]; }
            Dispatcher.InvokeAsync(KeepOnScreen);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,T("Проверьте папку и формат файлов.","Check the folder and file formats.") + "\n" + ex.Message,
                Title,MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    static CheckBox Check(string title, bool value) => new() { Content = title, IsChecked = value, FontSize = 11.5 };

    FrameworkElement SettingsView()
    {
        int version = pageVersion;
        var draft = Pref.Copy();
        var root = new DockPanel();
        var buttons = Columns(-1,-1.3);
        buttons.Margin = new(0,5,0,2);
        var cancel = ActionButton(T("Назад","Back"),CloseSettings);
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
            list.Children.Add(t);
        }
        Heading(T("Модули","Modules"));
        list.Children.Add(Text(Title,11,"Muted"));
        var modules = new UniformGrid { Columns = 2 };
        var boxes = new Dictionary<string,CheckBox>();
        foreach (var key in Preferences.Tabs)
        {
            var box = Check(NameOf(key),draft.Modules.Contains(key));
            boxes[key] = box;
            modules.Children.Add(box);
        }
        list.Children.Add(modules);
        void Section(string key, FrameworkElement content)
        {
            var block = new StackPanel { Margin = new(0,7,0,1) };
            var title = Text(NameOf(key),12.5,bold:true);
            title.Margin = new(2,0,0,4);
            block.Children.Add(title);
            block.Children.Add(content);
            list.Children.Add(block);
            void ToggleSection() => block.Visibility = boxes[key].IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            boxes[key].Click += (_, _) => ToggleSection();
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
        var hide = Check(T("Скрывать текст и пути","Hide text and paths"),draft.HideClips);
        privacy.Children.Add(hide);
        var notice = Text(T("До 100 записей в памяти, включая личные данные. Отключение очищает историю. Перед копированием паролей включите паузу.",
            "Up to 100 items in memory, including private data. Disabling clears history. Pause before copying passwords."),11,"Muted");
        notice.TextWrapping = TextWrapping.Wrap;
        privacy.Children.Add(notice);
        Section("clipboard",privacy);
        Heading(T("Обновления","Updates"));
        list.Children.Add(UpdatePanel());
        Heading(T("Вид и язык","Appearance and language"));
        var snowMode = Check(T("Новогодний снег","Holiday snow"),draft.Snow);
        var top = Check(T("Поверх всех окон","Always on top"), draft.Topmost);
        list.Children.Add(ThemePicker(draft));
        list.Children.Add(snowMode);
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
        var import = ActionButton(T("Импорт из Python…","Import from Python…"), () =>
        {
            var dialog = new OpenFolderDialog { Title = T("Выберите папку с данными Python","Select Python data folder") };
            if (dialog.ShowDialog(this) == true) ImportFolder(dialog.FolderName);
        });
        import.Margin = new(0,8,0,5);
        import.Background = B("Field");
        list.Children.Add(import);
        void Warn(string message)
        {
            warning.Text = message;
            warning.Visibility = Visibility.Visible;
        }
        save.Click += async (_, _) =>
        {
            draft.Modules = Pref.Modules.Concat(Preferences.Tabs).Distinct().Where(k => boxes[k].IsChecked == true).ToArray();
            if (draft.Modules.Length == 0) { Warn(T("Включите хотя бы один модуль","Enable at least one module")); return; }
            draft.Currencies = currencies.ToArray();
            draft.MetricsShown = sensors.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToArray();
            draft.ProbeGateway = probe.IsChecked == true;
            draft.Topmost = top.IsChecked == true;
            draft.Snow = snowMode.IsChecked == true;
            draft.TaskTools = taskTools.IsChecked == true;
            draft.HideClips = hide.IsChecked == true;
            if (draft.Modules.Contains("weather"))
            {
                string query = city.Text.Trim();
                if (query.Length == 0) { city.BringIntoView(); city.Focus(); Warn(T("Введите название города","Enter a city")); return; }
                if (query != Pref.City || Pref.Lat == null || Pref.Lon == null)
                {
                    save.IsEnabled = list.IsEnabled = false;
                    save.Content = T("Поиск…","Searching…");
                    draft.City = query;
                    try
                    {
                        bool found = await Feed.FindCity(draft,shutdown.Token);
                        if (pageVersion != version || shuttingDown) return;
                        if (!found) { Warn(T("Город не найден","City not found")); return; }
                    }
                    catch (Exception)
                    {
                        Warn(T("Не удалось найти город. Проверьте сеть.","City lookup failed. Check your connection."));
                        return;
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
            { Warn(T("Введите сочетание клавиш","Enter a shortcut")); return; }
            bool Commit()
            {
                profile.Settings = draft;
                if (Save()) return true;
                profile.Settings = old;
                return false;
            }
            if (!BindShortcut(draft.ViewShortcut,Commit,Warn)) { shortcut.BringIntoView(); return; }
            if (old.City != draft.City || old.Lat != draft.Lat || old.Lon != draft.Lon)
            {
                cache.Weather = null;
                try { store.SaveCache(cache); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { cacheFailed = true; }
            }
            ApplyProfile();
        };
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
        var grid = new UniformGrid { Columns = 3 };
        root.Children.Add(grid);
        var nav = Columns(28,-1,28);
        int page = 0;
        var prev = Tool("\uE76B",T("Предыдущая","Previous"), () => { page--; refreshCatalog?.Invoke(); });
        var next = Tool("\uE76C",T("Следующая","Next"), () => { page++; refreshCatalog?.Invoke(); });
        var count = Text("",11,"Muted");
        count.HorizontalAlignment = HorizontalAlignment.Center;
        Add(nav,prev,0);
        Add(nav,count,1);
        Add(nav,next,2);
        root.Children.Add(nav);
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
            void Count() => count.Text = matches.Length == 0 ? T("Ничего не найдено","No matches") :
                $"{page + 1} / {last + 1}    ·    " + T("Выбрано ","Selected ") + selected.Count;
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
