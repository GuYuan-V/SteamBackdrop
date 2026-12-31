using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SteamMhConfigTool;

class Exports
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return; }
        throw new Exception("Invalid export should have been rejected");
    }

    static void CheckUninstall(string root, string template, string single, string folder,
        string primary, string second, string legacy)
    {
        const string blue = "Cyber-Blue";
        string Bundle(string steam) => Path.Combine(steam, "steamui", "steam_mh_static", "bundle.json");
        string Entry(string steam) => Path.Combine(steam, "steamui", "index.html");
        var draft = Path.Combine(root, "packs", second, "config.json");
        string originalDraft = File.ReadAllText(draft);

        // Both installations are disposable copies created by this test run.
        var before = SteamUninstall.Inspect(single);
        Check(before.Installed && before.Names.SequenceEqual([primary]), "Single export detected");
        string originalCss = Path.Combine(Directory.CreateDirectory(Path.Combine(single, "steamui", "css")).FullName, "library.css");
        File.WriteAllText(originalCss, ".native{color:gray}");
        string entry = Entry(single);
        var originalBytes = File.ReadAllBytes(entry);
        File.SetLastWriteTimeUtc(entry, DateTime.UtcNow.AddDays(-1));
        var entryTime = File.GetLastWriteTimeUtc(entry);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Bundle(single)), "bootstrap.js"), "// old");
        var upgrade = new SteamImport(single, root, primary);
        using (File.OpenRead(entry))
        using (File.OpenRead(originalCss))
            upgrade.Publish(new ThemeConfigData { globalDarkness = 63 });
        Check(upgrade.LoaderChanged && ModePatchManager.HasEntry(single), "Upgrade loader without replacing entry");
        Check(File.ReadAllBytes(entry).SequenceEqual(originalBytes) && File.GetLastWriteTimeUtc(entry) == entryTime &&
            File.ReadAllText(originalCss) == ".native{color:gray}", "Upgrade touched original Steam files");
        string current = File.ReadAllText(Bundle(single));
        Reject(() => before.Remove(root, null));
        var one = SteamUninstall.Inspect(single);
        Check(one.Names.SequenceEqual([primary]), "Same-name import replaces the sole pack");
        try { one.Remove(root, primary); throw new Exception("Removed the last theme without full uninstall"); }
        catch (InvalidOperationException) { }
        Check(File.ReadAllText(Bundle(single)) == current, "Rejected removals changed the installation");

        // Importing the default wallpaper twice gives both themes the same live media URL.
        new SteamImport(folder, root, primary).Publish(new ThemeConfigData { globalDarkness = 37 });
        string assets = Path.GetDirectoryName(Bundle(folder));
        string shared = Directory.GetFiles(Path.Combine(assets, "media"), "live-*.svg").Single();
        var state = SteamUninstall.Inspect(folder);
        Check(state.Names.Length == 3 && state.Names.Contains(second), "Three installed packs");
        string prior = File.ReadAllText(Bundle(folder));
        using var oldCatalog = JsonDocument.Parse(prior);
        string style = Path.Combine(assets, oldCatalog.RootElement.GetProperty("styleFile").GetString());
        string personalStyle = Path.Combine(assets, "styles", "mine.css");
        File.WriteAllText(personalStyle, "personal");
        string backup = state.Remove(root, primary);
        Check(!File.Exists(style) && File.Exists(Path.Combine(backup, Path.GetRelativePath(folder, style))) &&
            Directory.GetFiles(Path.Combine(assets, "styles"), "override-*.css").Length == 2, "Only uninstalled pack CSS archived");
        Check(File.ReadAllText(Bundle(backup)) == prior, "Per-theme backup");
        Check(File.Exists(shared), "Shared wallpaper must remain installed");
        using var remaining = JsonDocument.Parse(File.ReadAllText(Bundle(folder)));
        var data = remaining.RootElement;
        var names = data.GetProperty("packs").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToArray();
        Check(names.Length == 2 && names.Contains(blue) && names.Contains(second), "Other packs preserved");
        Check(data.GetProperty("varsCss").GetString().Contains(Path.GetFileName(shared)), "Remaining default uses shared wallpaper");
        string savedBundle = File.ReadAllText(Bundle(folder));
        string stamp = Path.Combine(assets, "revision.json");
        string savedMarker = File.ReadAllText(stamp);
        using (var locked = File.Open(shared, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(() => SteamUninstall.Inspect(folder).Remove(root, blue));
        Check(File.Exists(shared) && File.ReadAllText(Bundle(folder)) == savedBundle && File.ReadAllText(stamp) == savedMarker,
            "Locked wallpaper should roll back catalog and marker");
        string last = SteamUninstall.Inspect(folder).Remove(root, blue);
        Check(!File.Exists(shared) && File.Exists(Path.Combine(last, Path.GetRelativePath(folder, shared))),
            "Archive shared wallpaper only after its last user is removed");
        using var reduced = JsonDocument.Parse(File.ReadAllText(Bundle(folder)));
        data = reduced.RootElement;
        var packs = data.GetProperty("packs");
        Check(packs.GetArrayLength() == 1 && data.GetProperty("defaultPack").GetString() == second, "Fallback default");
        foreach (string key in new[] { "name", "varsCss", "themeCss", "customCss", "effectsHtml", "videos" })
            Check(JsonElement.DeepEquals(data.GetProperty(key), packs[0].GetProperty(key)), "Stale root field " + key);
        using var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(assets, "revision.json")));
        Check(data.GetProperty("rev").GetString() != remaining.RootElement.GetProperty("rev").GetString() &&
            marker.RootElement.GetProperty("rev").GetString() == data.GetProperty("rev").GetString(), "Removal revision");

        const string extra = "<script src=\"/other.js\"></script></body>";
        string changed = File.ReadAllText(Entry(folder)).Replace("</body>", extra);
        var stale = SteamUninstall.Inspect(folder);
        File.WriteAllText(Entry(folder), changed);
        Reject(() => stale.Remove(root, null));
        string personal = Path.Combine(assets, "media", "mine.jpg");
        File.WriteAllText(personal, "personal");
        File.WriteAllText(Path.Combine(assets, "notes.txt"), "notes");
        string full = SteamUninstall.Inspect(folder).Remove(root, null);
        Check(File.ReadAllText(personalStyle) == "personal" &&
            Directory.GetFiles(Path.Combine(assets, "styles"), "override-*.css").Length == 0, "Uninstall CSS ownership");
        Check(File.ReadAllText(Entry(full)) == changed && File.Exists(Bundle(full)), "Full uninstall backup");
        foreach (string file in new[] { "bootstrap.js", "theme_runtime.js", "revision.json" })
            Check(!File.Exists(Path.Combine(assets, file)) && File.Exists(Path.Combine(Path.GetDirectoryName(Bundle(full)), file)),
                "Missing backup or leftover " + file);
        Check(File.ReadAllText(Entry(folder)) == template.Replace("</body>", extra), "Only our entry should be removed");
        Check(!SteamUninstall.Inspect(folder).Installed && !File.Exists(Bundle(folder)), "Uninstall detected");
        Check(File.ReadAllText(personal) == "personal" && File.ReadAllText(Path.Combine(assets, "notes.txt")) == "notes",
            "Unrelated files changed");
        Check(File.ReadAllText(draft) == originalDraft && File.ReadAllText(Path.Combine(root, "packs", second, "backgrounds", "main.mp4")) == "video",
            "Draft changed during uninstall");

        Directory.CreateDirectory(Path.GetDirectoryName(Bundle(legacy)));
        const string oldTag = """<script src="/steam_mh_static/bootstrap.js"></script><!-- STEAM-MH-STATIC -->""";
        File.WriteAllText(Entry(legacy), template.Replace("</head>", oldTag + "</head>"));
        File.WriteAllText(Bundle(legacy), """{"rev":123,"themeCss":"body{}","varsCss":":root{}"}""");
        var bg = Directory.CreateDirectory(Path.Combine(legacy, "steamui", "steam_mh_bg")).FullName;
        File.WriteAllText(Path.Combine(bg, "main.jpg"), "wallpaper");
        File.WriteAllText(Path.Combine(bg, "personal.png"), "personal");
        var old = SteamUninstall.Inspect(legacy);
        Check(old.Installed, "Unversioned single theme not detected");
        string archived = old.Remove(root, null);
        Check(!File.Exists(Path.Combine(bg, "main.jpg")) && File.ReadAllText(Path.Combine(bg, "personal.png")) == "personal" &&
            File.ReadAllText(Path.Combine(archived, "steamui", "steam_mh_bg", "main.jpg")) == "wallpaper", "Legacy media ownership");
        Check(File.ReadAllText(Entry(legacy)) == template && !SteamUninstall.Inspect(legacy).Installed, "Legacy removal");
    }

    static void Render(Window view, string file)
    {
        var content = (FrameworkElement)view.Content;
        var size = new Size(view.Width - 16, view.Height - 39);
        content.Measure(size);
        content.Arrange(new Rect(size));
        content.UpdateLayout();
        var surface = new DrawingVisual();
        using (var canvas = surface.RenderOpen())
        {
            canvas.DrawRectangle(view.Background, null, new Rect(size));
            canvas.DrawRectangle(new VisualBrush(content), null, new Rect(content.Margin.Left, content.Margin.Top,
                content.ActualWidth, content.ActualHeight));
        }
        var bmp = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(surface);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(file);
        png.Save(stream);
    }

    static void CheckStyles(string steam, string temp)
    {
        // Only use a synthetic selection. Never access the system clipboard.
        const string picked = """
            @media (min-width: 400px) { .row:nth-of-type(2) > .title { color: red; width: 504px; } }
            .other { color: green; }
            """;
        Reject(() => new StyleBrowserPane(steam, ".selector-only").Dispose());
        var browser = new StyleBrowserPane(steam, picked);
        string result = "";
        browser.InsertRequested += css => result = css;
        var host = new Window {
            Content = browser, Width = 1160, Height = 740, Background = Brushes.Black,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -25000, Top = -25000,
            ShowActivated = false, ShowInTaskbar = false
        };
        try
        {
            host.Show();
            host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            var list = (ListBox)browser.FindName("Matches");
            Check(list.Items.Count == 2, "Selection source must not include unrelated Steam files");
            var props = (StackPanel)browser.FindName("Properties");
            var input = (TextBox)((Grid)props.Children[0]).Children[1];
            input.Text = "#0088ff !important";
            Render(host, Path.Combine(temp, "selected.png"));
            ((Button)browser.FindName("Insert")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally
        {
            host.Close();
            browser.Dispose();
        }
        Check(result.Contains("@media (min-width: 400px)") && result.Contains(".row:nth-of-type(2) > .title") &&
            result.Contains("color: #0088ff !important;") && !result.Contains("504px") && !result.Contains(".other"),
            "Only the edited property should be inserted with its original selector and condition");
    }

    static void CheckSteamWindowSelection()
    {
        var main = new SteamWindowInfo(1, "Steam", false);
        var friends = new SteamWindowInfo(2, "好友列表", false);
        var english = new SteamWindowInfo(3, "Friends List", true);
        var chat = new SteamWindowInfo(4, "聊天", false);
        var settings = new SteamWindowInfo(5, "Steam Settings", false);
        SteamWindowInfo[] open = [main, friends, chat, settings];
        Check(SteamWindowInfo.Choose([main], main.Handle, SteamView.Friends) == null,
            "A missing friends window must not mirror the library");
        Check(SteamWindowInfo.Choose(open, main.Handle, SteamView.Friends) == friends &&
            SteamWindowInfo.Choose(open, friends.Handle, SteamView.Library) == main &&
            SteamWindowInfo.Choose(open, main.Handle, SteamView.Settings) == settings,
            "A changed shortcut must switch targets even with an unchanged window list");
        Check(SteamWindowInfo.Choose(open, friends.Handle, SteamView.Any) == friends &&
            SteamWindowInfo.Choose([main, english, friends], english.Handle, SteamView.Friends) == friends &&
            SteamWindowInfo.Choose([main, english], main.Handle, SteamView.Friends) == english,
            "Keep manual selection, prefer visible windows and recognize minimized English titles");
        Check(SteamWindowInfo.Choose(open, main.Handle, SteamView.Chat) == chat &&
            SteamWindowInfo.Choose([main, friends], main.Handle, SteamView.Chat) == null &&
            SteamWindowInfo.Choose([chat, new(6, "Steam Chat", false)], main.Handle, SteamView.Chat) == null,
            "Missing or ambiguous chats require user selection");
    }

    static void CheckStyleReload(string temp)
    {
        // Enter the WPF dispatcher before the first await so controls stay on the STA.
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => frame.Continue = false;
        var work = dispatcher.InvokeAsync<Task>(() => CheckStyleReloadAsync(temp)).Task.Unwrap();
        work.GetAwaiter().OnCompleted(() => dispatcher.InvokeAsync(() => { frame.Continue = false; }));
        timeout.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timeout.Stop(); }
        Check(work.IsCompleted, "Timed out while refreshing original CSS");
        work.GetAwaiter().GetResult();
    }

    static async Task CheckStyleReloadAsync(string temp)
    {
        await CheckNavigationStylesAsync(temp);
        string steam = Path.Combine(temp, "style-reload");
        string dir = Directory.CreateDirectory(Path.Combine(steam, "steamui", "css")).FullName;
        string file = Path.Combine(dir, "a.css");
        const string initial = ".friendlist .name { color: red; } .chat { width: 88px; }";
        File.WriteAllText(file, initial);
        File.WriteAllText(Path.Combine(dir, "b.css"), ".friendlist .avatar { height: 32px; }");

        using var pane = new StyleBrowserPane(steam);
        var shortcuts = (ComboBox)pane.FindName("Shortcuts");
        var files = (ComboBox)pane.FindName("Files");
        var query = (TextBox)pane.FindName("Query");
        var matches = (ListBox)pane.FindName("Matches");
        var original = (TextBox)pane.FindName("Original");
        var areaChanges = new List<string>();
        pane.ShortcutChanged += term => areaChanges.Add(term);
        void Choose(string term) => shortcuts.SelectedItem = shortcuts.Items.Cast<ComboBoxItem>()
            .Single(item => (string)item.Tag == term);
        static Grid FirstRow(StyleBrowserPane p) => (Grid)((StackPanel)p.FindName("Properties")).Children[0];
        static TextBox Input(StyleBrowserPane p) => (TextBox)FirstRow(p).Children[1];
        static bool Included(StyleBrowserPane p) => ((CheckBox)FirstRow(p).Children[0]).IsChecked == true;

        await pane.ReloadAsync();
        Check(matches.Items.Count == 3, "Initial stylesheet read");
        Choose(".friendlist");
        Check(query.Text == ".friendlist" && matches.Items.Count == 2 && areaChanges.SequenceEqual([".friendlist"]),
            "Friends shortcut must notify the preview and filter rules");
        files.SelectedItem = "a.css";
        await pane.ReloadAsync();
        Check(matches.Items.Count == 1 && original.Text.Contains(".name"), "Source and shortcut filters should combine");
        Input(pane).Text = "#0088ff";

        // Insert ahead of the selected rule to catch accidental restoration by list index.
        const string updated = ".friendlist .fresh { height: 50px; } " + initial;
        File.WriteAllText(file, updated);
        await Task.WhenAll(pane.ReloadAsync(), pane.ReloadAsync());
        Check((string)files.SelectedItem == "a.css" && query.Text == ".friendlist" && matches.Items.Count == 2 &&
            areaChanges.SequenceEqual([".friendlist"]), "Reload lost filters or changed the preview target");
        Check(original.Text.Contains(".name") && original.Text.Contains("red") && Input(pane).Text == "#0088ff" &&
            Included(pane), "Reload lost a trial value on an unchanged rule");
        matches.SelectedIndex = 0;
        Check(original.Text.Contains(".fresh") && Input(pane).Text == "50px" && !Included(pane),
            "Fresh CSS rule missing or inherited another rule's edits");
        matches.SelectedIndex = 1;
        File.WriteAllText(file, updated.Replace("red", "navy"));
        await pane.ReloadAsync();
        Check(original.Text.Contains(".name") && Input(pane).Text == "navy" && !Included(pane),
            "An updated declaration must not inherit stale trial values");

        Choose(".chat");
        Check(matches.Items.Count == 1 && original.Text.Contains(".chat") && files.SelectedIndex == 0,
            "Chat shortcut should reset the source filter");
        query.Text = ".fresh";
        await pane.ReloadAsync();
        Check(areaChanges.SequenceEqual([".friendlist", ".chat", null]) && query.Text == ".fresh" &&
            matches.Items.Count == 1 && original.Text.Contains(".fresh"), "Custom query lost when clearing the preset");

        // Pasted styles are self-contained even when the synthetic on-disk stylesheet cannot be opened.
        using var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
        using var pasted = new StyleBrowserPane(steam, ".picked { color: green; }");
        await pasted.ReloadAsync();
        Input(pasted).Text = "purple";
        await pasted.ReloadAsync();
        Check(((TextBox)pasted.FindName("Original")).Text.Contains(".picked") &&
            ((ListBox)pasted.FindName("Matches")).Items.Count == 1 && Input(pasted).Text == "purple" &&
            Included(pasted) && ((TextBlock)pasted.FindName("SourcePath")).Text != "读取失败",
            "Refreshing pasted CSS must keep its own source and edits");
    }

    static async Task CheckNavigationStylesAsync(string temp)
    {
        string steam = Path.Combine(temp, "navigation-styles");
        string dir = Directory.CreateDirectory(Path.Combine(steam, "steamui", "css")).FullName;
        string file = Path.Combine(dir, "client.css");
        const string css = """
            @media (min-width: 480px) {
                .nav { cursor: pointer; text-transform: uppercase; font-size: 16px; padding: 4px; }
                .nav .caption { color: navy; }
                .nav:hover:not(.off) .caption { color: teal; }
                .nav.on:not(.off) .caption { color: white; font-weight: bold; }
                .nav.on:not(.off) .caption::after { content: ""; height: 2px; background: blue; }
            }
            .SteamCommunityPublishedFile { height: 34px; }
            #header_profile { height: 42px; }
            .StoreSale { height: 50px; }
            .downloads-entry { height: 62px; }
            .LibraryDisplaySize { height: 70px; }
            """;
        File.WriteAllText(file, css);
        using var pane = new StyleBrowserPane(steam);
        var shortcuts = (ComboBox)pane.FindName("Shortcuts");
        var matches = (ListBox)pane.FindName("Matches");
        var original = (TextBox)pane.FindName("Original");
        var properties = (StackPanel)pane.FindName("Properties");
        var insert = (Button)pane.FindName("Insert");
        TextBox Value() => (TextBox)((Grid)properties.Children[0]).Children[1];
        var inserted = new List<string>();
        pane.InsertRequested += inserted.Add;
        string seen = "";
        pane.ShortcutChanged += key => seen = key;
        void Choose(string key)
        {
            seen = "";
            shortcuts.SelectedItem = shortcuts.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == key);
            Check(seen == key && matches.Items.Count == 6, $"Wrong shortcut or rule set for {key}");
        }

        var pages = new (string Key, string Control, string Trial, string Position)[] {
            ("page.community", ".SteamCommunityPublishedFile", "coral", ":nth-child(3 of .nav):not(:has(> div > span)):has(+ .nav > div > span)"),
            ("page.profile", "#header_profile", "gold", ":is(:nth-child(3 of .nav),:nth-child(4 of .nav)):has(> div > span)"),
            ("page.store", ".StoreSale", "lime", ":nth-child(1 of .nav)"),
            ("page.downloads", ".downloads-entry", "pink", ":nth-child(2 of .nav)")
        };
        await pane.ReloadAsync();
        foreach (var page in pages)
        {
            Choose(page.Key);
            matches.SelectedIndex = matches.Items.Count - 1;
            Check(original.Text.Contains(page.Control), "Unrelated controls in " + page.Key);
            matches.SelectedIndex = 0;
            Check(Value().Text == "navy" && !insert.IsEnabled, "Trial leaked into " + page.Key);
            Value().Text = page.Trial;
        }

        // Every tab uses the same native declaration. Only the generated overrides differ.
        File.WriteAllText(file, ".unrelated { opacity: 0.9; }\n" + css);
        await pane.ReloadAsync();
        Check(Value().Text == "pink" && inserted.Count == 0, "Refreshing must preserve pending trials without inserting");
        foreach (var page in pages)
        {
            Choose(page.Key);
            Check(Value().Text == page.Trial && insert.IsEnabled, "Lost trial for " + page.Key);
            Check(original.Text.Contains(".nav .caption {") && original.Text.Contains("color: navy;") &&
                !original.Text.Contains("html.smh-main"), "Displayed native selector changed");
            int count = inserted.Count;
            insert.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(inserted.Count == count + 1 && inserted[^1].Contains("@media (min-width: 480px)") &&
                inserted[^1].Contains($"html.smh-main .nav{page.Position} .caption {{") &&
                inserted[^1].Contains($"color: {page.Trial} !important;"), "Wrong override scope for " + page.Key);
        }
        var query = (TextBox)pane.FindName("Query");
        query.Text = ".downloads-entry";
        await pane.ReloadAsync();
        Check(seen == "page.downloads" && matches.Items.Count == 1 && original.Text.Contains(".downloads-entry"),
            "Searching inside downloads should not reset the page");
        Check(File.ReadAllText(file) == ".unrelated { opacity: 0.9; }\n" + css, "Navigation editing changed original CSS");
    }

    static void CheckEmbeddedEditor(string temp, string template)
    {
        string area = Path.Combine(temp, "embedded");
        string root = Path.Combine(area, "Drafts");
        string steam = Path.Combine(area, "Steam");
        string ui = Directory.CreateDirectory(Path.Combine(steam, "steamui")).FullName;
        File.WriteAllText(Path.Combine(ui, "index.html"), template);
        string first = PackWorkspace.Initialize(root, steam);
        Check(first == "亮色主题" && Directory.GetDirectories(Path.Combine(root, "packs")).Length == 1,
            "Only 亮色主题 should be created by default");
        PackWorkspace.Create(Path.Combine(root, "packs", "Cyber-Blue"), new());
        string pack = Path.Combine(root, "packs", first);
        const string original = ".first { color: navy; }", changed = ".first { color: coral; }";
        const string other = ".second { color: gold; }", script = "document.body.dataset.effect = 'ok';";
        var sources = new Dictionary<string, string> {
            [Path.Combine(area, "A", "style.css")] = original,
            [Path.Combine(area, "B", "style.css")] = other,
            [Path.Combine(area, "B", "spark.js")] = script
        };
        foreach (var (file, text) in sources)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
        }

        // No Show(): exercise the WPF commands without opening a live preview or WebView2.
        var main = new MainWindow(root, steam);
        int windows = Application.Current.Windows.Count;
        var host = (ContentControl)main.FindName("EditorHost");
        var drafts = (ComboBox)main.FindName("CmbPack");
        void Click(string name) => ((FrameworkElement)main.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        EffectsEditor OpenEditor()
        {
            Click("BtnEffects");
            Check(host.Content is EffectsEditor && Application.Current.Windows.Count == windows, "Expected one embedded editor");
            return (EffectsEditor)host.Content;
        }
        static TextBox FindText(EffectsEditor pane, string expected)
        {
            var files = (ListBox)pane.FindName("FileList");
            var tabs = (TabControl)pane.FindName("Tabs");
            for (int i = 0; i < files.Items.Count; i++)
            {
                files.SelectedIndex = i;
                if (tabs.SelectedItem is TabItem { Content: TextBox box } && box.Text == expected) return box;
            }
            throw new Exception("Missing editor for " + expected);
        }

        var editor = OpenEditor();
        editor.AddFiles(sources.Keys.ToArray());
        FindText(editor, original).Text = changed;
        FindText(editor, other);
        FindText(editor, script);
        Check(!EffectFiles.Load(pack).ContainsValue(changed), "Edit should start unsaved");
        Click("BtnAppearance");
        Check(!EffectFiles.Load(pack).ContainsValue(changed), "Appearance navigation saved an unfinished edit");
        editor = OpenEditor();
        FindText(editor, changed);
        Check(editor.SaveAll(), "Save embedded documents");
        var saved = EffectFiles.Load(pack);
        Check(saved.Count == 5 && saved.ContainsValue(changed) && saved.ContainsValue(other) && saved.ContainsValue(script),
            "Both CSS files and the JS file must be saved separately");
        Check(sources.All(p => File.ReadAllText(p.Key) == p.Value), "Imported source files must remain untouched");

        Click("BtnAppearance");
        Check(drafts.IsEnabled, "Draft selection should be available after leaving the editor");
        drafts.SelectedItem = "Cyber-Blue";
        var alternate = OpenEditor();
        Check((string)drafts.SelectedItem == "Cyber-Blue" && ((ListBox)alternate.FindName("FileList")).Items.Count == 1,
            "Documents leaked across drafts");
        alternate.AddFiles([sources.Keys.First()]);
        const string nextEdit = ".first { color: teal; }";
        FindText(alternate, original).Text = nextEdit;
        Click("BtnAppearance");
        drafts.SelectedItem = first;
        Check(EffectFiles.Load(Path.Combine(root, "packs", "Cyber-Blue")).ContainsValue(nextEdit) &&
            !EffectFiles.Load(pack).ContainsValue(nextEdit), "Draft switch should save edits to the original draft only");
        FindText(OpenEditor(), changed);
        main.Close();
        Check(sources.All(p => File.ReadAllText(p.Key) == p.Value), "Draft switching touched the imported source files");
        Check(File.ReadAllText(Path.Combine(ui, "index.html")) == template &&
            Directory.GetFiles(steam, "*", SearchOption.AllDirectories).Length == 1, "Editing touched Steam files");
    }

    [STAThread]
    static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        var temp = Directory.CreateDirectory(Path.GetFullPath("build/export-" + Guid.NewGuid().ToString("N"))).FullName;
        string steam = Path.Combine(temp, "Steam");
        string ui = Directory.CreateDirectory(Path.Combine(steam, "steamui")).FullName;
        string root = Path.Combine(temp, "Drafts");
        string index = Path.Combine(ui, "index.html");
        const string template = """
            <html><head><title>SharedJSContext</title><script>globalThis.CLSTAMP="123";</script><script type="module" src="/library.js?contenthash=abc"></script></head><body></body></html>
            """;
        File.WriteAllText(index, template);
        string primary = PackWorkspace.Initialize(root, steam);
        Check(primary == "亮色主题" && Directory.GetDirectories(Path.Combine(root, "packs")).Length == 1,
            "Default workspace should contain only 亮色主题");
        Check(EffectFiles.Load(Path.Combine(root, "packs", primary)).ContainsKey("effects/light-theme.css"),
            "亮色主题 should expose light-theme.css in effects editor");
        string lightClone = Path.Combine(temp, "light-clone");
        PackWorkspace.CopyPack(root, Path.Combine(root, "packs", primary), lightClone);
        Check(File.Exists(Path.Combine(lightClone, "effects", "light-theme.css")) &&
            File.Exists(Path.Combine(lightClone, "backgrounds", "light_backdrop.svg")),
            "Copying 亮色主题 must include effects/light-theme.css and light_backdrop.svg");
        PackWorkspace.Create(Path.Combine(root, "packs", "Cyber-Blue"), new());
        PackWorkspace.Create(Path.Combine(root, "packs", "Sakura-Pink"), new());
        string second = "晚霞 & 粉";
        string dir = Path.Combine(root, "packs", second);
        var cfg = new ThemeConfigData { mainBackground = "main.mp4", friendsBackground = "friends.jpg" };
        PackWorkspace.Create(dir, cfg);
        File.WriteAllText(Path.Combine(dir, "custom.css"), ".hello { color: red; }");
        EffectFiles.Save(dir, "effects/glow.css", ".glow { color: cyan; }");
        EffectFiles.Save(dir, "effects/02-end.js", "document.body.dataset.status = window.demo;");
        EffectFiles.Save(dir, "effects/01-start.js", "window.demo = '效果 </script> & CSS';");
        var files = EffectFiles.Load(dir);
        Check(files.Count == 4, "Load only effect sources");
        string preview = EffectFiles.PreviewTemplate(dir, cfg, "").Replace("<!--EFFECTS-->", EffectFiles.PreviewMarkup(files));
        File.WriteAllText(Path.Combine(temp, "preview.html"), preview);
        PackWorkspace.CopyPack(root, dir, Path.Combine(temp, "clone"));
        Check(EffectFiles.Load(Path.Combine(temp, "clone")).Count == files.Count, "Copy effect files");
        File.WriteAllText(Path.Combine(dir, "backgrounds", "main.mp4"), "video");
        File.WriteAllText(Path.Combine(dir, "backgrounds", "friends.jpg"), "photo");
        File.WriteAllText(Path.Combine(dir, "backgrounds", "private.png"), "unused");
        File.WriteAllText(Path.Combine(dir, "theme_runtime.js"), "not the embedded script");
        File.WriteAllText(Path.Combine(dir, "正在进行交接.md"), "local only");

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        CheckStyles(steam, temp);
        CheckSteamWindowSelection();
        CheckStyleReload(temp);
        CheckEmbeddedEditor(temp, template);
        var editor = new MainWindow(root, steam);
        Render(editor, Path.Combine(temp, "editor.png"));
        ((Button)editor.FindName("BtnNavInstall")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((FrameworkElement)editor.FindName("InstallPanel")).Visibility == Visibility.Visible &&
            ((FrameworkElement)editor.FindName("AppearancePanel")).Visibility == Visibility.Collapsed,
            "Install & mode navigation must show only the install page");
        Check(((UIElement)editor.FindName("CmbRunMode")).IsEnabled &&
            ((UIElement)editor.FindName("BtnApplyMode")).IsEnabled &&
            ((UIElement)editor.FindName("BtnCreateShortcut")).IsEnabled &&
            editor.FindName("InstallSyncBanner") is Border,
            "Install page must keep mode switching and shortcut creation enabled and expose sync banner");
        Render(editor, Path.Combine(temp, "editor-install.png"));
        ((Button)editor.FindName("BtnAppearance")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((FrameworkElement)editor.FindName("AppearancePanel")).Visibility == Visibility.Visible &&
            ((FrameworkElement)editor.FindName("InstallPanel")).Visibility == Visibility.Collapsed,
            "Appearance navigation must return to the appearance page");
        var list = (ComboBox)editor.FindName("CmbPack");
        Check(list.Items.Count == 4 && (string)list.SelectedItem == primary, "Draft list");
        // Verify repeated slider updates toggle blur layers cleanly and never throw.
        var mainBlurBg = (UIElement)editor.FindName("MiniMainBlurBg");
        var friendsBlurBg = (UIElement)editor.FindName("MiniFriendsBlurBg");
        var mainBlur = (Slider)editor.FindName("SldMainBlur");
        mainBlur.Value = 0;
        Check(mainBlurBg.Visibility == Visibility.Collapsed && friendsBlurBg.Visibility == Visibility.Collapsed,
            "Zero blur radius and hidden panels must collapse VisualBrush blur layers");
        mainBlur.Value = 12;
        Check(mainBlurBg.Visibility == Visibility.Visible && friendsBlurBg.Visibility == Visibility.Collapsed,
            "Active panel blur layer should show when radius > 0 while hidden panels stay collapsed");
        ((Slider)editor.FindName("SldGlobalDark")).Value = 47;
        // Switching to a video draft must collapse all VisualBrush blur layers over MediaElement.
        list.SelectedItem = second;
        Check(mainBlurBg.Visibility == Visibility.Collapsed &&
            ((UIElement)editor.FindName("MiniSidebarBlurBg")).Visibility == Visibility.Collapsed &&
            ((UIElement)editor.FindName("LiveRealBlurBg")).Visibility == Visibility.Collapsed,
            "Video background must collapse all VisualBrush blur layers");
        list.SelectedItem = "Cyber-Blue";
        Check(PackExporter.ReadConfig(Path.Combine(root, "packs", primary)).globalDarkness == 47, "Save before switching");
        var dialog = new ExportWindow(list.Items.Cast<string>(), primary);
        Render(dialog, Path.Combine(temp, "export.png"));
        // Verify underscores in draft names are preserved via TextBlock (not stripped as AccessText).
        var underscoreDlg = new ExportWindow(["my_theme_pack", "other_pack"], "my_theme_pack");
        var firstBox = ((StackPanel)underscoreDlg.FindName("Choices")).Children.OfType<CheckBox>().First();
        Check(firstBox.Content is TextBlock tb && tb.Text.Contains("my_theme_pack"),
            "ExportWindow must preserve underscores in draft names");
        underscoreDlg.Close();
        Check(dialog.SelectedPacks.SequenceEqual(new[] { primary }), "Only current draft initially");
        var boxes = ((StackPanel)dialog.FindName("Choices")).Children.OfType<CheckBox>().ToList();
        boxes.Single(b => (string)b.Tag == second).IsChecked = true;
        Check(!dialog.IncludeEntry && !ModePatchManager.HasEntry(steam), "Default export must omit Steam entry");
        const string only = "base-only";
        var original = new ThemeConfigData { overridesOnly = true, mainBackground = "missing.png" };
        string baseDir = Path.Combine(root, "packs", only);
        PackWorkspace.Create(baseDir, original);
        EffectFiles.Save(baseDir, "effects/steam-overrides.css", ".native { color: cyan; }");
        EffectFiles.Save(baseDir, "effects/z.css", ".native { color: gray; }");
        var standalone = PackExporter.Export("", root, [only], only, temp);
        string target = Path.Combine(standalone, "steamui", "steam_mh_static");
        Check(Directory.GetFiles(standalone, "*", SearchOption.AllDirectories).All(p => p.StartsWith(target + Path.DirectorySeparatorChar)),
            "Standalone pack must only contain independent files");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(target, "bundle.json")));
        var spec = manifest.RootElement.GetProperty("packs")[0];
        string sidecar = File.ReadAllText(Path.Combine(target, spec.GetProperty("styleFile").GetString()));
        Check(spec.GetProperty("overridesOnly").GetBoolean() && spec.GetProperty("themeCss").GetString() == "" &&
            spec.GetProperty("varsCss").GetString() == "" && sidecar.EndsWith(".native { color: cyan; }") &&
            sidecar == spec.GetProperty("customCss").GetString(), "Only user overrides, correct cascade order");
        Reject(() => new SteamImport(steam, root, only).Publish(original));
        string single = PackExporter.Export(steam, root, [primary], primary, temp, includeEntry: true);
        string folder = PackExporter.Export(steam, root, dialog.SelectedPacks, primary, temp, includeEntry: true);
        Check(File.ReadAllText(index) == template && Directory.GetFiles(steam, "*", SearchOption.AllDirectories).Length == 1, "Steam changed");
        Check(Directory.GetFiles(single, "*", SearchOption.AllDirectories).Length == 7, "Single pack file count");
        string assets = Path.Combine(folder, "steamui", "steam_mh_static");
        string json = File.ReadAllText(Path.Combine(assets, "bundle.json"));
        using var doc = JsonDocument.Parse(json);
        var packs = doc.RootElement.GetProperty("packs");
        Check(packs.GetArrayLength() == 2 && packs[1].GetProperty("name").GetString() == second, "Multi-selection");
        Check(packs[0].GetProperty("themeStore").GetBoolean(), "亮色主题 must serialize themeStore=true");
        Check(!packs[1].GetProperty("themeStore").GetBoolean(), "Default custom pack must serialize themeStore=false");
        Check(packs[0].GetProperty("varsCss").GetString().Contains("0.47"), "Invariant CSS");
        Check(packs[0].GetProperty("varsCss").GetString().Contains("--smh-store-alpha:") &&
              packs[0].GetProperty("varsCss").GetString().Contains("--smh-bg-store:"), "Store CSS variables must be emitted");
        Check(packs[1].GetProperty("customCss").GetString().Contains(".hello"), "Custom styles");
        Check(packs[1].GetProperty("customCss").GetString().Contains(".glow"), "Multiple CSS");
        string effects = packs[1].GetProperty("effectsHtml").GetString();
        Check(effects.IndexOf("01-start") < effects.IndexOf("02-end") && !effects.Contains("not the embedded script"), "Ordered scripts");
        var videos = packs[1].GetProperty("videos");
        Check(videos.GetProperty("friends").GetString() == "" && videos.GetProperty("chat").GetString() == "", "Image overrides video");
        Check(videos.GetProperty("login").GetString().Contains(".mp4?") && videos.GetProperty("store").GetString().Contains(".mp4?"),
            "Login and store inherit main video");
        Check(!json.Contains("private") && !json.Contains(temp) && Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 10, "Unexpected files");
        Check(File.ReadAllText(Path.Combine(assets, "theme_runtime.js")) == PackExporter.Asset("theme_runtime.js"), "Embedded runtime");
        string reexport = ModePatchManager.ReadTemplate(folder, "new").Html;
        Check(Regex.Matches(reexport, "bootstrap.js").Count == 1 && reexport.Contains("contenthash=abc"), "Template duplication");
        Reject(() => PackExporter.Export(steam, root, [second], second, steam));
        var live = new SteamImport(folder, root, second);
        live.Publish(cfg);
        Check(!live.LoaderChanged, "Current loader should not need restart");
        Check(File.ReadAllText(Path.Combine(live.Backup,"steamui","steam_mh_static","bundle.json")) == json, "Backup");
        string livePath = Path.Combine(assets, "bundle.json");
        using var first = JsonDocument.Parse(File.ReadAllText(livePath));
        var movie = Directory.GetFiles(Path.Combine(assets, "media"), "live-*.mp4").Single();
        var modified = File.GetLastWriteTimeUtc(movie);
        cfg.globalDarkness = 56;
        EffectFiles.Save(dir, "effects/glow.css", ".glow { opacity: .75; }");
        live.Publish(cfg);
        using var next = JsonDocument.Parse(File.ReadAllText(livePath));
        var updated = next.RootElement;
        Check(updated.GetProperty("packs").GetArrayLength() == 2 && updated.GetProperty("defaultPack").GetString() == second, "Merge");
        Check(updated.GetProperty("varsCss").GetString().Contains("0.56") && updated.GetProperty("customCss").GetString().Contains(".75"), "Hot edit");
        Check(File.ReadAllText(Path.Combine(assets, updated.GetProperty("styleFile").GetString())) == updated.GetProperty("customCss").GetString(), "Independent CSS sync");
        Check(updated.GetProperty("videos").GetProperty("main").GetString() == first.RootElement.GetProperty("videos").GetProperty("main").GetString()
            && modified == File.GetLastWriteTimeUtc(movie), "Video reused");
        using var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(assets, "revision.json")));
        Check(marker.RootElement.GetProperty("rev").GetString() == updated.GetProperty("rev").GetString(), "Revision marker");
        new SteamImport(folder, root, "Cyber-Blue").Publish(new ThemeConfigData());
        Reject(() => live.Publish(cfg));
        using var added = JsonDocument.Parse(File.ReadAllText(livePath));
        Check(added.RootElement.GetProperty("packs").GetArrayLength() == 3, "Preserve installed packs");
        var legacyDir = Directory.CreateDirectory(Path.Combine(ui, "steam_mh_static")).FullName;
        string legacyPath = Path.Combine(legacyDir, "bundle.json");
        File.WriteAllText(legacyPath, """{"rev":123,"themeCss":"body{}","varsCss":":root{}"}""");
        var legacy = new SteamImport(steam, root, primary, installEntry: true);
        legacy.Publish(new ThemeConfigData());
        using var migrated = JsonDocument.Parse(File.ReadAllText(legacyPath));
        Check(legacy.LoaderChanged && migrated.RootElement.GetProperty("packs").GetArrayLength() == 2, "Legacy migration");
        Check(File.ReadAllText(Path.Combine(legacy.Backup, "steamui", "index.html")) == template, "Entry backup");
        CheckUninstall(root, template, single, folder, primary, second, Path.Combine(temp, "Legacy"));
        cfg.mainBackground = "missing.png";
        PackWorkspace.Save(dir, cfg);
        Reject(() => PackExporter.Export(steam, root, [second], second, temp));
        File.WriteAllText(Path.Combine(ui, "changelist.txt"), "456");
        Reject(() => PackExporter.Export(steam, root, [primary], primary, temp, includeEntry: true));
        File.WriteAllText(Path.Combine(steam, "steam.exe"), "stub");
        string shortcutPath = ModePatchManager.CreateDesktopShortcut(steam, Path.Combine(temp, "Steam (美化版).lnk"));
        Check(File.Exists(shortcutPath) && new FileInfo(shortcutPath).Length > 0, "Desktop shortcut should be created");

        // Bundled installer EXE + loader/version.dll + manual guide + merge installation.
        string fakeExe = Path.Combine(temp, "stub-installer.exe");
        string fakeDll = Path.Combine(temp, "stub-version.dll");
        File.WriteAllText(fakeExe, "MZ-stub");
        File.WriteAllText(fakeDll, "DLL-stub");
        string withInstaller = PackExporter.Export("", root, [primary], primary, temp,
            includeEntry: false, includeInstaller: true, installerSourcePath: fakeExe,
            versionDllSourcePath: fakeDll, includeGuide: true);
        Check(File.Exists(Path.Combine(withInstaller, "美化包安装器.exe")), "Exported pack must include 美化包安装器.exe");
        Check(File.Exists(Path.Combine(withInstaller, "loader", "version.dll")) &&
            !File.Exists(Path.Combine(withInstaller, "version.dll")),
            "Exported pack must place version.dll inside loader\\ and never in root");
        string guidePath = Path.Combine(withInstaller, "安装说明.txt");
        Check(File.Exists(guidePath), "Exported pack must include 安装说明.txt");
        string guideText = File.ReadAllText(guidePath);
        Check(guideText.Contains("-noverifyfiles") && guideText.Contains(@"loader\version.dll") && guideText.Contains("纯手动安装教程"),
            "Guide must document manual steps, loader\\version.dll, and -noverifyfiles");
        string guideOnly = PackExporter.Export("", root, [primary], primary, temp,
            includeEntry: false, includeInstaller: false, includeGuide: true);
        Check(File.Exists(Path.Combine(guideOnly, "安装说明.txt")) &&
            !File.Exists(Path.Combine(guideOnly, "美化包安装器.exe")),
            "Guide-only export must include 安装说明.txt without installer EXE");

        string mergeTarget = Path.Combine(temp, "MergeSteam");
        Directory.CreateDirectory(Path.Combine(mergeTarget, "steamui"));
        File.WriteAllText(Path.Combine(mergeTarget, "steamui", "index.html"), template);
        new SteamImport(mergeTarget, root, "Cyber-Blue", installEntry: true).Publish(new ThemeConfigData());
        var installed = PackInstaller.InstallFromFolder(withInstaller, mergeTarget, Path.Combine(temp, "MergeBackups"));
        Check(installed.InstalledNames.SequenceEqual([primary]) && ModePatchManager.HasEntry(mergeTarget),
            "Installer should succeed and preserve Steam entry");
        using (var mergedDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(mergeTarget, "steamui", "steam_mh_static", "bundle.json"))))
        {
            var mergedNames = mergedDoc.RootElement.GetProperty("packs").EnumerateArray()
                .Select(p => p.GetProperty("name").GetString()).ToArray();
            Check(mergedNames.Contains(primary) && mergedNames.Contains("Cyber-Blue"),
                "Installer merge must keep previously installed packs");
            string vars = mergedDoc.RootElement.GetProperty("varsCss").GetString() ?? "";
            Check(vars.Contains("/steam_mh_static/media/live-"), "Installer must hash and rewrite media URLs");
        }
        Check(Directory.GetFiles(Path.Combine(mergeTarget, "steamui", "steam_mh_static", "media"), "live-*.svg").Length >= 1,
            "Installer must copy referenced media into Steam");

        // 方案 A (version.dll present): both SteamImport and PackInstaller must leave steamui\index.html untouched,
        // even when index.html contains an extra non-stock <script> tag.
        string dllSteam = Path.Combine(temp, "DllModeSteam");
        Directory.CreateDirectory(Path.Combine(dllSteam, "steamui"));
        string customIndexHtml = template.Replace("</body>", "<script src=\"/third-party.js\"></script></body>");
        File.WriteAllText(Path.Combine(dllSteam, "steamui", "index.html"), customIndexHtml);
        File.WriteAllText(Path.Combine(dllSteam, "version.dll"), "DLL-stub");
        new SteamImport(dllSteam, root, primary, installEntry: false).Publish(new ThemeConfigData());
        Check(File.ReadAllText(Path.Combine(dllSteam, "steamui", "index.html")) == customIndexHtml &&
            !ModePatchManager.HasEntry(dllSteam),
            "SteamImport in 方案 A must not modify or reject non-stock steamui\\index.html");
        PackInstaller.InstallFromFolder(withInstaller, dllSteam, Path.Combine(temp, "DllBackups"), patchIndex: false);
        Check(File.ReadAllText(Path.Combine(dllSteam, "steamui", "index.html")) == customIndexHtml &&
            !ModePatchManager.HasEntry(dllSteam),
            "PackInstaller in 方案 A must not modify or reject non-stock steamui\\index.html");
        using (var dllBundle = JsonDocument.Parse(File.ReadAllText(Path.Combine(dllSteam, "steamui", "steam_mh_static", "bundle.json"))))
        {
            Check(dllBundle.RootElement.TryGetProperty("activateNonce", out var nonceEl) &&
                !string.IsNullOrEmpty(nonceEl.GetString()),
                "PackInstaller must emit activateNonce so installed pack activates immediately");
        }

        // PackInstaller must reject duplicate pack names and neutralize styleFile traversal.
        string badPkg = Path.Combine(temp, "BadPkg");
        string badBundleDir = Directory.CreateDirectory(Path.Combine(badPkg, "steamui", "steam_mh_static")).FullName;
        File.WriteAllText(Path.Combine(badBundleDir, "bundle.json"),
            """{"defaultPack":"Dup","packs":[{"name":"Dup","varsCss":"","themeCss":"","customCss":""},{"name":"Dup","varsCss":"","themeCss":"","customCss":""}]}""");
        Reject(() => PackInstaller.InspectPackage(badPkg));
        string travPkg = Path.Combine(temp, "TravPkg");
        string travBundleDir = Directory.CreateDirectory(Path.Combine(travPkg, "steamui", "steam_mh_static")).FullName;
        File.WriteAllText(Path.Combine(travBundleDir, "bundle.json"),
            """{"defaultPack":"Safe","packs":[{"name":"Safe","styleFile":"../../escape.css","varsCss":"","themeCss":"","customCss":".safe{}"}]}""");
        PackInstaller.InstallFromFolder(travPkg, dllSteam, Path.Combine(temp, "DllBackups"), patchIndex: false);
        Check(!File.Exists(Path.Combine(dllSteam, "steamui", "escape.css")) &&
            !File.Exists(Path.Combine(dllSteam, "escape.css")),
            "PackInstaller must sanitize styleFile traversal paths");

        // Full 0-DLL -> DLL -> 0-DLL round-trip + stale bootstrap.js upgrade.
        string staleBootPath = Path.Combine(withInstaller, "steamui", "steam_mh_static", "bootstrap.js");
        string targetBootPath = Path.Combine(mergeTarget, "steamui", "steam_mh_static", "bootstrap.js");
        string savedGoodBoot = File.ReadAllText(staleBootPath);
        File.WriteAllText(staleBootPath, "// old bootstrap without store payload");
        File.WriteAllText(targetBootPath, "// old installed bootstrap");
        var upgradedBoot = PackInstaller.InstallFromFolder(withInstaller, mergeTarget, Path.Combine(temp, "MergeBackups"));
        Check(upgradedBoot.LoaderChanged && File.ReadAllText(targetBootPath).Contains("__steamMhStorePayload"),
            "PackInstaller must always install its built-in latest bootstrap.js");
        File.WriteAllText(staleBootPath, savedGoodBoot);

        string modeBackups = Path.Combine(temp, "ModeBackups");
        string bundledDll = ModePatchManager.FindBundledVersionDll(withInstaller);
        Check(ModePatchManager.HasEntry(mergeTarget), "mergeTarget must start in 0-DLL mode with index.html entry");
        Check(ModePatchManager.NeedsDllUpdate(mergeTarget, enableDll: true, bundledDllPath: bundledDll),
            "NeedsDllUpdate must be true before enabling 方案 A");
        var enableA = ModePatchManager.ApplyRunMode(mergeTarget, modeBackups, enableDll: true, bundledDll);
        Check(enableA.Changed && enableA.NeedsRestart && File.Exists(Path.Combine(mergeTarget, "version.dll")),
            "ApplyRunMode must enable 方案 A by copying loader\\version.dll");
        Check(!ModePatchManager.HasEntry(mergeTarget) &&
            Directory.GetFiles(Path.Combine(modeBackups, "backups"), "index.html-*.bak").Length >= 1,
            "Switching 0-DLL -> 方案 A must back up and strip STEAM-MH-STATIC entry from index.html");
        Check(!ModePatchManager.NeedsDllUpdate(mergeTarget, enableDll: true, bundledDllPath: bundledDll),
            "NeedsDllUpdate must be false when identical version.dll is installed and index.html is clean");
        var repeatA = ModePatchManager.ApplyRunMode(mergeTarget, modeBackups, enableDll: true, bundledDll);
        Check(!repeatA.Changed && !repeatA.NeedsRestart,
            "Re-applying identical 方案 A version.dll should be a no-op");
        string mergeRuntimePath = Path.Combine(mergeTarget, "steamui", "steam_mh_static", "theme_runtime.js");
        File.WriteAllText(targetBootPath, "// stale bootstrap");
        File.WriteAllText(mergeRuntimePath, "// stale runtime");
        Check(!ModePatchManager.NeedsDllUpdate(mergeTarget, enableDll: true, bundledDllPath: bundledDll) &&
            ModePatchManager.NeedsLoaderAssetsUpdate(mergeTarget),
            "NeedsLoaderAssetsUpdate must detect stale bootstrap.js / theme_runtime.js even when version.dll is current");
        var refreshLoaderA = ModePatchManager.ApplyRunMode(mergeTarget, modeBackups, enableDll: true, bundledDll);
        Check(refreshLoaderA.Changed && refreshLoaderA.NeedsRestart &&
            !ModePatchManager.NeedsLoaderAssetsUpdate(mergeTarget) &&
            File.ReadAllText(targetBootPath).Contains("quick-tweak") &&
            File.ReadAllText(mergeRuntimePath).Contains("Steam Spinner"),
            "ApplyRunMode must sync stale bootstrap.js / theme_runtime.js when version.dll is already current");
        Check(ModePatchManager.NeedsDllUpdate(mergeTarget, enableDll: false),
            "NeedsDllUpdate must be true when switching from 方案 A to 方案 B");
        var switchB = ModePatchManager.ApplyRunMode(mergeTarget, modeBackups, enableDll: false);
        Check(switchB.Changed && switchB.NeedsRestart && !File.Exists(Path.Combine(mergeTarget, "version.dll")) &&
            ModePatchManager.HasEntry(mergeTarget) &&
            !ModePatchManager.NeedsDllUpdate(mergeTarget, enableDll: false) &&
            Directory.GetFiles(Path.Combine(modeBackups, "backups"), "version.dll-*.bak").Length == 1,
            "Switching to 方案 B must back up/remove version.dll and restore index.html entry");

        // Headless UninstallAllSteamArtifacts used by NSIS optional uninstall checkbox.
        string fullCleanSteam = Path.Combine(temp, "FullCleanSteam");
        string fullCleanUi = Directory.CreateDirectory(Path.Combine(fullCleanSteam, "steamui")).FullName;
        string fullCleanCssDir = Directory.CreateDirectory(Path.Combine(fullCleanUi, "css")).FullName;
        string fullCleanStatic = Directory.CreateDirectory(Path.Combine(fullCleanUi, "steam_mh_static")).FullName;
        string fullCleanNativeCss = Path.Combine(fullCleanCssDir, "native.css");
        File.WriteAllText(fullCleanNativeCss, ".native{color:white}");
        File.WriteAllText(Path.Combine(fullCleanUi, "index.html"),
            template.Replace("</head>", "<script src=\"/steam_mh_static/bootstrap.js?v=test\"></script><!-- STEAM-MH-STATIC --></head>"));
        File.WriteAllText(Path.Combine(fullCleanStatic, "bundle.json"),
            """{"rev":"testrev","defaultPack":"Demo","enabled":true,"liveUpdates":true,"packs":[{"name":"Demo","varsCss":"","themeCss":"","customCss":""}]}""");
        File.WriteAllText(Path.Combine(fullCleanStatic, "bootstrap.js"), "// __steamMhStaticBooted");
        File.WriteAllText(Path.Combine(fullCleanStatic, "theme_runtime.js"), "// __steamMhConfig");
        File.WriteAllText(Path.Combine(fullCleanStatic, "steam_mh.log"), "log");
        File.WriteAllBytes(Path.Combine(fullCleanSteam, "version.dll"), [0x4D, 0x5A, 0x90, 0x00]);
        string fakeShortcut = Path.Combine(temp, "Steam (美化版).lnk");
        File.WriteAllText(fakeShortcut, "lnk");
        string fullCleanWs = Path.Combine(temp, "FullCleanWS");
        Check(ModePatchManager.UninstallAllSteamArtifacts(fullCleanSteam, fullCleanWs, fakeShortcut),
            "UninstallAllSteamArtifacts must succeed on disposable Steam dir");
        Check(!ModePatchManager.HasEntry(fullCleanSteam) &&
            !File.Exists(Path.Combine(fullCleanStatic, "bundle.json")) &&
            !File.Exists(Path.Combine(fullCleanStatic, "bootstrap.js")) &&
            !File.Exists(Path.Combine(fullCleanStatic, "theme_runtime.js")) &&
            !File.Exists(Path.Combine(fullCleanStatic, "steam_mh.log")) &&
            !File.Exists(Path.Combine(fullCleanSteam, "version.dll")) &&
            !File.Exists(fakeShortcut) &&
            File.ReadAllText(fullCleanNativeCss) == ".native{color:white}",
            "UninstallAllSteamArtifacts must remove all SteamBackdrop artifacts and keep native Steam files");

        // Anti-downgrade protection for version.dll and loader scripts.
        var realDllMeta = ModePatchManager.TryReadDllMeta(ModePatchManager.ReadBundledVersionDllBytes());
        var expectedAsmVer = typeof(ModePatchManager).Assembly.GetName().Version!;
        var expectedDllVer = new Version(expectedAsmVer.Major, expectedAsmVer.Minor, Math.Max(0, expectedAsmVer.Build));
        Check(realDllMeta != null && realDllMeta.Version == expectedDllVer && realDllMeta.Revision > 20260000000000,
            "Bundled version.dll must embed STEAMBACKDROP_DLL_META version & UTC build timestamp");

        byte[] dllLegacy = System.Text.Encoding.ASCII.GetBytes("legacy-no-meta");
        byte[] dll026 = System.Text.Encoding.ASCII.GetBytes("STEAMBACKDROP_DLL_META|ver=0.2.6|utc=20261221000000|");
        byte[] dll027Old = System.Text.Encoding.ASCII.GetBytes("STEAMBACKDROP_DLL_META|ver=0.2.7|utc=20261222100000|");
        byte[] dll027New = System.Text.Encoding.ASCII.GetBytes("STEAMBACKDROP_DLL_META|ver=0.2.7|utc=20261222170000|");
        byte[] dll028 = System.Text.Encoding.ASCII.GetBytes("STEAMBACKDROP_DLL_META|ver=0.2.8|utc=20261223000000|");
        Check(!ModePatchManager.ShouldUpdateDll(dll026, dll027New), "Older DLL version must not downgrade newer DLL");
        Check(!ModePatchManager.ShouldUpdateDll(dll027Old, dll027New), "Older DLL build timestamp must not downgrade newer DLL");
        Check(ModePatchManager.ShouldUpdateDll(dll028, dll027New), "Newer DLL version must upgrade older DLL");
        Check(ModePatchManager.ShouldUpdateDll(dll027New, dllLegacy), "Stamped DLL must upgrade legacy unstamped DLL");
        Check(!ModePatchManager.ShouldUpdateDll(dllLegacy, dll027New), "Legacy unstamped DLL must not downgrade stamped DLL");

        string antiSteam = Path.Combine(temp, "AntiDowngradeSteam");
        string antiUi = Directory.CreateDirectory(Path.Combine(antiSteam, "steamui")).FullName;
        string antiStatic = Directory.CreateDirectory(Path.Combine(antiUi, "steam_mh_static")).FullName;
        File.WriteAllText(Path.Combine(antiUi, "index.html"), template);
        File.WriteAllText(Path.Combine(antiStatic, "bundle.json"),
            """{"rev":"anti1","defaultPack":"Demo","enabled":true,"liveUpdates":true,"packs":[{"name":"Demo","varsCss":"","themeCss":"","customCss":""}]}""");
        File.WriteAllBytes(Path.Combine(antiSteam, "version.dll"), dll027New);
        string oldCandidateDllPath = Path.Combine(temp, "old-version.dll");
        File.WriteAllBytes(oldCandidateDllPath, dll026);
        string newerBoot = "// picker\n// @smh-meta ver=99.0.0 rev=2099010101\n// newer boot";
        string newerRuntime = "// @smh-meta ver=99.0.0 rev=2099010101\n// newer runtime";
        File.WriteAllText(Path.Combine(antiStatic, "bootstrap.js"), newerBoot);
        File.WriteAllText(Path.Combine(antiStatic, "theme_runtime.js"), newerRuntime);
        Check(!ModePatchManager.NeedsDllUpdate(antiSteam, enableDll: true, bundledDllPath: oldCandidateDllPath),
            "NeedsDllUpdate must be false when installed DLL is newer");
        Check(!ModePatchManager.NeedsLoaderAssetsUpdate(antiSteam),
            "NeedsLoaderAssetsUpdate must be false when installed loader scripts are newer");
        var skipDowngrade = ModePatchManager.ApplyRunMode(antiSteam, modeBackups, enableDll: true, oldCandidateDllPath);
        Check(!skipDowngrade.Changed && !skipDowngrade.NeedsRestart && skipDowngrade.Note.Contains("未降级") &&
            File.ReadAllBytes(Path.Combine(antiSteam, "version.dll")).SequenceEqual(dll027New) &&
            File.ReadAllText(Path.Combine(antiStatic, "bootstrap.js")) == newerBoot &&
            File.ReadAllText(Path.Combine(antiStatic, "theme_runtime.js")) == newerRuntime,
            "ApplyRunMode must preserve newer version.dll and loader scripts without downgrading");
        PackInstaller.InstallFromFolder(withInstaller, antiSteam, Path.Combine(temp, "AntiBackups"), patchIndex: false);
        Check(File.ReadAllText(Path.Combine(antiStatic, "bootstrap.js")) == newerBoot &&
            File.ReadAllText(Path.Combine(antiStatic, "theme_runtime.js")) == newerRuntime,
            "PackInstaller must not downgrade newer bootstrap.js / theme_runtime.js already installed in Steam");

        // Fallback uninstall_helper.ps1 end-to-end verification (no editor, installer deleted).
        string helperWs = Path.Combine(temp, "HelperWS");
        string helperScript = ModePatchManager.EnsureFallbackUninstallerScript(helperWs);
        byte[] helperBytes = File.ReadAllBytes(helperScript);
        Check(helperBytes.Length > 3 && helperBytes[0] == 0xEF && helperBytes[1] == 0xBB && helperBytes[2] == 0xBF,
            "uninstall_helper.ps1 must be UTF-8 with BOM for PowerShell 5.1");

        string helperSteam = Path.Combine(temp, "HelperSteam");
        string helperUi = Directory.CreateDirectory(Path.Combine(helperSteam, "steamui")).FullName;
        string helperCss = Directory.CreateDirectory(Path.Combine(helperUi, "css")).FullName;
        string helperStatic = Directory.CreateDirectory(Path.Combine(helperUi, "steam_mh_static")).FullName;
        string helperMedia = Directory.CreateDirectory(Path.Combine(helperStatic, "media")).FullName;
        string helperStyles = Directory.CreateDirectory(Path.Combine(helperStatic, "styles")).FullName;
        string helperNative = Path.Combine(helperCss, "native.css");
        File.WriteAllText(helperNative, ".native{color:cyan}");
        File.WriteAllText(Path.Combine(helperUi, "index.html"),
            template.Replace("</head>", "<script src=\"/steam_mh_static/bootstrap.js?v=oldrev\"></script><!-- STEAM-MH-STATIC --></head>"));
        string mediaA = "live-" + new string('a', 64) + ".png";
        string mediaShared = "live-" + new string('b', 64) + ".png";
        string mediaB = "live-" + new string('c', 64) + ".png";
        File.WriteAllText(Path.Combine(helperMedia, mediaA), "a");
        File.WriteAllText(Path.Combine(helperMedia, mediaShared), "s");
        File.WriteAllText(Path.Combine(helperMedia, mediaB), "b");
        string styleA = "styles/override-1111111111111111.css";
        string styleB = "styles/override-2222222222222222.css";
        File.WriteAllText(Path.Combine(helperStyles, "override-1111111111111111.css"), ".a{}");
        File.WriteAllText(Path.Combine(helperStyles, "override-2222222222222222.css"), ".b{}");
        File.WriteAllText(Path.Combine(helperStatic, "bootstrap.js"), "// __steamMhStaticBooted");
        File.WriteAllText(Path.Combine(helperStatic, "theme_runtime.js"), "// __steamMhConfig");
        File.WriteAllText(Path.Combine(helperStatic, "revision.json"), "{\"rev\":\"oldrev\"}");
        File.WriteAllText(Path.Combine(helperStatic, "bundle.json"),
            $$$"""{"rev":"oldrev","defaultPack":"PackA","enabled":true,"liveUpdates":true,"packs":[{"name":"PackA","styleFile":"{{{styleA}}}","varsCss":"url(https://steamloopback.host/steam_mh_static/media/{{{mediaA}}}) url(https://steamloopback.host/steam_mh_static/media/{{{mediaShared}}})","themeCss":"","customCss":".a{}","videos":{}},{"name":"PackB","styleFile":"{{{styleB}}}","varsCss":"url(https://steamloopback.host/steam_mh_static/media/{{{mediaB}}}) url(https://steamloopback.host/steam_mh_static/media/{{{mediaShared}}})","themeCss":"","customCss":".b{}","videos":{}}]}""");
        File.WriteAllBytes(Path.Combine(helperSteam, "version.dll"), [0x4D, 0x5A, 0x90, 0x00]);
        string helperLnk = Path.Combine(temp, "helper-steam.lnk");
        File.WriteAllText(helperLnk, "lnk");

        static void RunHelperPs1(string script, string args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" {args}")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new Exception($"uninstall_helper.ps1 failed ({p.ExitCode}): {err}");
        }

        RunHelperPs1(helperScript, $"-SteamDir \"{helperSteam}\" -Pack \"PackA\" -Workspace \"{helperWs}\" -ShortcutPath \"{helperLnk}\" -AutoAction single");
        using (var afterSingle = JsonDocument.Parse(File.ReadAllText(Path.Combine(helperStatic, "bundle.json"))))
        {
            Check(afterSingle.RootElement.GetProperty("defaultPack").GetString() == "PackB" &&
                afterSingle.RootElement.GetProperty("rev").GetString() != "oldrev" &&
                afterSingle.RootElement.GetProperty("packs").GetArrayLength() == 1,
                "Helper single-pack uninstall must remove PackA, promote PackB, and bump rev");
        }
        Check(!File.Exists(Path.Combine(helperMedia, mediaA)) &&
            !File.Exists(Path.Combine(helperStyles, "override-1111111111111111.css")) &&
            File.Exists(Path.Combine(helperMedia, mediaShared)) &&
            File.Exists(Path.Combine(helperMedia, mediaB)),
            "Helper single-pack uninstall must remove only exclusive media/style and preserve shared/PackB assets");

        RunHelperPs1(helperScript, $"-SteamDir \"{helperSteam}\" -Workspace \"{helperWs}\" -ShortcutPath \"{helperLnk}\" -AutoAction all");
        Check(!ModePatchManager.HasEntry(helperSteam) &&
            !File.Exists(Path.Combine(helperStatic, "bundle.json")) &&
            !File.Exists(Path.Combine(helperSteam, "version.dll")) &&
            !File.Exists(helperLnk) &&
            Directory.GetDirectories(Path.Combine(helperWs, "backups"), "builtin-uninstall-*").Length >= 2 &&
            File.ReadAllText(helperNative) == ".native{color:cyan}",
            "Helper full uninstall must clean entry, static files, version.dll, shortcut, back up files, and keep native CSS");

        // Offline tests for online updater parsing and SHA-256 verification.
        Check(AppUpdater.ParseVersion("v0.2.1") == new Version(0, 2, 1), "Parse v-prefixed version");
        Check(AppUpdater.ParseVersion("0.3.0-beta.1") == new Version(0, 3, 0), "Parse prerelease version");
        Check(AppUpdater.ParseVersion("bad-tag") == null, "Reject invalid version");
        const string sampleRelease = """
            {
              "tag_name": "v0.3.0",
              "html_url": "https://github.com/GuYuan-V/SteamBackdrop/releases/tag/v0.3.0",
              "body": "Test notes",
              "assets": [
                { "name": "SteamBackdrop-0.3.0-Setup-x64.exe", "browser_download_url": "https://example.com/setup.exe", "size": 12345 },
                { "name": "SteamBackdrop-0.3.0-Setup-x64.exe.sha256", "browser_download_url": "https://example.com/setup.exe.sha256", "size": 80 }
              ]
            }
            """;
        var parsedRel = AppUpdater.ParseReleaseJson(sampleRelease);
        Check(parsedRel.Version == new Version(0, 3, 0) &&
            parsedRel.InstallerName == "SteamBackdrop-0.3.0-Setup-x64.exe" &&
            parsedRel.Sha256Url == "https://example.com/setup.exe.sha256" &&
            parsedRel.InstallerSize == 12345, "Parse release JSON assets");
        string shaTestFile = Path.Combine(temp, "verify.bin");
        File.WriteAllText(shaTestFile, "hello");
        string goodHash = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
        AppUpdater.VerifySha256(shaTestFile, $"{goodHash}  verify.bin");
        bool mismatchRejected = false;
        try { AppUpdater.VerifySha256(shaTestFile, new string('0', 64) + "  verify.bin"); }
        catch (InvalidDataException) { mismatchRejected = true; }
        Check(mismatchRejected, "SHA-256 mismatch must throw");

        // Embedded version.dll + QR codes + About/Sponsor windows.
        Check(ModePatchManager.HasEmbeddedVersionDll(), "ConfigToolWpf must embed Backdrop.version.dll");
        string extractedDll = Path.Combine(temp, "extracted-version.dll");
        Check(ModePatchManager.CopyBundledVersionDll(extractedDll) && new FileInfo(extractedDll).Length > 100_000,
            "Embedded version.dll should extract cleanly");
        var mz = File.ReadAllBytes(extractedDll);
        Check(mz[0] == 'M' && mz[1] == 'Z', "Extracted version.dll must be a valid PE binary");

        string embeddedExport = PackExporter.Export("", root, [primary], primary, temp,
            includeEntry: false, includeInstaller: true, installerSourcePath: fakeExe, includeGuide: true);
        Check(File.Exists(Path.Combine(embeddedExport, "loader", "version.dll")) &&
            new FileInfo(Path.Combine(embeddedExport, "loader", "version.dll")).Length == mz.Length,
            "Export with installer must auto-extract embedded loader\\version.dll");

        var about = new AboutWindow();
        var wechatImg = (BitmapSource)((Image)about.FindName("ImgWechat")).Source;
        var alipayImg = (BitmapSource)((Image)about.FindName("ImgAlipay")).Source;
        Check(wechatImg != null && wechatImg.PixelWidth == 500 && wechatImg.PixelHeight == 500 &&
            alipayImg != null && alipayImg.PixelWidth == 500 && alipayImg.PixelHeight == 500,
            "AboutWindow must load both embedded 500x500 sponsor QR codes");
        Check(about.FindName("LnkAppLog") is System.Windows.Documents.Hyperlink &&
            about.FindName("LnkSteamLog") is System.Windows.Documents.Hyperlink &&
            about.FindName("LnkExportLogs") is System.Windows.Documents.Hyperlink,
            "AboutWindow must expose app, Steam, and export log links");
        Render(about, Path.Combine(temp, "about.png"));
        about.Close();

        var aboutInstaller = new AboutWindow(showUpdater: false);
        Check(((Button)aboutInstaller.FindName("BtnCheckUpdate")).Visibility == Visibility.Collapsed &&
            ((StackPanel)aboutInstaller.FindName("VersionPanel")).Visibility == Visibility.Collapsed,
            "Installer AboutWindow must hide version and update check");
        var iwImg = (BitmapSource)((Image)aboutInstaller.FindName("ImgWechat")).Source;
        var iaImg = (BitmapSource)((Image)aboutInstaller.FindName("ImgAlipay")).Source;
        Check(iwImg != null && iwImg.PixelWidth == 500 && iaImg != null && iaImg.PixelWidth == 500,
            "Installer AboutWindow must still load both embedded sponsor QR codes");
        Check(aboutInstaller.FindName("LnkAppLog") is System.Windows.Documents.Hyperlink &&
            aboutInstaller.FindName("LnkSteamLog") is System.Windows.Documents.Hyperlink &&
            aboutInstaller.FindName("LnkExportLogs") is System.Windows.Documents.Hyperlink,
            "Installer AboutWindow must expose app, Steam, and export log links");
        Render(aboutInstaller, Path.Combine(temp, "about-installer.png"));
        aboutInstaller.Close();

        var installerWin = new PackInstallerWindow(embeddedExport);
        Check(installerWin.FindName("BtnExportLogs") is Button,
            "PackInstallerWindow must expose BtnExportLogs");
        Render(installerWin, Path.Combine(temp, "installer.png"));
        installerWin.Close();

        // Isolated AppLogger rotation, installer.log separation, and diagnostic zip export tests.
        string logTestDir = Path.Combine(temp, "LogsTest");
        AppLogger.WriteToDirectory(logTestDir, "INFO", "UnitTest", "hello info", maxBytes: 256);
        AppLogger.WriteToDirectory(logTestDir, "WARN", "UnitTest", "hello warn", maxBytes: 256);
        AppLogger.WriteToDirectory(logTestDir, "ERROR", "UnitTest", "hello error", new InvalidOperationException("boom"), maxBytes: 256);
        string appLogFile = Path.Combine(logTestDir, "app.log");
        Check(File.Exists(appLogFile), "AppLogger must create app.log");
        string firstText = File.ReadAllText(appLogFile);
        Check(firstText.Contains("[ERROR] [UnitTest] hello error | InvalidOperationException: boom"),
            "AppLogger must record level, scope, message, and exception details");
        AppLogger.WriteToDirectory(logTestDir, "INFO", "UnitTest", new string('x', 220), maxBytes: 256);
        Check(File.Exists(Path.Combine(logTestDir, "app.log.1")) && File.Exists(appLogFile),
            "AppLogger must rotate app.log to app.log.1 when maxBytes is exceeded");

        AppLogger.WriteToDirectory(logTestDir, "INFO", "Installer", "inst start", maxBytes: 256, fileName: "installer.log");
        AppLogger.WriteToDirectory(logTestDir, "INFO", "Installer", new string('y', 230), maxBytes: 256, fileName: "installer.log");
        Check(File.Exists(Path.Combine(logTestDir, "installer.log")) &&
            File.Exists(Path.Combine(logTestDir, "installer.log.1")),
            "AppLogger must write and rotate installer.log independently");

        string fakeSteamLogRoot = Path.Combine(temp, "SteamLogProbe");
        Check(AppLogger.FindSteamLogPath(fakeSteamLogRoot) == "", "Missing Steam log must return empty");
        string legacyLog = Path.Combine(fakeSteamLogRoot, "steam_mh", "steam_mh.log");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyLog)!);
        File.WriteAllText(legacyLog, "legacy");
        File.SetLastWriteTimeUtc(legacyLog, DateTime.UtcNow.AddMinutes(-5));
        Check(AppLogger.FindSteamLogPath(fakeSteamLogRoot) == legacyLog, "Should detect legacy steam_mh.log");
        string staticLog = Path.Combine(fakeSteamLogRoot, "steamui", "steam_mh_static", "steam_mh.log");
        Directory.CreateDirectory(Path.GetDirectoryName(staticLog)!);
        File.WriteAllText(staticLog, "static");
        File.SetLastWriteTimeUtc(staticLog, DateTime.UtcNow);
        Check(AppLogger.FindSteamLogPath(fakeSteamLogRoot) == staticLog, "Should prefer newer static steam_mh.log");

        // Offline diagnostic zip export verification.
        File.WriteAllText(Path.Combine(fakeSteamLogRoot, "steam.exe"), "fake-steam");
        File.WriteAllBytes(Path.Combine(fakeSteamLogRoot, "version.dll"), [0x4D, 0x5A, 0x00, 0x01]);
        File.WriteAllText(Path.Combine(fakeSteamLogRoot, "steamui", "index.html"), "<html><head></head><body></body></html>");
        File.WriteAllText(Path.Combine(fakeSteamLogRoot, "steamui", "steam_mh_static", "steam_mh.prev.log"), "prev static");
        File.WriteAllText(Path.Combine(fakeSteamLogRoot, "steamui", "steam_mh_static", "bundle.json"),
            """{"rev":"testrev1","defaultPack":"DemoPack","enabled":true,"liveUpdates":true,"packs":[{"name":"DemoPack"}]}""");
        string zipOut = Path.Combine(temp, "diag-test.zip");
        var zipRes = AppLogger.ExportDiagnosticZipAsync(
            zipOut, fakeSteamLogRoot, embeddedExport, sourceLabel: "UnitTest",
            overrideLogDir: logTestDir, collectLiveSteamJs: false).GetAwaiter().GetResult();
        Check(File.Exists(zipOut) && zipRes.FileCount >= 5, "Diagnostic zip must be created with all logs and summary");
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zipOut))
        {
            var entryNames = archive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string required in new[]
            {
                "summary.txt", "logs/installer.log", "logs/app.log",
                "steam_static/steam_mh.log", "steam_static/steam_mh.prev.log"
            })
            {
                Check(entryNames.Contains(required), "Diagnostic zip missing entry: " + required);
            }
            using var reader = new StreamReader(archive.GetEntry("summary.txt")!.Open());
            string sumText = reader.ReadToEnd();
            Check(sumText.Contains("HasEntryTag: False") &&
                sumText.Contains("VersionDll: exists") &&
                sumText.Contains("DemoPack") &&
                sumText.Contains("Source: UnitTest"),
                "Diagnostic summary missing expected environment diagnostics");
        }

        // Check main window exposes direct Logs and Import Draft buttons.
        var mainProbe = new MainWindow(root, steam);
        Check(mainProbe.FindName("BtnLogs") is Button, "MainWindow must expose BtnLogs button");
        Check(mainProbe.FindName("BtnImportDraft") is Button, "MainWindow must expose BtnImportDraft button");
        mainProbe.Close();

        // DraftImporter end-to-end tests: exported folder, duplicate non-overwrite, zip, raw config dir, Zip Slip rejection.
        string importWorkspace = Path.Combine(temp, "DraftImportWS");
        var importedFromExport = DraftImporter.ImportFromPath(embeddedExport, importWorkspace);
        Check(importedFromExport.ImportedNames.Length == 1 && importedFromExport.PrimaryName == primary,
            "DraftImporter must restore primary pack from exported folder");
        string importedPackDir = Path.Combine(importWorkspace, "packs", importedFromExport.PrimaryName);
        Check(File.Exists(Path.Combine(importedPackDir, "config.json")) &&
            File.Exists(Path.Combine(importedPackDir, "custom.css")),
            "Imported draft must include config.json and custom.css");
        var importedCfg = PackExporter.ReadConfig(importedPackDir);
        Check(!string.IsNullOrEmpty(importedCfg.mainBackground) &&
            File.Exists(Path.Combine(importedPackDir, "backgrounds", importedCfg.mainBackground)),
            "Imported draft must copy referenced main background");

        // Re-importing the same pack must NOT overwrite existing draft.
        var importedDup = DraftImporter.ImportFromPath(embeddedExport, importWorkspace);
        Check(importedDup.PrimaryName == primary + "-导入" &&
            Directory.Exists(Path.Combine(importWorkspace, "packs", primary)),
            "Duplicate draft import must allocate -导入 suffix without overwriting");

        // Import from .zip archive.
        string pkgZip = Path.Combine(temp, "shared-pack.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(embeddedExport, pkgZip);
        var importedZip = DraftImporter.ImportFromPath(pkgZip, importWorkspace);
        Check(importedZip.PrimaryName == primary + "-导入-2",
            "Importing same pack from .zip must succeed and auto-rename");

        // Import from raw config.json draft directory (preserving effects/*.js).
        string rawSrcDir = Path.Combine(temp, "RawDraftSrc");
        Directory.CreateDirectory(Path.Combine(rawSrcDir, "effects"));
        PackWorkspace.Create(rawSrcDir, new ThemeConfigData { accentColor = "#ff5588", storeOpacity = 42, themeStore = true, mainBackground = "" });
        EffectFiles.Save(rawSrcDir, "effects/glow.js", "console.log('glow');");
        var importedRaw = DraftImporter.ImportFromPath(rawSrcDir, importWorkspace);
        string rawDstDir = Path.Combine(importWorkspace, "packs", importedRaw.PrimaryName);
        var rawDstCfg = PackExporter.ReadConfig(rawDstDir);
        Check(rawDstCfg.accentColor == "#ff5588" && rawDstCfg.storeOpacity == 42 && rawDstCfg.themeStore &&
            File.Exists(Path.Combine(rawDstDir, "effects", "glow.js")),
            "Importing raw draft directory must preserve config and effects/*.js");

        // Zip Slip rejection test.
        string evilZip = Path.Combine(temp, "evil.zip");
        using (var za = System.IO.Compression.ZipFile.Open(evilZip, System.IO.Compression.ZipArchiveMode.Create))
        {
            var e = za.CreateEntry("../escape.txt");
            using var sw = new StreamWriter(e.Open());
            sw.Write("nope");
        }
        bool zipSlipBlocked = false;
        try { DraftImporter.ImportFromPath(evilZip, importWorkspace); }
        catch (InvalidDataException) { zipSlipBlocked = true; }
        Check(zipSlipBlocked, "DraftImporter must reject Zip Slip path traversal entries");

        // Effects JS round-trip from bundle.json effectsHtml.
        string jsPackWs = Path.Combine(temp, "JsSrcWS");
        string jsPackDir = Path.Combine(jsPackWs, "packs", "SparklePack");
        Directory.CreateDirectory(jsPackDir);
        PackWorkspace.Create(jsPackDir, new ThemeConfigData { mainBackground = "", accentColor = "#22c55e" });
        EffectFiles.Save(jsPackDir, "effects/sparkle.js", "window.__testSparkle = 42;");
        string jsPackExport = PackExporter.Export("", jsPackWs, ["SparklePack"], "SparklePack", temp, includeEntry: false);
        var jsImportWs = Path.Combine(temp, "DraftImportJsWS");
        var jsImported = DraftImporter.ImportFromPath(jsPackExport, jsImportWs);
        string jsImportedDir = Path.Combine(jsImportWs, "packs", jsImported.PrimaryName);
        string restoredJsPath = Path.Combine(jsImportedDir, "effects", "sparkle.js");
        Check(File.Exists(restoredJsPath) &&
            File.ReadAllText(restoredJsPath).Contains("window.__testSparkle = 42;"),
            "DraftImporter must restore effects/sparkle.js from bundle.json effectsHtml");

        // Verify LogViewerWindow reads app.log and installer.log cleanly.
        var logWin = new LogViewerWindow(fakeSteamLogRoot, overrideLogDir: logTestDir, initialSource: "app");
        var logBox = (TextBox)logWin.FindName("TxtLogContent");
        var logSrc = (ComboBox)logWin.FindName("CmbLogSource");
        Check(logBox.Text.Contains("hello") || logBox.Text.Contains("xxx"),
            "LogViewerWindow must load app.log contents");
        logSrc.SelectedIndex = 1; // installer.log
        Check(logBox.Text.Contains("yyy"),
            "LogViewerWindow must load installer.log when switched");
        logSrc.SelectedIndex = 0;
        Check(logWin.FindName("BtnClear") is Button, "LogViewerWindow must expose BtnClear button");
        Render(logWin, Path.Combine(temp, "logs-window.png"));
        logWin.Close();

        // Clear log helpers verification.
        Check(AppLogger.ClearLogFile(logTestDir, "app.log") &&
            new FileInfo(appLogFile).Length == 0 &&
            !File.Exists(Path.Combine(logTestDir, "app.log.1")),
            "ClearLogFile must truncate app.log and delete app.log.1");
        Check(!AppLogger.ClearLogFile(logTestDir, "missing.log"),
            "ClearLogFile must return false when no log files exist");
        Check(AppLogger.ClearSteamLog(fakeSteamLogRoot) &&
            new FileInfo(staticLog).Length == 0 &&
            !File.Exists(Path.Combine(fakeSteamLogRoot, "steamui", "steam_mh_static", "steam_mh.prev.log")),
            "ClearSteamLog must truncate steam_mh.log and delete steam_mh.prev.log");

        // Remembered UI preferences round-trip.
        string prefsWs = Path.Combine(temp, "PrefsWS");
        var prefs = AppPreferences.Load(prefsWs);
        Check(!prefs.autoSync && !prefs.effectsAutoSave && prefs.lastPage == "appearance" && !prefs.optionsExpanded,
            "AppPreferences defaults");
        prefs.autoSync = true; prefs.effectsAutoSave = true; prefs.useLiveCapture = true;
        prefs.lastPage = "install"; prefs.optionsExpanded = true; prefs.colorExpanded = false;
        prefs.Save(prefsWs);
        var reloaded = AppPreferences.Load(prefsWs);
        Check(reloaded.autoSync && reloaded.effectsAutoSave && reloaded.useLiveCapture && reloaded.lastPage == "install" &&
            reloaded.optionsExpanded && !reloaded.colorExpanded, "AppPreferences must persist across restarts");
        var prefWin = new MainWindow(prefsWs, steam);
        Check(((Expander)prefWin.FindName("OptionsSection")).IsExpanded &&
            !((Expander)prefWin.FindName("ColorPresets")).IsExpanded &&
            ((CheckBox)prefWin.FindName("ChkUseLiveCapture")).IsChecked == true,
            "MainWindow must restore remembered sections and live capture option");
        prefWin.Close();
        File.WriteAllText(AppPreferences.PathFor(prefsWs), "{ broken json");
        Check(AppPreferences.Load(prefsWs).lastPage == "appearance", "Corrupt preferences must fall back to defaults");

        // Uninstall CLI & steambackdrop:// protocol parsing + UninstallWindow preselectPack.
        var u1 = ModePatchManager.ParseUninstallArgs(["--uninstall", @"C:\Steam", "亮色主题"], @"C:\Fallback");
        Check(u1.IsUninstall && u1.SteamDir == @"C:\Steam" && u1.PreselectPack == "亮色主题", "Parse --uninstall with pack");
        var u2 = ModePatchManager.ParseUninstallArgs(["steambackdrop://uninstall?pack=%E4%BA%AE%E8%89%B2%E4%B8%BB%E9%A2%98"], @"C:\Fallback");
        Check(u2.IsUninstall && u2.SteamDir == @"C:\Fallback" && u2.PreselectPack == "亮色主题", "Parse steambackdrop://uninstall URI");
        var u3 = ModePatchManager.ParseUninstallArgs(["--pack-installer", @"C:\Pkg"], @"C:\Fallback");
        Check(!u3.IsUninstall, "Non-uninstall args must not trigger uninstall mode");
        var uWin = new UninstallWindow(fakeSteamLogRoot, prefsWs, "DemoPack");
        Check(uWin.Title.Contains("卸载"), "UninstallWindow with preselectPack should construct cleanly");
        uWin.Close();

        // Part A: Context-aware per-page appearance settings & scoped CSS round-trip.
        var pageWin = new MainWindow(prefsWs, steam);
        var pageCombo = (ComboBox)pageWin.FindName("CmbTargetPage");
        var pageExp = (Expander)pageWin.FindName("BlurPresets");
        string[] expectedPanels = ["PageParamsMain", "PageParamsStore", "PageParamsFriends", "PageParamsChat", "PageParamsLogin", "PageParamsLoading", "PageParamsSettings", "PageParamsOverlay"];
        for (int idx = 0; idx < expectedPanels.Length; idx++)
        {
            pageCombo.SelectedIndex = idx;
            for (int j = 0; j < expectedPanels.Length; j++)
            {
                var panel = (FrameworkElement)pageWin.FindName(expectedPanels[j]);
                Check(panel.Visibility == (j == idx ? Visibility.Visible : Visibility.Collapsed),
                    $"Only {expectedPanels[idx]} should be visible for page index {idx}");
            }
            Check((pageExp.Header?.ToString() ?? "").Contains("当前页面"), "BlurPresets header must reflect active page");
        }
        pageCombo.SelectedIndex = 5; // loading
        ((ComboBox)pageWin.FindName("CmbLoadingAnimType")).SelectedIndex = 1; // ring
        Render(pageWin, Path.Combine(temp, "editor-loading.png"));
        pageCombo.SelectedIndex = 4; // login
        Render(pageWin, Path.Combine(temp, "editor-login.png"));
        pageWin.Close();

        // Legacy config.json compatibility check.
        var legacyCfg = System.Text.Json.JsonSerializer.Deserialize<ThemeConfigData>("""{"globalDarkness":22,"sidebarOpacity":40,"mainContentDarkness":50}""")!;
        Check(legacyCfg.globalDarkness == 22 && legacyCfg.EffectiveHeaderOpacity() == 56 &&
              legacyCfg.EffectiveLoginBgDarkness() == 22 && legacyCfg.EffectiveLoginInputOpacity() == 52 &&
              legacyCfg.EffectiveStoreHeaderOpacity() == 80,
              "Legacy config.json must inherit sensible defaults for per-page properties");

        // Per-page CSS export & DraftImporter round-trip.
        string ppWs = Path.Combine(temp, "PerPageWS");
        string ppDir = Path.Combine(ppWs, "packs", "PerPagePack");
        Directory.CreateDirectory(ppDir);
        var ppCfg = new ThemeConfigData
        {
            mainBackground = "",
            globalDarkness = 18,
            mainBgBlurPx = 3,
            headerOpacity = 42,
            headerBlurPx = 9,
            borderGlowOpacity = 65,
            panelRadiusPx = 10,
            fontSize = 15,
            themeStore = true,
            storeBgDarkness = 12,
            storeBgBlurPx = 4,
            storeHeaderOpacity = 66,
            storeOpacity = 58,
            storeBlurPx = 14,
            friendsBgDarkness = 25,
            friendsHeaderOpacity = 48,
            friendsPanelOpacity = 60,
            friendsBlurPx = 12,
            chatBgDarkness = 28,
            chatPanelOpacity = 62,
            chatBlurPx = 11,
            chatInputOpacity = 70,
            chatMsgOpacity = 64,
            chatMsgBlurPx = 14,
            loginBgDarkness = 16,
            loginBgBlurPx = 5,
            loginPanelOpacity = 45,
            loginPanelBlurPx = 8,
            loginInputOpacity = 64,
            loadingBgDarkness = 33,
            loadingBgBlurPx = 7,
            loadingAnimType = "custom",
            loadingAnimMedia = "loader.gif",
            loadingAnimSizePx = 112,
            loadingAnimSpeedMs = 950,
            loadingAnimColor = "#ff66aa",
            loadingAnimGlobal = false,
            pageScrims = new Dictionary<string, List<ViewportScrim>>
            {
                ["main"] = [new ViewportScrim { name = "左栏暗底", anchor = "left", x = 0.0, y = 0.0, w = 0.25, h = 1.0, refW = 1280, refH = 720, opacity = 62, featherPx = 20 }],
                ["loading"] = [new ViewportScrim { name = "居中加载卡", anchor = "center", shape = "ellipse", x = 0.3, y = 0.3, w = 0.4, h = 0.4, refW = 700, refH = 440, opacity = 50 }]
            },
            settingsBgDarkness = 30,
            settingsSidebarOpacity = 44,
            settingsPanelOpacity = 55,
            settingsBlurPx = 13,
            overlayBgDarkness = 20,
            overlayPanelOpacity = 52,
            overlayBlurPx = 7,
            overlayBarOpacity = 61
        };
        Directory.CreateDirectory(Path.Combine(ppDir, "backgrounds"));
        File.WriteAllText(Path.Combine(ppDir, "backgrounds", "loader.gif"), "GIF89a-fake");
        PackWorkspace.Create(ppDir, ppCfg);
        string ppVarsZero = PackExporter.BuildVariablesCss(new ThemeConfigData { chatMsgBlurPx = 0 }, "none", "none", "none", "none", "none", "none");
        Check(ppVarsZero.Contains("--smh-chat-msg-backdrop: none;", StringComparison.Ordinal),
              "chatMsgBlurPx=0 must emit --smh-chat-msg-backdrop: none;");
        string ppVarsSet = PackExporter.BuildVariablesCss(ppCfg, "none", "none", "none", "none", "none", "none");
        Check(ppVarsSet.Contains("--smh-chat-msg-alpha: 0.64;", StringComparison.Ordinal) &&
              ppVarsSet.Contains("--smh-chat-msg-blur: 14px;", StringComparison.Ordinal) &&
              ppVarsSet.Contains("--smh-chat-msg-backdrop: blur(14px) saturate(120%);", StringComparison.Ordinal),
              "BuildVariablesCss must emit chat message opacity, blur, and backdrop variables");

        string ppExport = PackExporter.Export("", ppWs, ["PerPagePack"], "PerPagePack", temp, includeEntry: false);
        string ppImportWs = Path.Combine(temp, "PerPageImportWS");
        var ppImported = DraftImporter.ImportFromPath(ppExport, ppImportWs);
        var rt = PackExporter.ReadConfig(Path.Combine(ppImportWs, "packs", ppImported.PrimaryName));
        Check(rt.mainBgBlurPx == 3 && rt.headerOpacity == 42 && rt.headerBlurPx == 9 &&
              rt.borderGlowOpacity == 65 && rt.panelRadiusPx == 10 && rt.fontSize == 15 &&
              rt.storeBgDarkness == 12 && rt.storeHeaderOpacity == 66 && rt.storeOpacity == 58 && rt.storeBlurPx == 14 &&
              rt.friendsPanelOpacity == 60 && rt.chatInputOpacity == 70 &&
              rt.chatMsgOpacity == 64 && rt.chatMsgBlurPx == 14 &&
              rt.loginBgBlurPx == 5 && rt.loginPanelOpacity == 45 && rt.loginInputOpacity == 64 &&
              rt.loadingBgDarkness == 33 && rt.loadingBgBlurPx == 7 &&
              rt.loadingAnimType == "custom" && !string.IsNullOrEmpty(rt.loadingAnimMedia) &&
              rt.loadingAnimSizePx == 112 && rt.loadingAnimSpeedMs == 950 &&
              rt.loadingAnimColor == "#ff66aa" && !rt.loadingAnimGlobal &&
              rt.GetPageScrims("main").Count == 1 && rt.GetPageScrims("main")[0].anchor == "left" &&
              rt.GetPageScrims("loading").Count == 1 && rt.GetPageScrims("loading")[0].anchor == "center" &&
              rt.settingsSidebarOpacity == 44 && rt.overlayBarOpacity == 61,
              "Per-page CSS variables, loading animation, and viewport scrims must survive export -> DraftImporter round-trip");

        // Part B: Built-in ImageEditorEngine pixel, crop, feather, and lossless sidecar tests.
        string imgWs = Path.Combine(temp, "ImageEditorTest");
        string bgDir = Directory.CreateDirectory(Path.Combine(imgWs, "backgrounds")).FullName;
        string srcImgPath = Path.Combine(bgDir, "bright.png");
        using (var srcBmp = new System.Drawing.Bitmap(400, 300, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(srcBmp);
            g.Clear(System.Drawing.Color.FromArgb(230, 235, 240));
            srcBmp.Save(srcImgPath, System.Drawing.Imaging.ImageFormat.Png);
        }
        var recipe = new ImageEditRecipe
        {
            sourceFile = "bright.png",
            cropX = 0.1, cropY = 0.1, cropW = 0.8, cropH = 0.8,
            regions = [new ImageScrimRegion
            {
                name = "左侧文字压暗", shape = "rect",
                x = 0.05, y = 0.1, w = 0.45, h = 0.8,
                colorHex = "#080d14", opacity = 70, cornerRadiusPx = 16, featherPx = 24, backdropBlurPx = 6
            }]
        };
        using (var srcLoaded = ImageEditorEngine.LoadBitmapCopy(srcImgPath))
        using (var rendered = ImageEditorEngine.Render(srcLoaded, recipe, maxDimension: 0, applyCrop: true))
        {
            Check(rendered.Width == 320 && rendered.Height == 240, $"Expected cropped 320x240, got {rendered.Width}x{rendered.Height}");
            var inside = rendered.GetPixel(80, 120);
            var outside = rendered.GetPixel(280, 120);
            Check(inside.R < 110 && outside.R > 210, $"Expected scrim patch dark ({inside.R}) vs outside bright ({outside.R})");
        }
        string savedName = ImageEditorEngine.SaveEditedImage(srcImgPath, bgDir, "login", recipe);
        string savedFull = Path.Combine(bgDir, savedName);
        Check(File.Exists(savedFull) && File.Exists(Path.ChangeExtension(savedFull, null) + ".edit.json"),
            "SaveEditedImage must output edited PNG and .edit.json sidecar");
        var reloadedEdit = ImageEditorEngine.LoadForEdit(savedFull, bgDir);
        Check(reloadedEdit.EffectiveSourcePath == srcImgPath && reloadedEdit.Recipe.regions.Count == 1 &&
              reloadedEdit.Recipe.regions[0].opacity == 70,
              "LoadForEdit must restore original source image and recipe for lossless re-editing");

        var ieWin = new ImageEditorWindow(savedFull, imgWs, "login");
        Check(ieWin.FindName("BtnModeMove") is Button &&
              ieWin.FindName("BtnUndo") is Button &&
              ieWin.FindName("BtnRedo") is Button &&
              ieWin.FindName("BtnExportOverlay") is Button &&
              ieWin.FindName("ExpPosition") is Expander,
              "ImageEditorWindow must expose Move mode, Undo/Redo, Position expander, and Export Overlay/PS button");
        Check(!ieWin.CanUndo && !ieWin.CanRedo, "Fresh ImageEditorWindow must start with empty undo/redo stacks");
        ((Button)ieWin.FindName("BtnAddRegion")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ieWin.CanUndo && !ieWin.CanRedo && ((ListBox)ieWin.FindName("LstRegions")).Items.Count == 2,
              "Adding a scrim region must push undo entry and increase region count");
        ((Button)ieWin.FindName("BtnUndo")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!ieWin.CanUndo && ieWin.CanRedo && ((ListBox)ieWin.FindName("LstRegions")).Items.Count == 1,
              "Undo must restore previous region count and enable Redo");
        ((Button)ieWin.FindName("BtnRedo")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ieWin.CanUndo && !ieWin.CanRedo && ((ListBox)ieWin.FindName("LstRegions")).Items.Count == 2,
              "Redo must re-apply undone region addition");
        ((Button)ieWin.FindName("BtnUndo")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Render(ieWin, Path.Combine(temp, "image-editor.png"));
        ieWin.Close();

        // Video & empty backdrop support in Background Editor (never blocks with file picker).
        string fakeVideoPath = Path.Combine(bgDir, "demo.mp4");
        File.WriteAllText(fakeVideoPath, "not-a-real-mp4");
        var vidWin = new ImageEditorWindow(fakeVideoPath, imgWs, "main", pageScrims: [new ViewportScrim { name = "视频暗底", anchor = "left", opacity = 60 }]);
        Check(!((Button)vidWin.FindName("BtnModeMove")).IsEnabled &&
              !((Button)vidWin.FindName("BtnModeCrop")).IsEnabled &&
              ((Button)vidWin.FindName("BtnAddRegion")).IsEnabled &&
              ((Button)vidWin.FindName("BtnExportOverlay")).IsEnabled &&
              ((ListBox)vidWin.FindName("LstRegions")).Items.Count == 1,
              "Background editor must open cleanly for video, disable pixel-only tools, and keep scrim editing enabled");
        ((Button)vidWin.FindName("BtnAddRegion")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((ListBox)vidWin.FindName("LstRegions")).Items.Count == 2 && vidWin.CanUndo,
              "Video background editor must support adding responsive scrims with undo");
        vidWin.Close();

        var emptyWin = new ImageEditorWindow(null, imgWs, "loading");
        Check(emptyWin.Title.Contains("背景编辑器") && ((Button)emptyWin.FindName("BtnAddRegion")).IsEnabled,
              "Background editor must open cleanly for empty/default backgrounds");
        emptyWin.Close();

        // Image pan/zoom rendering and .edit.json round-trip test.
        string panSrcPath = Path.Combine(bgDir, "split.png");
        using (var splitBmp = new System.Drawing.Bitmap(200, 200, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(splitBmp);
            g.Clear(System.Drawing.Color.FromArgb(255, 220, 40, 40));
            g.FillRectangle(new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 40, 90, 220)), 100, 0, 100, 200);
            splitBmp.Save(panSrcPath, System.Drawing.Imaging.ImageFormat.Png);
        }
        var panRecipe = new ImageEditRecipe { sourceFile = "split.png", imageScale = 0.5, imageOffsetX = 0.25, imageOffsetY = 0.0 };
        using (var panLoaded = ImageEditorEngine.LoadBitmapCopy(panSrcPath))
        using (var panRendered = ImageEditorEngine.Render(panLoaded, panRecipe, maxDimension: 0, applyCrop: true))
        {
            Check(panRendered.Width == 200 && panRendered.Height == 200, "Pan/zoom must preserve output dimensions");
            var padPx = panRendered.GetPixel(20, 100);
            var shiftedRed = panRendered.GetPixel(120, 100);
            var shiftedBlue = panRendered.GetPixel(180, 100);
            Check(padPx.R < 20 && padPx.B < 30, $"Expected dark canvas padding on left, got {padPx}");
            Check(shiftedRed.R > 180 && shiftedBlue.B > 180, $"Expected shifted red/blue halves, got {shiftedRed} / {shiftedBlue}");
        }
        string panSavedName = ImageEditorEngine.SaveEditedImage(panSrcPath, bgDir, "main", panRecipe);
        var panReloaded = ImageEditorEngine.LoadForEdit(Path.Combine(bgDir, panSavedName), bgDir);
        Check(Math.Abs(panReloaded.Recipe.imageScale - 0.5) < 0.001 &&
              Math.Abs(panReloaded.Recipe.imageOffsetX - 0.25) < 0.001 &&
              Math.Abs(panReloaded.Recipe.imageOffsetY) < 0.001,
              "Pan/zoom parameters must round-trip through .edit.json");

        // Photoshop layered PSD + overlay PNG + aligned transparent guide PNG tests.
        using (var guideBmp = new System.Drawing.Bitmap(160, 240, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(guideBmp);
            g.Clear(System.Drawing.Color.Transparent);
            g.FillRectangle(new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 255, 80, 40)), 70, 110, 20, 20);
            string psdPath = Path.Combine(temp, "layered-test.psd");
            string overlayPngPath = Path.Combine(temp, "overlay-test.png");
            string guideOnlyPngPath = Path.Combine(temp, "guide-only-test.png");

            ImageEditorEngine.SaveLayeredPsd(srcImgPath, psdPath, recipe, guideBmp, "center center", 0.90);
            ImageEditorEngine.SaveOverlayPng(srcImgPath, overlayPngPath, recipe, guideBmp, "center center", 0.90);
            ImageEditorEngine.SaveAlignedGuidePng(320, 240, guideOnlyPngPath, guideBmp, "center center");

            // Also verify PSD export works for video/default background with ViewportScrim list.
            string videoPsdPath = Path.Combine(temp, "video-scrims.psd");
            ImageEditorEngine.SaveLayeredPsd(null, videoPsdPath, new ImageEditRecipe(), guideBmp, "center center", 0.90,
                [new ViewportScrim { name = "视频暗底", anchor = "left", x = 0, y = 0, w = 0.5, h = 1.0, opacity = 65 }]);
            Check(File.Exists(videoPsdPath) && new FileInfo(videoPsdPath).Length > 1000,
                  "PSD export must succeed for video/empty backdrops with responsive scrims");

            Check(File.Exists(overlayPngPath) && File.Exists(guideOnlyPngPath), "Overlay and guide PNG outputs must exist");
            using (var ovBmp = ImageEditorEngine.LoadBitmapCopy(overlayPngPath))
            using (var gdBmp = ImageEditorEngine.LoadBitmapCopy(guideOnlyPngPath))
            {
                Check(ovBmp.Width == 320 && ovBmp.Height == 240 && gdBmp.Width == 320 && gdBmp.Height == 240,
                      "Exported PNGs must match cropped output dimensions 320x240");
                var gdMarker = gdBmp.GetPixel(160, 120);
                var gdOutside = gdBmp.GetPixel(20, 120);
                Check(gdMarker.A == 255 && gdMarker.R > 240 && gdOutside.A == 0,
                      $"Aligned guide marker mismatch: inside={gdMarker} outside={gdOutside}");
                var ovMarker = ovBmp.GetPixel(160, 120);
                Check(ovMarker.R > 220 && ovMarker.B < 100, $"Overlay PNG must composite guide marker, got {ovMarker}");
            }

            // Binary verification of PSD v1 structure, luni Unicode names, PackBits RLE layers, and composite.
            byte[] psd = File.ReadAllBytes(psdPath);
            int p = 0;
            ushort ReadU16() { var v = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(psd.AsSpan(p, 2)); p += 2; return v; }
            short ReadI16() { var v = System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(psd.AsSpan(p, 2)); p += 2; return v; }
            uint ReadU32() { var v = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(psd.AsSpan(p, 4)); p += 4; return v; }

            Check(System.Text.Encoding.ASCII.GetString(psd, 0, 4) == "8BPS", "PSD signature must be 8BPS");
            p = 4;
            Check(ReadU16() == 1, "PSD version must be 1");
            p += 6; // reserved
            Check(ReadU16() == 3, "PSD header channels must be 3 (pure RGB, no stray Alpha 1)");
            uint psdH = ReadU32();
            uint psdW = ReadU32();
            Check(psdW == 320 && psdH == 240, $"PSD size mismatch {psdW}x{psdH}");
            Check(ReadU16() == 8 && ReadU16() == 3, "PSD must be 8-bit RGB");
            Check(ReadU32() == 0, "PSD Color Mode Data must be empty");
            Check(ReadU32() == 0, "PSD Image Resources must be empty");

            uint layerMaskSecLen = ReadU32();
            int layerMaskSecEnd = p + (int)layerMaskSecLen;
            uint layerInfoLen = ReadU32();
            int layerInfoEnd = p + (int)layerInfoLen;
            short layerCount = ReadI16();
            Check(layerCount == 3, $"Expected 3 PSD layers, got {layerCount}");

            var parsedLayers = new List<(string UniName, byte Opacity, short[] Ids, uint[] Lens)>();
            for (int li = 0; li < layerCount; li++)
            {
                p += 16; // top, left, bottom, right
                ushort nCh = ReadU16();
                Check(nCh == 4, $"Layer {li} must have 4 RGBA channels");
                var ids = new short[nCh];
                var lens = new uint[nCh];
                for (int c = 0; c < nCh; c++) { ids[c] = ReadI16(); lens[c] = ReadU32(); }
                Check(System.Text.Encoding.ASCII.GetString(psd, p, 4) == "8BIM", "Layer blend sig must be 8BIM");
                p += 4;
                Check(System.Text.Encoding.ASCII.GetString(psd, p, 4) == "norm", "Layer blend mode must be norm");
                p += 4;
                byte opacity = psd[p++];
                p += 3; // clipping, flags, filler
                uint extraLen = ReadU32();
                int extraEnd = p + (int)extraLen;
                uint maskLen = ReadU32();
                p += (int)maskLen; // mask
                uint blendLen = ReadU32();
                p += (int)blendLen; // blending ranges
                int asciiLen = psd[p++];
                int pascalTotal = 1 + asciiLen;
                p += asciiLen + ((4 - (pascalTotal & 3)) & 3);
                string uniName = "";
                while (p + 12 <= extraEnd)
                {
                    string sig = System.Text.Encoding.ASCII.GetString(psd, p, 4);
                    string key = System.Text.Encoding.ASCII.GetString(psd, p + 4, 4);
                    p += 8;
                    uint bLen = ReadU32();
                    if (sig == "8BIM" && key == "luni")
                    {
                        uint charCount = ReadU32();
                        uniName = System.Text.Encoding.BigEndianUnicode.GetString(psd, p, (int)charCount * 2);
                        p += (int)bLen - 4;
                    }
                    else p += (int)bLen;
                }
                p = extraEnd;
                parsedLayers.Add((uniName, opacity, ids, lens));
            }
            Check(parsedLayers[0].UniName == "壁纸底图" &&
                  parsedLayers[1].UniName == "局部压暗遮罩" &&
                  parsedLayers[2].UniName == "Steam 界面参考",
                  "PSD luni Unicode layer names mismatch: " + string.Join(", ", parsedLayers.Select(l => l.UniName)));
            Check(parsedLayers[2].Opacity == 230, $"Expected guide opacity byte 230 (90%), got {parsedLayers[2].Opacity}");

            byte[] DecodePackBits(ReadOnlySpan<byte> encoded, int expectedWidth)
            {
                byte[] dst = new byte[expectedWidth];
                int sp = 0, dp = 0;
                while (sp < encoded.Length && dp < expectedWidth)
                {
                    sbyte hdr = unchecked((sbyte)encoded[sp++]);
                    if (hdr >= 0)
                    {
                        int count = hdr + 1;
                        for (int k = 0; k < count && sp < encoded.Length && dp < expectedWidth; k++) dst[dp++] = encoded[sp++];
                    }
                    else if (hdr > -128)
                    {
                        int count = 1 - hdr;
                        byte val = encoded[sp++];
                        for (int k = 0; k < count && dp < expectedWidth; k++) dst[dp++] = val;
                    }
                }
                return dst;
            }

            byte[] DecodeLayerChannel(int start, int length, int w, int h)
            {
                int q = start;
                ushort comp = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(psd.AsSpan(q, 2));
                q += 2;
                Check(comp == 1, "Layer channel compression must be PackBits RLE (1)");
                var rowLens = new ushort[h];
                for (int y = 0; y < h; y++)
                {
                    rowLens[y] = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(psd.AsSpan(q, 2));
                    q += 2;
                }
                var plane = new byte[w * h];
                for (int y = 0; y < h; y++)
                {
                    var row = DecodePackBits(psd.AsSpan(q, rowLens[y]), w);
                    row.CopyTo(plane, y * w);
                    q += rowLens[y];
                }
                Check(q == start + length, "Layer channel decoded length mismatch");
                return plane;
            }

            var layerPlanes = new List<Dictionary<short, byte[]>>();
            for (int li = 0; li < layerCount; li++)
            {
                var dict = new Dictionary<short, byte[]>();
                for (int c = 0; c < 4; c++)
                {
                    int len = (int)parsedLayers[li].Lens[c];
                    dict[parsedLayers[li].Ids[c]] = DecodeLayerChannel(p, len, 320, 240);
                    p += len;
                }
                layerPlanes.Add(dict);
            }
            p = Math.Max(p, layerInfoEnd);
            p = layerMaskSecEnd;

            // Verify layer 0 (Wallpaper) is un-scrimmed bright
            Check(layerPlanes[0][0][120 * 320 + 80] > 210, "Wallpaper layer must remain un-scrimmed");
            // Verify layer 1 (Scrims) alpha > 150 inside scrim and 0 outside
            Check(layerPlanes[1][-1][120 * 320 + 80] > 150 && layerPlanes[1][-1][120 * 320 + 280] == 0,
                  "Scrims layer alpha must be opaque inside scrim and transparent outside");
            // Verify layer 2 (Steam UI Guide) alpha == 255 at mapped marker and 0 outside
            Check(layerPlanes[2][-1][120 * 320 + 160] == 255 && layerPlanes[2][-1][120 * 320 + 20] == 0,
                  "Steam UI Guide layer alpha mismatch");

            // Decode merged 3-channel composite
            ushort imgComp = ReadU16();
            Check(imgComp == 1, "Merged composite compression must be PackBits RLE (1)");
            var compRowLens = new ushort[3 * 240];
            for (int i = 0; i < compRowLens.Length; i++) compRowLens[i] = ReadU16();
            var compPlanes = new byte[3][];
            for (int ch = 0; ch < 3; ch++)
            {
                compPlanes[ch] = new byte[320 * 240];
                for (int y = 0; y < 240; y++)
                {
                    int rlen = compRowLens[ch * 240 + y];
                    DecodePackBits(psd.AsSpan(p, rlen), 320).CopyTo(compPlanes[ch], y * 320);
                    p += rlen;
                }
            }
            Check(p == psd.Length, $"Unexpected trailing PSD bytes: pos={p} len={psd.Length}");
            Check(compPlanes[0][120 * 320 + 160] > 220 && compPlanes[2][120 * 320 + 160] < 100,
                  "Merged composite must contain guide marker");
        }

        // Chat vs Friends List classification & followWindowSwitch preference round-trip
        {
            Check(SteamLivePreviewClient.IsFriendsListTitle("好友与聊天", "好友与聊天"), "好友与聊天 must classify as Friends");
            Check(SteamLivePreviewClient.IsFriendsListTitle("Friends & Chat", "friends & chat"), "Friends & Chat must classify as Friends");
            Check(SteamLivePreviewClient.MatchesPageKey("好友与聊天", "好友与聊天", "friends"), "好友与聊天 must match friends key");
            Check(!SteamLivePreviewClient.MatchesPageKey("好友与聊天", "好友与聊天", "chat"), "好友与聊天 must NOT match chat key");
            Check(!SteamLivePreviewClient.MatchesPageKey("Friends & Chat", "friends & chat", "chat"), "Friends & Chat must NOT match chat key");
            Check(!SteamLivePreviewClient.MatchesPageKey("Friends Root Menu", "friends root menu", "friends"), "Friends Root Menu must NOT match friends");
            Check(!SteamLivePreviewClient.MatchesPageKey("Friends Root Menu", "friends root menu", "chat"), "Friends Root Menu must NOT match chat");
            Check(SteamLivePreviewClient.IsChatTitle("牢叁 - 聊天", "牢叁 - 聊天"), "牢叁 - 聊天 must classify as Chat");
            Check(SteamLivePreviewClient.MatchesPageKey("牢叁 - 聊天", "牢叁 - 聊天", "chat"), "牢叁 - 聊天 must match chat key");

            var defaultPrefs = new AppPreferences();
            Check(defaultPrefs.followWindowSwitch, "AppPreferences.followWindowSwitch must default to true");
            string followWs = Path.Combine(temp, "FollowPrefsWS");
            defaultPrefs.followWindowSwitch = false;
            defaultPrefs.Save(followWs);
            Check(!AppPreferences.Load(followWs).followWindowSwitch, "followWindowSwitch=false must persist");
        }

        // RealUiTemplateStore persistence, transparency detection, import, count & delete
        {
            string tplWs = Path.Combine(temp, "UiTemplateStoreTest");
            Check(!RealUiTemplateStore.HasTemplate(tplWs, "main"), "Missing template must return false");
            Check(RealUiTemplateStore.CountTemplates(tplWs) == 0, "Empty template store count must be 0");

            var alphaBmp = new WriteableBitmap(32, 32, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            var alphaPx = new byte[32 * 32 * 4];
            // Leave top half transparent (alpha=0), fill bottom half opaque white
            for (int y = 16; y < 32; y++)
            {
                for (int x = 0; x < 32; x++)
                {
                    int idx = (y * 32 + x) * 4;
                    alphaPx[idx] = 255; alphaPx[idx + 1] = 255; alphaPx[idx + 2] = 255; alphaPx[idx + 3] = 255;
                }
            }
            alphaBmp.WritePixels(new Int32Rect(0, 0, 32, 32), alphaPx, 32 * 4, 0);
            alphaBmp.Freeze();
            RealUiTemplateStore.SaveTemplate(tplWs, "main", alphaBmp);
            Check(RealUiTemplateStore.HasTemplate(tplWs, "main"), "Saved main template must exist");
            var (loadedAlpha, hasAlpha) = RealUiTemplateStore.LoadTemplate(tplWs, "main");
            Check(loadedAlpha != null && loadedAlpha.PixelWidth == 32 && hasAlpha,
                "Transparent PNG template must report HasTransparency=true");

            string opaqueFile = Path.Combine(temp, "opaque_tpl.png");
            var opaqueBmp = new WriteableBitmap(32, 32, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null);
            var opaquePx = Enumerable.Repeat((byte)40, 32 * 32 * 3).ToArray();
            opaqueBmp.WritePixels(new Int32Rect(0, 0, 32, 32), opaquePx, 32 * 3, 0);
            using (var fs = File.Create(opaqueFile))
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(opaqueBmp));
                enc.Save(fs);
            }
            RealUiTemplateStore.ImportImageAsTemplate(tplWs, "login", opaqueFile);
            Check(RealUiTemplateStore.CountTemplates(tplWs) == 2, "Template count must be 2 after import");
            var (loadedOpaque, opaqueHasAlpha) = RealUiTemplateStore.LoadTemplate(tplWs, "login");
            Check(loadedOpaque != null && !opaqueHasAlpha,
                "Opaque imported template must report HasTransparency=false");

            Check(RealUiTemplateStore.DeleteTemplate(tplWs, "main"), "Delete existing template must return true");
            Check(!RealUiTemplateStore.HasTemplate(tplWs, "main") && RealUiTemplateStore.CountTemplates(tplWs) == 1,
                "Deleted template must be removed from store");
        }

        // PackWorkspace.Initialize must auto-upgrade unmodified legacy light-theme.css and preserve custom edits.
        {
            string upRoot = Path.Combine(temp, "LightUpgradeWS");
            string upPackDir = Path.Combine(upRoot, "packs", "亮色主题");
            string upEffectsDir = Path.Combine(upPackDir, "effects");
            Directory.CreateDirectory(upEffectsDir);
            PackWorkspace.Create(upPackDir, new());
            string legacyCss = "html.smh-enabled #popup_target > div { overflow: hidden !important; }\n";
            string legacyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(legacyCss))).ToLowerInvariant();
            File.WriteAllText(Path.Combine(upEffectsDir, "light-theme.css"), legacyCss);
            File.WriteAllText(Path.Combine(upEffectsDir, ".light-theme.sha256"), legacyHash);

            string customRoot = Path.Combine(temp, "LightCustomWS");
            string customPackDir = Path.Combine(customRoot, "packs", "亮色主题");
            string customEffectsDir = Path.Combine(customPackDir, "effects");
            Directory.CreateDirectory(customEffectsDir);
            PackWorkspace.Create(customPackDir, new());
            string userCss = "/* user customized light theme */\nhtml.smh-enabled body { color: #111; }\n";
            File.WriteAllText(Path.Combine(customEffectsDir, "light-theme.css"), userCss);
            File.WriteAllText(Path.Combine(customEffectsDir, ".light-theme.sha256"), legacyHash);

            PackWorkspace.Initialize(upRoot, "");
            string upgradedCss = File.ReadAllText(Path.Combine(upEffectsDir, "light-theme.css"));
            Check(upgradedCss == PackExporter.Asset("light_theme.css") &&
                !upgradedCss.Contains("html.smh-enabled #popup_target > div"),
                "Unmodified legacy light-theme.css must auto-upgrade to latest asset");
            Check(!EffectFiles.Load(upPackDir).ContainsKey("effects/.light-theme.sha256"),
                "EffectFiles.Load must ignore .light-theme.sha256 sidecar");

            PackWorkspace.Initialize(customRoot, "");
            Check(File.ReadAllText(Path.Combine(customEffectsDir, "light-theme.css")) == userCss,
                "User-edited light-theme.css must not be overwritten by auto-upgrade");
        }

        Console.WriteLine("PASS: " + temp);
    }
}
