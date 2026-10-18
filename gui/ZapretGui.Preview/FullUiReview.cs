using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Xml.Linq;
using ZapretGui.Controls;
using ZapretGui.Core;

namespace ZapretGui.Preview;

// Loads the production markup, not production view constructors. Event handlers,
// commands and the hidden editor are inert; network/registry singletons stay absent.
internal static class FullUiReview
{
    internal static readonly PacketSample[] PreviewPackets=Enumerable.Range(0,160)
        .Select(i=>new PacketSample(DateTimeOffset.Now.AddMilliseconds((i-159)*500),i is 21 or 61 or 133?150:5+6*Math.Abs(Math.Sin(i*1.2)))).ToArray();
    private static readonly (string Nav, string File, string Key)[] Pages =
    [
        ("NavDashboard", "DashboardView", "panel"), ("NavStrategies", "StrategiesView", "strategies"),
        ("NavDiagnostics", "DiagnosticsView", "diagnostics"),
        ("NavTelegram", "TelegramView", "telegram"), ("NavLogs", "LogsView", "logs"),
        ("NavSettings", "SettingsView", "settings"), ("NavPrivacy", "PrivacyView", "privacy")
    ];

    public static async Task ShowAsync(bool render, Action<Window, string> capture)
    {
        Fx.ReducedMotion = render;
        var window = (Window)ReadMarkup("MainWindow");
        Application.Current.MainWindow = window;
        window.Title = "Zapret " + UpdateService.LocalVersion + " · весь интерфейс · предпросмотр без изменения сети";
        ((TextBlock)window.FindName("TitleWordmark")).Text = "ПРЕДПРОСМОТР";
        window.DataContext = SampleModel();
        ShellLayout.Apply(window, "Left");
        var host = (ContentControl)window.FindName("PageHost");
        var cache = new Dictionary<string, FrameworkElement>();
        void Select((string Nav, string File, string Key) page)
        {
            if (!cache.TryGetValue(page.Key, out var view))
            {
                view = (FrameworkElement)ReadMarkup(page.File);
                view.DataContext = window.DataContext;
                cache.Add(page.Key, view);
                PrepareView(view, page.Key);
                if (page.Key == "settings" && view.FindName("NavigationPicker") is ComboBox navigation)
                {
                    var stylePicker = (ComboBox)view.FindName("NavigationStylePicker");
                    navigation.SelectedIndex = 0;
                    stylePicker.SelectedIndex = 0;
                    navigation.SelectionChanged += (_, _) =>
                    { if (navigation.SelectedItem is ComboBoxItem { Tag: string placement }) ShellLayout.Apply(window, placement, (stylePicker.SelectedItem as ComboBoxItem)?.Tag?.ToString()); };
                    stylePicker.SelectionChanged += (_, _) =>
                    { if (stylePicker.SelectedItem is ComboBoxItem { Tag: string variant }) ShellLayout.Apply(window,(navigation.SelectedItem as ComboBoxItem)?.Tag?.ToString(),variant); };
                }
            }
            host.Content = view;
            var nav = (RadioButton)window.FindName(page.Nav);
            if (nav.IsChecked != true) nav.IsChecked = true;
            ((TranslateTransform)window.FindName("NavIndicatorMove")).Y = Array.IndexOf(Pages, page) * 50;
            ((Rectangle)window.FindName("NavIndicator")).Opacity = 1;
        }
        foreach (var page in Pages)
        {
            var target = page;
            ((RadioButton)window.FindName(page.Nav)).Checked += (_, _) => Select(target);
        }
        ((Button)window.FindName("CloseButton")).Click += (_, _) => window.Close();
        ((Button)window.FindName("MinimizeButton")).Click += (_, _) => window.WindowState = WindowState.Minimized;
        ((Button)window.FindName("MaximizeButton")).Click += (_, _) =>
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        if (render)
        {
            window.Left = -15000; window.Top = -15000;
            window.WindowStartupLocation = WindowStartupLocation.Manual; window.ShowInTaskbar = false;
        }
        Select(Pages[0]);
        window.Show();
        if (!render)
        {
            // Preview shortcut only. The installed application uses its existing tray icon.
            window.KeyDown+=(_,e)=>
            {
                if(e.Key!=System.Windows.Input.Key.M||System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.Control)return;
                var mini=new ZapretGui.Views.MiniPanelWindow(window.DataContext){Owner=window,Left=window.Left+Math.Max(20,window.ActualWidth-390),Top=window.Top+85};
                mini.Title="Предпросмотр мини-панели";
                ((TextBlock)mini.FindName("MiniBrand")).Text="ПРЕДПРОСМОТР";
                mini.OpenRequested+=(_,_)=>window.Activate();
                mini.StrategiesRequested+=(_,_)=> { Select(Pages[1]);window.Activate(); };
                var miniClosed=false;mini.Closed+=(_,_)=>miniClosed=true;
                mini.IsVisibleChanged+=(_,_)=> { if(!mini.IsVisible)mini.Dispatcher.BeginInvoke(new Action(()=>{if(!miniClosed)mini.Close();})); };
                mini.Show();e.Handled=true;
            };
            return;
        }
        await GuiVisualChecks.RunSwitchChecksAsync(window, capture);
        Fx.ReducedMotion = true;
        foreach (var page in Pages)
        {
            Select(page);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(100);
            capture(window, "C:/Temp/zapret-full-" + page.Key + ".png");
        }
        Select(Pages[1]);
        var strategyView = cache["strategies"];
        ((Button)strategyView.FindName("OpenAutoPickButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ApplicationIdle);
        capture(window,"C:/Temp/zapret-full-autopick.png");
        ((Button)strategyView.FindName("BackToStrategiesButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Select(Pages[0]);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await ThemeAndNavigationChecks.RunAsync(window,capture);
        await ApplicationScopeVisualChecks.RunAsync(capture);
        await UiPolishChecks.RunAsync(window,cache["panel"],capture);
        var nativeDial = (PowerDial)cache["panel"].FindName("Dial");
        foreach (var stopName in new[] { "ScannerStopTail", "ScannerStopMid", "ScannerStopHead" })
        {
            var color = ((GradientStop)nativeDial.FindName(stopName)).Color;
            if (color.R != color.G || color.G != color.B) throw new InvalidOperationException("The monochrome scanner retained a colored gradient stop.");
        }
        var trace = ((System.Windows.Shapes.Path)cache["panel"].FindName("ScopeTrace")).Stroke as SolidColorBrush;
        if (trace is null || trace.Color.R != trace.Color.G || trace.Color.G != trace.Color.B || trace.Color.R < 235)
            throw new InvalidOperationException("The black theme's real graph is not white.");
        await ProductRedesignChecks.RunAsync(window, cache["panel"], capture);
        foreach (var size in new[] { (880d,600d), (1040d,740d) })
        {
            window.Width = size.Item1; window.Height = size.Item2;
            foreach (var placement in new[] { "Left", "Top", "Right" })
            {
                ShellLayout.Apply(window, placement);
                foreach (var page in Pages)
                {
                    Select(page);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    var content = (FrameworkElement)host.Content;
                    if (content.ActualWidth < 650 || content.ActualHeight < 400)
                        throw new InvalidOperationException("A production page collapsed at a supported window size: " + page.Key);
                    if (size.Item1 == 880 && placement == "Left") capture(window,"C:/Temp/zapret-small-" + page.Key + ".png");
                }
            }
        }
        ShellLayout.Apply(window, "Left");
        window.Width = 1040; window.Height = 740; Select(Pages[0]);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(250);
        capture(window, "C:/Temp/zapret-full-panel-small.png");
        if (typeof(AppState).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) is not null)
            throw new InvalidOperationException("Visual review initialized production AppState.");
        var lazy = typeof(TelegramProxy).GetField("LazyInstance", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        if (lazy?.GetType().GetProperty("IsValueCreated")?.GetValue(lazy) is true)
            throw new InvalidOperationException("Visual review initialized the production Telegram proxy.");
        File.WriteAllText("C:/Temp/zapret-full-ui-checks.txt", "PASS: seven production destinations plus integrated auto-pick; 42 small-page layouts in left/top/right navigation at 880x600 and 1040x740; six accent-linked icons and three sidebar styles; switch binding/automation/initial state/mid-animation/reversal/reduced-motion/disabled/hide/unload/template cleanup; combo layout/popup/selection/focus template; flat accent resources; no AppState or TelegramProxy initialization; no network/system commands.");
        window.Close();
    }

    private static object ReadMarkup(string name)
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "ui-source", name + ".xaml");
        var document = XDocument.Load(path);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        document.Root!.Attribute(x + "Class")?.Remove();
        foreach (var element in document.Descendants().ToArray())
        {
            if (element.Name.NamespaceName.StartsWith("clr-namespace:ZapretGui", StringComparison.Ordinal)
                && !element.Name.NamespaceName.Contains(";assembly=", StringComparison.Ordinal))
                element.Name = XName.Get(element.Name.LocalName, element.Name.NamespaceName + ";assembly=ZapretGUI");
            if (element.Name.LocalName == "EventSetter") { element.Remove(); continue; }
            if (element.Name.LocalName is "Binding" or "MultiBinding") element.SetAttributeValue("Mode", "OneWay");
            if (element.Name.LocalName == "UserListsEditor")
            {
                element.ReplaceWith(new XElement(wpf + "Border", new XAttribute("Visibility", "Collapsed")));
                continue;
            }
            foreach (var attribute in element.Attributes().ToArray())
            {
                if (!attribute.IsNamespaceDeclaration && attribute.Name.NamespaceName.StartsWith("clr-namespace:ZapretGui", StringComparison.Ordinal)
                    && !attribute.Name.NamespaceName.Contains(";assembly=", StringComparison.Ordinal))
                {
                    element.Add(new XAttribute(XName.Get(attribute.Name.LocalName, attribute.Name.NamespaceName + ";assembly=ZapretGUI"), attribute.Value));
                    attribute.Remove();
                    continue;
                }
                if (attribute.IsNamespaceDeclaration && attribute.Value.StartsWith("clr-namespace:ZapretGui", StringComparison.Ordinal)
                    && !attribute.Value.Contains(";assembly=", StringComparison.Ordinal))
                    attribute.Value += ";assembly=ZapretGUI";
                else if (attribute.Value.StartsWith("On", StringComparison.Ordinal) && attribute.Value.Length > 2 && char.IsUpper(attribute.Value[2]))
                    attribute.Remove();
                else if (attribute.Name.LocalName == "Command") attribute.Remove();
                else if (attribute.Value.Contains("IsEmpty, RelativeSource=", StringComparison.Ordinal)) attribute.Value = "Collapsed";
                else if (attribute.Value.StartsWith("{Binding", StringComparison.Ordinal))
                {
                    attribute.Value = System.Text.RegularExpressions.Regex.Replace(attribute.Value,
                        @"Mode\s*=\s*(TwoWay|OneWayToSource)", "Mode=OneWay");
                    if (!System.Text.RegularExpressions.Regex.IsMatch(attribute.Value, @"\bMode\s*="))
                        attribute.Value = attribute.Value == "{Binding}" ? "{Binding Mode=OneWay}" : attribute.Value.Insert(attribute.Value.Length - 1, ", Mode=OneWay");
                }
            }
        }
        // Resource paths in the native controls themselves continue to resolve from ZapretGUI.
        return XamlReader.Parse(document.ToString());
    }

    private static void PrepareView(FrameworkElement view, string key)
    {
        if (key == "diagnostics")
        {
            ((FrameworkElement)view.FindName("SummaryCard")).Visibility = Visibility.Collapsed;
            ((FrameworkElement)view.FindName("RowsBox")).Visibility = Visibility.Collapsed;
            ((FrameworkElement)view.FindName("EmptyState")).Visibility = Visibility.Visible;
        }
        if (key == "settings")
        {
            if (view.FindName("CursorBackgroundSwitch") is System.Windows.Controls.Primitives.ToggleButton backdrop)
            {
                backdrop.IsChecked = Fx.CursorBackgroundEnabled;
                backdrop.Checked += (_, _) => Fx.CursorBackgroundEnabled = true;
                backdrop.Unchecked += (_, _) => Fx.CursorBackgroundEnabled = false;
            }
            if (view.FindName("ReducedMotionSwitch") is System.Windows.Controls.Primitives.ToggleButton reduced)
            {
                reduced.IsChecked = Fx.ReducedMotion;
                reduced.Checked += (_, _) => Fx.ReducedMotion = true;
                reduced.Unchecked += (_, _) => Fx.ReducedMotion = false;
            }
            if (view.FindName("AccentPicker") is Panel picker)
                foreach (var swatch in picker.Children.OfType<RadioButton>())
                {
                    swatch.IsChecked = Equals(swatch.Tag, ZapretGui.Themes.AccentManager.CurrentName);
                    swatch.Checked += (_, _) => { if (swatch.Tag is string name) ZapretGui.Themes.AccentManager.Apply(name); };
                }
        }
        if (key == "strategies" && view.FindName("List") is ListBox strategies)
        {
            strategies.ItemsSource = new[] { "General ALT 9", "General SIMPLE FAKE", "General FAKE TLS AUTO ALT3" }
                .Select(name => new { DisplayName = name, Variant = "", Summary = "TCP · TLS · UDP", PacketSummary = "fake · multidisorder · split", TechnicalSummary = "Образец стратегии",
                    IsFavorite = false, HasWorked = false, IsRecommended = false, HasAutoPickResult = false, Tags = new[] { "Discord", "YouTube" } });
            ((Button)view.FindName("OpenAutoPickButton")).Click += (_,_) =>
            {
                var assistant = (FrameworkElement)ReadMarkup("ConnectionAssistantView");assistant.DataContext = view.DataContext;
                ((ContentControl)view.FindName("AutoPickHost")).Content = assistant;
                ((FrameworkElement)view.FindName("ListContent")).Visibility = Visibility.Collapsed;
                ((FrameworkElement)view.FindName("AutoPickPanel")).Visibility = Visibility.Visible;
            };
            ((Button)view.FindName("BackToStrategiesButton")).Click += (_,_) =>
            {
                ((ContentControl)view.FindName("AutoPickHost")).Content = null;
                ((FrameworkElement)view.FindName("ListContent")).Visibility = Visibility.Visible;
                ((FrameworkElement)view.FindName("AutoPickPanel")).Visibility = Visibility.Collapsed;
            };
        }
        if (key != "panel") return;
        var demo=(IDictionary<string,object?>)view.DataContext;
        var dial=(PowerDial)view.FindName("Dial");
        void ToggleDemo(){if(demo["ToggleBypassCommand"] is RelayCommand command)command.Execute(null);}
        dial.Activated+=(_,_)=>ToggleDemo();dial.Deactivated+=(_,_)=>ToggleDemo();
        var scopeHeader=((Grid)((Border)view.FindName("PowerWell")).Child).Children.OfType<DockPanel>().Single();
        scopeHeader.Children.OfType<Button>().Single().Click+=(_,_)=>
        {
            var owner=Window.GetWindow(view);
            var paths=demo.TryGetValue("PreviewScopePaths",out var value)&&value is string[] previous?previous:Array.Empty<string>();
            var editor=new ZapretGui.Views.ApplicationScopeWindow(demo["IsApplicationScoped"] is true,paths){Owner=owner};
            if(editor.ShowDialog()!=true)return;
            demo["PreviewScopePaths"]=editor.SelectedPaths;demo["IsApplicationScoped"]=editor.ScopeEnabled;
            demo["ApplicationScopeText"]=editor.ScopeEnabled?$"Выбранные приложения: {editor.SelectedPaths.Length}":"Все приложения";
            demo["SelectedApplicationBadges"]=editor.ScopeEnabled?editor.SelectedPaths.Take(3).Select(path=>new ApplicationBadge(path)).ToArray():Array.Empty<ApplicationBadge>();
            demo["AdditionalApplicationsText"]=editor.ScopeEnabled&&editor.SelectedPaths.Length>3?"+"+(editor.SelectedPaths.Length-3):"";
        };
        var scroll = (ScrollViewer)view.FindName("BodyScroll");
        var narrow = false;
        scroll.SizeChanged += (_, args) =>
        {
            narrow = DashboardLayout.Apply(view, args.NewSize.Width, args.NewSize.Height, narrow);
        };
        var canvas = (Canvas)view.FindName("ScopeCanvas");
        canvas.SizeChanged += (_, args) =>
        {
            var width = Math.Max(1, args.NewSize.Width); var height = Math.Max(1, args.NewSize.Height);
            var geometry = new StreamGeometry();
            using (var points = geometry.Open())
            {
                points.BeginFigure(new Point(3,height-1-PreviewPackets[0].PacketsPerSecond/150*Math.Max(1,height-23)),false,false);
                for (int i = 1; i < 160; i++) points.LineTo(new Point(3+i*(width-6)/159,height-1-PreviewPackets[i].PacketsPerSecond/150*Math.Max(1,height-23)),true,false);
            }
            ((System.Windows.Shapes.Path)view.FindName("ScopeTrace")).Data = geometry;
            var dot = (Ellipse)view.FindName("ScopeDot");
            Canvas.SetLeft(dot,width-6);Canvas.SetTop(dot,height-1-PreviewPackets[159].PacketsPerSecond/150*Math.Max(1,height-23)-3);
            dot.Visibility = Visibility.Visible;
            ((Grid)view.FindName("ScopeContent")).Clip = new RectangleGeometry(new Rect(0, 0, width, height), 14, 14);
        };
    }

    private static object SampleModel()
    {
    var model=new
    {
        IsRunning = true, IsBusy = false, IsProbing = false, HasUpdate = false, StatusTitle = "Обход работает", ApplicationScopeText = "Все приложения", IsApplicationScoped = false, CanChangeApplicationScope = true,
        SelectedApplicationBadges=Array.Empty<ApplicationBadge>(),AdditionalApplicationsText="",
        BypassState = BypassState.Running, UptimeText = "00:23", SelectedStrategyName = "General ALT 9",
        SelectedStrategySummary = "Образец данных", ServiceState = ServiceState.Stopped,
        ServiceStateText = "Служба остановлена", InstalledServiceStrategy = "General ALT 9",
        IsGameFilterOn = false, GameFilterText = "Выключен", AutoUpdateCheck = true,
        ProbeActionText = "Проверить", ProbeEmptyText = "Проверка ещё не запускалась", Probes = Array.Empty<object>(),
        Traffic = new { WinwsPidText = "13092", WinwsMemoryText = "13 МБ · winws.exe", PacketsText = "261",
            TransferRatesText = "↓ 328 Кбит/с · ↑ 270 Кбит/с", SessionTrafficText = "↓ 1,2 МБ · ↑ 707,5 КБ",SampleHistory=PreviewPackets },
        StrategyActionText = "Применить", CanApplySelectedStrategy = true,
        Tester = new { IsRunning = false, HasActivity = false, HasResults = false, Results = Array.Empty<object>() },
        Assistant = new { GoalAll = true, IsBusy = false, CanCancel = false, HasRecommendation = false, StatusText = "Готово к проверке" },
        DnsLabel = "Не настроен", DnsDetail = "Предпросмотр. Настройки системы не меняются.", BrowserLabel = "Не настроено",
        BrowserDetail = "Предпросмотр", DnsSelectedProviderName = "Quad9", CanSelectProvider = false,
        Providers = new[] { "Quad9", "Cloudflare" }, SelectedProviderIndex = 0, DnsAdapter = "Ethernet · образец", CanEnableDns = false, PersistLogs = false
    };
    IDictionary<string,object?> result=new System.Dynamic.ExpandoObject();
    foreach(var property in model.GetType().GetProperties())result.Add(property.Name,property.GetValue(model));
    result["ToggleBypassCommand"]=new RelayCommand(()=>
    {
        var running=result["IsRunning"] is not true;
        result["IsRunning"]=running;result["BypassState"]=running?BypassState.Running:BypassState.Stopped;
        result["StatusTitle"]=running?"Обход работает":"Обход выключен";result["UptimeText"]=running?"00:23":"00:00";
    });
    return result;
    }
}
