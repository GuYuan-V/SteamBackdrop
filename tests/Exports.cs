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
        Check(videos.GetProperty("login").GetString().Contains(".mp4?"), "Login inherits main video");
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

        // 方案 A (version.dll present): both SteamImport and PackInstaller must leave steamui\index.html untouched.
        string dllSteam = Path.Combine(temp, "DllModeSteam");
        Directory.CreateDirectory(Path.Combine(dllSteam, "steamui"));
        File.WriteAllText(Path.Combine(dllSteam, "steamui", "index.html"), template);
        File.WriteAllText(Path.Combine(dllSteam, "version.dll"), "DLL-stub");
        new SteamImport(dllSteam, root, primary, installEntry: false).Publish(new ThemeConfigData());
        Check(File.ReadAllText(Path.Combine(dllSteam, "steamui", "index.html")) == template &&
            !ModePatchManager.HasEntry(dllSteam),
            "SteamImport in 方案 A must not modify steamui\\index.html");
        PackInstaller.InstallFromFolder(withInstaller, dllSteam, Path.Combine(temp, "DllBackups"), patchIndex: false);
        Check(File.ReadAllText(Path.Combine(dllSteam, "steamui", "index.html")) == template &&
            !ModePatchManager.HasEntry(dllSteam),
            "PackInstaller in 方案 A must not modify steamui\\index.html");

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
        Check(ModePatchManager.NeedsDllUpdate(mergeTarget, enableDll: false),
            "NeedsDllUpdate must be true when switching from 方案 A to 方案 B");
        var switchB = ModePatchManager.ApplyRunMode(mergeTarget, modeBackups, enableDll: false);
        Check(switchB.Changed && switchB.NeedsRestart && !File.Exists(Path.Combine(mergeTarget, "version.dll")) &&
            ModePatchManager.HasEntry(mergeTarget) &&
            !ModePatchManager.NeedsDllUpdate(mergeTarget, enableDll: false) &&
            Directory.GetFiles(Path.Combine(modeBackups, "backups"), "version.dll-*.bak").Length == 1,
            "Switching to 方案 B must back up/remove version.dll and restore index.html entry");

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
        var mainProbe = new MainWindow();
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
        Render(logWin, Path.Combine(temp, "logs-window.png"));
        logWin.Close();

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

        Console.WriteLine("PASS: " + temp);
    }
}
