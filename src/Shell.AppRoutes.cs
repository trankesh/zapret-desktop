using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        bool previewApps;
        readonly Dictionary<string,WindowsApp> appMetadata=new Dictionary<string,WindowsApp>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Task<BitmapSource>> appIcons=new Dictionary<string,Task<BitmapSource>>(StringComparer.OrdinalIgnoreCase);
        readonly SemaphoreSlim iconReaders=new SemaphoreSlim(3);
        Task<WindowsApp[]> appCatalog,activeApps;
        DateTime activeAppsAt,catalogAt;
        internal void PreviewAppRoutes()
        {
            if (!preview) throw new InvalidOperationException();
            previewApps=true;
            try { Navigate("Routes"); }
            finally { previewApps=false; }
        }
        static WindowsApp[] DemoApps(bool processes)
        {
            var apps=new[]{
                new WindowsApp("Discord.exe","Discord"),new WindowsApp("firefox.exe","Firefox"),
                new WindowsApp("chrome.exe","Google Chrome"),new WindowsApp("msedge.exe","Microsoft Edge"),
                new WindowsApp("Spotify.exe","Spotify"),new WindowsApp("Steam.exe","Steam"),
                new WindowsApp("Telegram.exe","Telegram"),new WindowsApp("Code.exe","Visual Studio Code")};
            if (!processes) return apps;
            return apps.Where(x=>x.Name!="chrome.exe" && x.Name!="msedge.exe" && x.Name!="Spotify.exe")
                .Concat(new[]{new WindowsApp("steamwebhelper.exe","Steam Web Helper")})
                .OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        async Task<WindowsApp[]> ApplicationList(bool processes,bool refresh)
        {
            if (preview) return DemoApps(processes);
            if (processes) {
                if (activeApps==null || activeApps.IsCompleted && (refresh || (DateTime.UtcNow-activeAppsAt).TotalSeconds>20)) {
                    activeAppsAt=DateTime.UtcNow;
                    activeApps=Task.Run((Func<WindowsApp[]>)WindowsApps.Running);
                }
            } else if (appCatalog==null || appCatalog.IsCompleted && (refresh || (DateTime.UtcNow-catalogAt).TotalMinutes>2)) {
                catalogAt=DateTime.UtcNow;
                appCatalog=WindowsApps.Installed();
            }
            var request=processes ? activeApps : appCatalog;
            var items=await request;
            if (request!=(processes ? activeApps : appCatalog)) return items;
            foreach (var item in items) {
                WindowsApp current;
                if (!appMetadata.TryGetValue(item.Name,out current) || !processes || current.FileName==null)
                    appMetadata[item.Name]=item;
                else if (item.FileName!=null && current.FileName!=item.FileName)
                    appMetadata[item.Name]=new WindowsApp(item.Name,current.Title,item.FileName,item.Package);
            }
            // Search exactly what the process list displays, including the title
            // that Windows registered for an executable from the Start menu.
            return processes ? items.Select(item=>AppInfo(item.Name)).ToArray() : items;
        }
        WindowsApp AppInfo(string name)
        {
            WindowsApp item;
            if (appMetadata.TryGetValue(name,out item)) return item;
            if (preview) return DemoApps(false).FirstOrDefault(a=>a.Name.Equals(name,StringComparison.OrdinalIgnoreCase)) ?? new WindowsApp(name,name);
            return new WindowsApp(name,name);
        }
        async Task<BitmapSource> ReadApplicationIcon(WindowsApp app)
        {
            await iconReaders.WaitAsync();
            try { return await Task.Run(()=>WindowsApps.IconFor(app)); }
            finally { iconReaders.Release(); }
        }
        static string BrandFor(WindowsApp app)
        {
            if (ServiceIcon.Find(app.Title)!=null) return app.Title;
            var stem=Path.GetFileNameWithoutExtension(app.Name);
            switch (stem.ToLowerInvariant()) {
                case "chrome":return "Google Chrome";
                case "msedge":return "Microsoft Edge";
                case "code":return "Visual Studio Code";
                case "steamwebhelper":return "Steam";
                default:return stem;
            }
        }
        FrameworkElement AppBadge(WindowsApp app)
        {
            string brand=BrandFor(app);
            var view=new Grid { Width=28,Height=28,VerticalAlignment=VerticalAlignment.Center };
            view.Children.Add(ServiceIcon.Find(brand)!=null ? ServiceBadge(brand) : IconShape(AppsGlyph,22,Muted));
            if (preview || (app.FileName==null && app.Package==null)) return view;
            string key=app.Package ?? app.FileName;
            view.Loaded+=async(s,e)=>{
                try {
                    Task<BitmapSource> request;
                    if (!appIcons.TryGetValue(key,out request)) {
                        if (appIcons.Count>=512) appIcons.Clear();
                        appIcons[key]=request=ReadApplicationIcon(app);
                    }
                    var bitmap=await request;
                    if (bitmap==null || !view.IsLoaded) return;
                    view.Children.Clear(); view.Children.Add(RouteImage(bitmap));
                } catch { /* Keep the fallback when the program was removed or cannot be read. */ }
            };
            return view;
        }
        DockPanel AppTitle(WindowsApp app,bool byProcess)
        {
            var row=new DockPanel();
            var badge=AppBadge(app);
            badge.Margin=new Thickness(0,0,12,0); row.Children.Add(badge);
            var title=OneLine(byProcess ? app.Name : app.Title,16,null);
            title.FontWeight=FontWeights.SemiBold;
            var text=Stack(title);
            if (!String.Equals(app.Name,app.Title,StringComparison.OrdinalIgnoreCase)) {
                var detail=OneLine(byProcess ? app.Title : app.Name,14,Muted);
                detail.Margin=new Thickness(0,2,0,0);
                text.Children.Add(detail);
            }
            text.VerticalAlignment=VerticalAlignment.Center; row.Children.Add(text);
            return row;
        }

        // Only the filename is passed to the rule writer. Resolve the visible
        // title and icon on the device and discard the paths when the GUI exits.
        Window AppRuleEditor(ApplicationRoutes apps,WindowsApp app,Action<string,RouteMode> onApply)
        {
            Window editor=null;
            bool manual=app==null;
            var panel=Stack();
            var name=new TextBox {Text=manual ? "" : app.Name,Tag="Например, firefox.exe",MaxLength=255};
            AutomationProperties.SetName(name,"Имя процесса с расширением EXE");
            if (manual) {
                panel.Children.Add(Label("ИМЯ ПРОЦЕССА"));
                panel.Children.Add(name); Gap(panel,8);
            } else {
                var info=Card(AppTitle(app,false));
                info.Margin=new Thickness(0,0,0,16); info.Padding=new Thickness(14);
                panel.Children.Add(info);
            }
            var error=Text("",14,Color("#FFB4A9")); error.Visibility=Visibility.Collapsed;
            error.Margin=new Thickness(0,0,0,12);
            panel.Children.Add(error); panel.Children.Add(Label("КАК ПОДКЛЮЧАТЬСЯ"));
            var modes=new[]{RouteMode.Vpn,RouteMode.Zapret,RouteMode.Exclude};
            var hints=new[]{
                WantVpn ? "Использовать выбранный сервер" : "Нужен режим «VPN» или «Вместе»",
                WantZapret ? "Применить текущую стратегию" : "Нужен режим «Zapret» или «Вместе»",
                "Без VPN и обработки Zapret"
            };
            RouteMode selectedMode=apps.Mode(name.Text);
            if (selectedMode==RouteMode.Default) selectedMode=WantVpn ? RouteMode.Vpn : RouteMode.Zapret;
            var options=new List<Button>();
            var markers=new List<Border>();
            Action<RouteMode> choose=mode=>{
                selectedMode=mode;
                for (int i=0;i<options.Count;i++) {
                    bool active=modes[i]==mode;
                    options[i].Background=Tone(active ? "TonalBrush" : "ContainerBrush");
                    AutomationProperties.SetItemStatus(options[i],active ? "Выбрано" : "");
                    markers[i].BorderBrush=active ? Accent : Muted;
                    markers[i].Child=active ? new Border { Background=Accent,Width=10,Height=10,CornerRadius=new CornerRadius(5) } : null;
                }
            };
            for (int i=0;i<modes.Length;i++) {
                var mode=modes[i];
                var b=Button("",()=>choose(mode),false,false);
                var title=Text(RouteLabel(mode),16,null); title.FontWeight=FontWeights.SemiBold;
                var desc=Text(hints[i],14,Muted); desc.Margin=new Thickness(0,3,0,0);
                var ring=new Border {Width=20,Height=20,CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(2),
                    VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,13,0)};
                b.Content=new DockPanel {Children={ring,Stack(title,desc)}};
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch; b.Padding=new Thickness(14,11,14,11);
                AutomationProperties.SetName(b,title.Text+". "+desc.Text);
                options.Add(b); markers.Add(ring);
                panel.Children.Add(b);
            }
            choose(selectedMode); Gap(panel,6);
            panel.Children.Add(Text("Правило важнее правил сайтов и действует для всех процессов с таким именем.",14,Muted));
            var remove=Button("Убрать правило",()=>{ onApply(ApplicationRoutes.Name(name.Text),RouteMode.Default);editor.Close(); },false,false);
            remove.Margin=new Thickness(0,14,0,0);
            panel.Children.Add(remove);
            var apply=Button("",()=>{
                string image=ApplicationRoutes.Name(name.Text);
                if (image==null) {
                    error.Text="Укажи имя файла с расширением .exe без пути и параметров.";
                    error.Visibility=Visibility.Visible; name.Focus(); return;
                }
                if (!manual && !preview) {
                    var existing=AppInfo(image);
                    if (app.Title!=image || existing.FileName==null) appMetadata[image]=app;
                }
                onApply(image,selectedMode);
                editor.Close();
            },true,false);
            Action check=()=>{
                error.Visibility=Visibility.Collapsed;
                var current=apps.Mode(ApplicationRoutes.Name(name.Text));
                bool existing=current!=RouteMode.Default;
                remove.Visibility=existing ? Visibility.Visible : Visibility.Collapsed;
                apply.IsEnabled=!String.IsNullOrWhiteSpace(name.Text);
                ((TextBlock)apply.Content).Text=existing ? "Применить" : "Добавить";
                if (existing) choose(current);
            };
            name.TextChanged+=(s,e)=>check(); check();
            editor=Surface(manual ? "Указать процесс" : "Маршрут приложения",panel,
                ButtonGrid(2,Button("Отмена",()=>editor.Close(),false,false),apply));
            if (manual) editor.Loaded+=(s,e)=>name.Focus();
            return editor;
        }

        static bool AppMatch(WindowsApp app,string query)
        {
            return app.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
                app.Title.IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0;
        }
        Window AppPicker(ApplicationRoutes rules,Action<string,RouteMode> edit,bool byProcess=false)
        {
            Window picker=null;
            var installed=Button("Приложения",delegate {},false,false);
            var running=Button("Процессы",delegate {},false,false);
            var tabs=Segments(byProcess ? 1 : 0,installed,running);
            var search=new TextBox {Tag="Название или имя EXE",Margin=new Thickness(0,12,0,0)};
            AutomationProperties.SetName(search,"Поиск приложения или процесса");
            var refresh=IconButton(RefreshGlyph,"Обновить список",delegate {});
            refresh.Margin=new Thickness(6,10,0,0);
            var searchBar=new DockPanel();
            DockPanel.SetDock(refresh,Dock.Right); searchBar.Children.Add(refresh);searchBar.Children.Add(search);
            var head=Text("",14,Muted); head.Margin=new Thickness(2,10,2,10);
            var meter=new WaveIndicator { IsIndeterminate=true,Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,10) };
            var body=new DockPanel();
            var header=Stack(tabs,searchBar,head,meter);
            DockPanel.SetDock(header,Dock.Top); body.Children.Add(header);
            var rows=Stack();
            var scroller=(ScrollViewer)Scroll(rows); body.Children.Add(scroller);
            Action<WindowsApp> open=app=>{
                bool done=false;
                var editor=AppRuleEditor(rules,app,(n,m)=>{edit(n,m); done=true;});
                editor.Owner=picker;
                editor.ShowDialog();
                if (done) picker.Close();
            };
            var browse=Button("Выбрать EXE…",()=>{
                var file=new Microsoft.Win32.OpenFileDialog { Filter="Приложения (*.exe)|*.exe",Title="Выбери программу",Multiselect=false,CheckFileExists=true };
                if (file.ShowDialog(picker)!=true) return;
                var item=WindowsApps.FromPath(file.FileName,Path.GetFileNameWithoutExtension(file.FileName));
                if (item!=null) open(item);
                else head.Text="Выбери EXE на локальном диске или укажи имя вручную.";
            },false,false);
            var manual=Button("Ввести имя",()=>open(null),false,false);
            picker=Surface("Добавить приложение",body,ButtonGrid(2,browse,manual),true);
            WindowsApp[] items=null;
            const int batch=40;
            int limit=batch,request=0;
            Action draw=null;
            draw=()=>{
                if (items==null) return;
                string query=search.Text.Trim();
                double offset=limit>batch ? MouseScrolling.Offset(scroller) : 0;
                var matches=items.Where(a=>AppMatch(a,query)).ToArray();
                rows.Children.Clear();
                head.Text=(byProcess ? "Сейчас запущены" : "Из меню «Пуск»")+" · "+matches.Length;
                if (matches.Length==0) {
                    rows.Children.Add(Note(byProcess ? "Запусти нужную программу и обнови список. Можно также указать её EXE вручную." :
                        "Нет совпадений. Если программа запущена, поищи её среди процессов.",false));
                    if (!byProcess) rows.Children.Add(Button("Искать среди процессов",()=>
                        running.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)),false,false));
                    else if (query.Length>0) rows.Children.Add(Button("Показать все процессы",()=>search.Clear(),false,false));
                }
                foreach (var app in matches.Take(limit)) {
                    var b=Button("",()=>open(app),false,false);
                    var row=AppTitle(app,byProcess);
                    var mode=rules.Mode(app.Name);
                    var tail=mode==RouteMode.Default ? IconShape(PlusGlyph,18,Muted) : IconShape("M4 12 L9 17 L20 6",19,Accent);
                    tail.Margin=new Thickness(8,0,0,0); DockPanel.SetDock(tail,Dock.Right); row.Children.Insert(0,tail);
                    b.HorizontalContentAlignment=HorizontalAlignment.Stretch; b.Padding=new Thickness(12,9,12,9);
                    b.MinHeight=52; b.Margin=new Thickness(0,0,0,6); b.Content=row;
                    b.ToolTip=mode==RouteMode.Default ? app.Name : app.Name+" · "+RouteLabel(mode);
                    AutomationProperties.SetName(b,app.Title+" · "+b.ToolTip);
                    rows.Children.Add(b);
                }
                if (matches.Length>limit)
                    rows.Children.Add(Button("Показать ещё · "+(matches.Length-limit),()=>{ limit+=batch; draw(); },false,false));
                scroller.ScrollToVerticalOffset(offset);
            };
            Func<bool,Task> load=async update=>{
                int id=++request;
                limit=batch; items=null; rows.Children.Clear();
                SetSegment(tabs,byProcess ? 1 : 0);
                search.Tag=byProcess ? "Поиск запущенного процесса" : "Название или имя EXE";
                refresh.IsEnabled=false; head.Text="Читаем список Windows…";
                meter.Visibility=Visibility.Visible;
                WindowsApp[] result;
                try { result=await ApplicationList(byProcess,update); }
                catch { result=new WindowsApp[0]; }
                if (request!=id) return;
                refresh.IsEnabled=true; meter.Visibility=Visibility.Collapsed;
                items=result; draw(); TabFade(rows);
            };
            installed.Click+=async(s,e)=>{ byProcess=false; await load(false); };
            running.Click+=async(s,e)=>{ byProcess=true; await load(true); };
            refresh.Click+=async(s,e)=>await load(true);
            search.TextChanged+=(s,e)=>{ limit=batch; draw(); };
            search.KeyDown+=(s,e)=>{
                if (e.Key!=Key.Enter || items==null) return;
                var found=items.Where(a=>AppMatch(a,search.Text.Trim())).Take(2).ToArray();
                if (found.Length==1) { e.Handled=true; open(found[0]); }
            };
            picker.Closed+=(s,e)=>request++;
            picker.Loaded+=async(s,e)=>{ if (!preview) search.Focus(); await load(byProcess); };
            return picker;
        }

        void RenderAppRules(StackPanel rows,DomainRoutes draft,string query,int limit,Action<string,RouteMode> edit,Action more,string support)
        {
            var rules=draft.Apps;
            var add=Button("Добавить приложение",()=>AppPicker(rules,edit).ShowDialog(),false,false);
            add.Style=(Style)Window.FindResource("Tonal");
            rows.Children.Add(add);
            var summary=Text("Правила приложений важнее правил сайтов. Локальная сеть доступна напрямую.",14,Muted);
            summary.Margin=new Thickness(2,2,2,12);rows.Children.Add(summary);
            if (!String.IsNullOrEmpty(support) && WantZapret) {
                rows.Children.Add(Note(support,false));
                Gap(rows,8);
            }
            var list=Stack(); rows.Children.Add(list);
            Action populate=()=>{
                list.Children.Clear();
                var matches=rules.Names.Select(AppInfo).Where(a=>AppMatch(a,query)).ToArray();
                foreach (var item in matches.Take(limit)) {
                    var mode=rules.Mode(item.Name);
                    string hint=mode==RouteMode.Vpn && !WantVpn ? "VPN выключен" :
                        mode==RouteMode.Zapret && !WantZapret ? "Zapret выключен" :
                        item.Title!=item.Name ? item.Name : null;
                    AddRouteRow(list,item.Title,hint,RouteLabel(mode),()=>AppRuleEditor(rules,item,edit).ShowDialog(),AppBadge(item));
                }
                if (matches.Length>limit) list.Children.Add(Button("Показать ещё · "+(matches.Length-limit),more,false,false));
                if (matches.Length==0) list.Children.Add(Card(Text(query.Length>0 ? "Приложение не найдено." :
                    "Выбери программу из меню «Пуск» или среди запущенных процессов. Можно указать EXE вручную.",15,null)));
            };
            populate();
            if (!preview && rules.Count!=0 && rules.Names.Any(n=>!appMetadata.ContainsKey(n))) {
                list.Loaded+=async(s,e)=>{
                    try {
                        await ApplicationList(false,false);
                        if (!list.IsLoaded) return;
                        if (rules.Names.Any(n=>!appMetadata.ContainsKey(n))) await ApplicationList(true,false);
                        if (list.IsLoaded) populate();
                    } catch { /* The saved filename remains usable without local metadata. */ }
                };
            }
        }
        internal Window PreviewAppEditor(string page)
        {
            if (!preview) throw new InvalidOperationException();
            var rules=new ApplicationRoutes(Root);
            rules.Set("firefox.exe",RouteMode.Vpn);
            if (page=="Routes-AppRule") return AppRuleEditor(rules,AppInfo("firefox.exe"),(n,m)=>{});
            return AppPicker(rules,(n,m)=>{},page=="Routes-Running");
        }
    }
}
