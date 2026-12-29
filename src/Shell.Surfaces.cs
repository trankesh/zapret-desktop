using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        public string GuiVersion { get { var version = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute),false).Cast<AssemblyInformationalVersionAttribute>().FirstOrDefault(); return version == null ? Assembly.GetExecutingAssembly().GetName().Version.ToString(3) : version.InformationalVersion; } }
        string watchedRoot;
        DateTime watchedVersionTime;
        DateTime watchedFallbackTime;
        string installedVersion = "не выбран";
        TextBlock installedVersionText;
        readonly HashSet<string> testSelection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void RefreshVersion(bool? known=null,DateTime? serviceTime=null,DateTime? versionTime=null)
        {
            bool ready=known ?? Ready;
            DateTime changed=serviceTime ?? (ready ? File.GetLastWriteTimeUtc(Path.Combine(Root,"service.bat")) : DateTime.MinValue);
            string fallback = ready ? Path.Combine(Root, ".service", "version.txt") : "";
            DateTime fallbackTime=versionTime ?? (File.Exists(fallback) ? File.GetLastWriteTimeUtc(fallback) : DateTime.MinValue);
            if (watchedRoot != Root || watchedVersionTime != changed || watchedFallbackTime != fallbackTime) {
                watchedRoot = Root; watchedVersionTime = changed; watchedFallbackTime = fallbackTime;
                try { installedVersion = Bundle.Version(Root); }
                catch (IOException) { installedVersion = "недоступна"; watchedVersionTime = DateTime.MinValue; }
                catch (UnauthorizedAccessException) { installedVersion = "недоступна"; watchedVersionTime = DateTime.MinValue; }
            }
            Find<TextBlock>("BundleBadge").Text = ready ? "Zapret " + installedVersion : String.IsNullOrWhiteSpace(Root) ? "Набор не выбран" : "Набор недоступен";
            if (installedVersionText != null) installedVersionText.Text = "Набор Flowseal · " + installedVersion;
        }
        UIElement VersionsCard()
        {
            RefreshVersion();
            installedVersionText = Text("Набор Flowseal · " + installedVersion, 16, Muted);
            var content=Stack(Label("ВЕРСИИ"),Text("Zapret Desktop GUI · "+GuiVersion,16,null),new Border {Height=10},installedVersionText,new Border {Height=16});
            guiCheckButton=Wide("Проверить обновления GUI",()=>{ var ignored=CheckGuiUpdate(); }); guiCheckButton.Margin=new Thickness(0); content.Children.Add(guiCheckButton);
            guiUpdateMeter=new WaveIndicator { IsIndeterminate=true, Margin=new Thickness(0,10,0,0) }; content.Children.Add(guiUpdateMeter);
            guiUpdateNote=Text(guiUpdateMessage ?? "",14,Muted); guiUpdateNote.Margin=new Thickness(0,12,0,0); content.Children.Add(guiUpdateNote);
            guiReleaseButton=Wide("Открыть релиз на GitHub ↗",()=>{ if(guiRelease!=null) Process.Start(guiRelease.ReleaseUrl); },true); guiReleaseButton.Margin=new Thickness(0,12,0,0); content.Children.Add(guiReleaseButton);
            RefreshGuiUpdateControls(); return Card(content);
        }
        bool guiUpdateChecking;
        string guiUpdateMessage;
        GuiRelease guiRelease;
        TextBlock guiUpdateNote;
        WaveIndicator guiUpdateMeter;
        Button guiCheckButton,guiReleaseButton;
        void RefreshGuiUpdateControls()
        {
            if(guiCheckButton==null) return;
            guiCheckButton.IsEnabled=!guiUpdateChecking && !busy; guiCheckButton.Content=guiUpdateChecking ? "Проверяем…" : "Проверить обновления GUI";
            guiUpdateMeter.Visibility=guiUpdateChecking ? Visibility.Visible : Visibility.Collapsed;
            guiUpdateNote.Text=guiUpdateMessage ?? ""; guiUpdateNote.Visibility=String.IsNullOrEmpty(guiUpdateMessage) ? Visibility.Collapsed : Visibility.Visible;
            guiReleaseButton.Visibility=guiRelease==null || guiUpdateChecking ? Visibility.Collapsed : Visibility.Visible;
        }
        async Task CheckGuiUpdate()
        {
            if(guiUpdateChecking || SweepLocked || busy) return;
            guiUpdateChecking=true; guiRelease=null; guiUpdateMessage="Проверяем последний стабильный релиз на GitHub…"; RefreshGuiUpdateControls();
            try {
                var release=await GuiUpdates.Check(CancellationToken.None); int comparison=release.CompareTo(GuiVersion);
                if(comparison>0) { guiRelease=release; guiUpdateMessage="Доступна новая версия · "+release.VersionText; }
                else guiUpdateMessage=comparison==0 ? "Установлена актуальная версия · "+GuiVersion : "Установленная версия новее опубликованной на GitHub ("+release.VersionText+").";
            }
            catch(OperationCanceledException) { guiUpdateMessage="Не дождались ответа GitHub. Попробуй ещё раз."; }
            catch(HttpRequestException) { guiUpdateMessage="Не удалось связаться с GitHub. Проверь интернет и повтори проверку."; }
            catch(IOException error) { guiUpdateMessage=error.Message; }
            catch(Exception) { guiUpdateMessage="Не удалось проверить обновления. Попробуй позже."; }
            finally { guiUpdateChecking=false; RefreshGuiUpdateControls(); }
        }
        Window Surface(string title, UIElement content, UIElement footer, bool fixedBody=false)
        {
            var dialog = new SurfaceWindow { Title = title, Owner = Window, Width = Window.Width, Height = Window.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Tone("CanvasBrush"), Foreground = Color("#E6EDE9"), FontFamily = Window.FontFamily, FontSize = 15, Icon = Window.Icon, UseLayoutRounding = true };
            if (preview) {
                dialog.ShowInTaskbar=false; dialog.ShowActivated=false; dialog.Left=-20000; dialog.Top=0;
                dialog.WindowStartupLocation=WindowStartupLocation.Manual;
            }
            dialog.Resources.MergedDictionaries.Add(Window.Resources); WindowTheme.Attach(dialog);
            var grid = new Grid { Margin = new Thickness(20) }; grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var heading = Text(title, 25, null); heading.FontWeight = FontWeights.SemiBold; heading.Margin = new Thickness(0, 2, 0, 20); grid.Children.Add(heading);
            if (!fixedBody) ((FrameworkElement)content).VerticalAlignment=VerticalAlignment.Top;
            var scroll=fixedBody ? content : Scroll(content); Grid.SetRow(scroll,1); grid.Children.Add(scroll);
            dialog.KeyDown+=(s,e)=>{ if (e.Key==System.Windows.Input.Key.Escape && !e.Handled) { e.Handled=true; dialog.Close(); } };
            if (footer == null) { var close = Button("Закрыть", () => dialog.Close(), true, false); close.HorizontalAlignment = HorizontalAlignment.Stretch; close.Margin = new Thickness(0, 14, 0, 0); footer = close; }
            ((FrameworkElement)footer).Margin=new Thickness(0,14,0,0);
            Grid.SetRow(footer,2); grid.Children.Add(footer);
            dialog.Content=new Border { Background=Tone("CanvasBrush"), Child=grid };
            dialog.Body=grid;
            dialog.AllowMotion=()=>Motion && !windowClosed && !sessionEnding && Window.IsVisible;
            dialog.Loaded+=(s,e)=>Enter(grid,10,245);
            return dialog;
        }
        UIElement ReportCards(string report)
        {
            var panel = new StackPanel();
            foreach (string paragraph in Regex.Split(report.Trim(), @"\r?\n\s*\r?\n")) {
                if (String.IsNullOrWhiteSpace(paragraph)) continue;
                var step = Regex.Match(paragraph, @"^(\d+)\.\s*([\s\S]*)$");
                StackPanel body;
                if (step.Success) { body = Stack(Text("ШАГ " + step.Groups[1].Value, 14, Accent), new Border { Height = 8 }, Text(step.Groups[2].Value, 15, null)); }
                else body = Stack(Text(paragraph, 15, null));
                var card = Card(body); card.Padding = new Thickness(16); card.Margin = new Thickness(0, 0, 0, 12); panel.Children.Add(card);
            }
            return panel;
        }
        void StyledReport(string title, string report)
        {
            var content = Stack(title == "Предпросмотр hosts" ? HostsPreviewCards(report) : ReportCards(report));
            var copy = Button("Скопировать текст", () => { Clipboard.SetText(report); }, false, false); content.Children.Add(copy);
            Surface(title, content, null).ShowDialog();
        }
        UIElement HostsPreviewCards(string report)
        {
            var content = new StackPanel();
            if (hostsPlan != null) { content.Children.Add(Text("Новых: " + hostsPlan.Added + " · заменить: " + hostsPlan.Changed + " · удалить из блока: " + hostsPlan.Removed, 16, Accent)); Gap(content, 16); }
            foreach (string line in Regex.Split(report, @"\r?\n")) {
                string trimmed = line.Trim(); if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                var parts = Regex.Split(trimmed.Split('#')[0].Trim(), @"\s+"); if (parts.Length < 2) continue;
                var address = Text(parts[0], 14, Muted); address.Margin = new Thickness(0, 8, 0, 0);
                var card = Card(Stack(Text(String.Join(", ", parts.Skip(1)), 16, null), address)); card.Padding = new Thickness(14); card.Margin = new Thickness(0, 0, 0, 10); content.Children.Add(card);
            }
            return content;
        }
        UIElement LogEntry(string line)
        {
            string time = line.Length > 8 ? line.Substring(0, 8) : "";
            string message = line.Length > 10 ? line.Substring(10).TrimStart() : line;
            var body = Stack(Text(time, 14, Muted), new Border { Height = 5 }, Text(message, 14, line.Contains("ОШИБКА") ? Color("#DD9696") : Color("#D5D5DD")));
            return new Border { Padding = new Thickness(0, 12, 0, 12), BorderBrush = Color("#25252B"), BorderThickness = new Thickness(0, 0, 0, 1), Child = body };
        }
        static string ProfileDescription(string profile,int index)
        {
            var match=Regex.Match(profile,@"(?:^|\s)--name=(?:""([^""]*)""|(\S+))");
            string key=match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            switch (key.ToLowerInvariant()) {
                case "discord voice": return "Голосовой чат Discord";
                case "discord media": return "Медиафайлы Discord";
                case "domain quic": return "Сайты · QUIC";
                case "domain tls": return "Сайты · TLS";
                case "ip quic": return "IP-адреса · QUIC";
                case "ip tls": return "IP-адреса · TLS";
                case "youtube": return "YouTube";
                case "googlevideo": return "Видео YouTube";
                case "googlevideows": return "YouTube WS";
                case "gamefilter tcp":
                case "gamefilter udp": return "Игровой фильтр";
                case "gui-direct": return "Приложения без Zapret";
            }
            if (key.StartsWith("GUI-App-",StringComparison.Ordinal)) return "Приложения через Zapret";
            if (!String.IsNullOrEmpty(key)) return key;
            if (profile.Contains("--template=i")) return "Исключения IP-адресов";
            if (profile.Contains("--template=h")) return "Исключения сайтов";
            return "Профиль "+index;
        }
        Window ArgumentsSurface(Strategy strategy)
        {
            string args=Bundle.Arguments(strategy,Root,GameFilter.Read(Root));
            var content=Stack(Text(strategy.Name,21,Accent),new Border {Height=7},Text("Открой нужный раздел, чтобы посмотреть точные параметры запуска.",14,Muted));
            if (!String.IsNullOrEmpty(strategy.Methods)) {
                Gap(content,14);
                content.Children.Add(Card(Stack(Label("МЕТОДЫ СТРАТЕГИИ"),Text(strategy.Methods,15,null))));
            }
            Gap(content,14);
            int index=0;
            foreach (string profile in Regex.Split(args,@"\s+--new(?=\s|$)")) {
                string title=ProfileDescription(profile,++index);
                var filter=Regex.Match(profile,@"--filter-(tcp|udp)=([^\s]+)");
                var heading=Stack(OneLine(title,16,null));
                if (filter.Success) {
                    var ports=OneLine(filter.Groups[1].Value.ToUpperInvariant()+" · "+filter.Groups[2].Value,13,Muted);
                    ports.Margin=new Thickness(0,4,0,0);heading.Children.Add(ports);
                }
                var item=new Expander {Header=heading,Foreground=Muted,HorizontalContentAlignment=HorizontalAlignment.Stretch};
                item.Expanded+=(s,e)=>{
                    if (item.Content==null) item.Content=Text(profile.Trim().Replace(" --","\n--"),14,Muted);
                };
                var card=Card(item);card.Padding=new Thickness(14,9,14,9);card.Margin=new Thickness(0,0,0,8);
                content.Children.Add(card);
            }
            Window dialog=null;
            Button copy=null;
            copy=Button("Скопировать",()=>{Clipboard.SetText(args);copy.Content="Скопировано";},false,false);
            copy.ToolTip="Скопировать все аргументы вместе с локальными путями";
            dialog=Surface("Параметры стратегии",content,
                ButtonGrid(2,copy,Button("Закрыть",()=>dialog.Close(),false,false)));
            return dialog;
        }
        void ChooseTestStrategies(Action changed) { TestSelectionSurface(changed).ShowDialog(); }
        Window TestSelectionSurface(Action changed)
        {
            var draft=new HashSet<string>(settings.TestSelectedOnly ? (IEnumerable<string>)testSelection : strategies.Select(st=>st.Name),StringComparer.OrdinalIgnoreCase);
            var search=new TextBox { Tag="Поиск стратегии или метода",Margin=new Thickness(0,0,0,10) };
            System.Windows.Automation.AutomationProperties.SetName(search,"Поиск стратегии для проверки");
            var list=Stack();
            var scroll=(ScrollViewer)Scroll(list);
            var count=Text("",14,Muted);count.Margin=new Thickness(2,12,2,10);
            Window dialog=null;
            var apply=Button("Готово",()=>{
                if (draft.Count==0) return;
                bool all=draft.Count==strategies.Count;
                if (!all) {
                    testSelection.Clear(); foreach (string name in draft) testSelection.Add(name);
                    settings.TestStrategies=testSelection.ToArray();
                }
                settings.TestSelectedOnly=!all;
                Save(); dialog.Close(); changed();
            },true,false);
            var restore=Button("Мой список",delegate {},false,false);
            Action update=()=>{
                count.Text="Выбрано "+draft.Count+" из "+strategies.Count;
                apply.IsEnabled=draft.Count>0;
                restore.IsEnabled=!draft.SetEquals(testSelection);
            };
            Action render=()=>{
                list.Children.Clear(); update();
                foreach (var st in strategies.Where(s=>StrategyMatches(s,search.Text))) {
                    string name=st.Name,methods=StrategySubtitle(st,false);
                    var mark=new Border {Width=21,Height=21,CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(1),
                        VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,2,0)};
                    Action<bool> paint=on=>{
                        mark.BorderBrush=on ? Accent : Muted; mark.Background=on ? Accent : Brushes.Transparent;
                        mark.Child=on ? IconShape("M4 12 L9 17 L20 6",17,Tone("OnAccentBrush")) : null;
                    };
                    bool selectedRow=draft.Contains(name);
                    paint(selectedRow);
                    PickerRow row=null;
                    row=PickerCard(active=>StrategyIcon(false),name,methods,name+" · "+methods,selectedRow,()=>{
                        bool on=draft.Add(name);
                        if (!on) draft.Remove(name);
                        paint(on); row.Select(on,methods); update();
                    },true,mark);
                    list.Children.Add(row.Card);
                }
                if (list.Children.Count==0) list.Children.Add(Text("Стратегии не найдены.",15,Muted));
            };
            var allButton=Button("Выбрать все",()=>{ draft.UnionWith(strategies.Select(st=>st.Name)); render(); },false,false);
            var none=Button("Снять все",()=>{ draft.Clear(); render(); },false,false);
            restore.Click+=(s,e)=>{draft.Clear(); draft.UnionWith(testSelection);render();};
            var actionsBar=testSelection.Count>0 ? ButtonGrid(3,allButton,none,restore) : ButtonGrid(2,allButton,none);
            var head=Stack(search,actionsBar,count);
            var body=new DockPanel();
            DockPanel.SetDock(head,Dock.Top);body.Children.Add(head);body.Children.Add(scroll);
            search.TextChanged+=(s,e)=>{ render();scroll.ScrollToTop(); };render();
            dialog=Surface("Что проверить",body,ButtonGrid(2,Button("Отмена",()=>dialog.Close(),false,false),apply),true);
            return dialog;
        }
        public void PreviewSurface(string name)
        {
            if (!preview) throw new InvalidOperationException();
            UIElement content;
            if (name == "Updates") {
                var previous = settings.HostsReceipt; settings.HostsReceipt = new HostsReceipt();
                content = UpdateCard(); settings.HostsReceipt = previous;
            }
            else if (name=="Flowseal2") content=CommonStrategySettings();
            else if (name == "Guide") content = ReportCards("1. В мастере актуальность hosts и IPSet проверяется автоматически.\n\n2. Нажми «Обновить hosts и IPSet», если есть новые списки.\n\n3. Подтверди изменения hosts. Другие записи сохранятся.\n\n4. Перезапусти браузер и подключи Zapret.");
            else content=DiagnosticsCards(DiagnosticPreview());
            var dialog = name=="Strategy-Picker" ? EditorStrategyPicker(selected,st=>{}) :
                name=="Strategy-Packet" ? PacketPicker(Root,"YouTube / Google · QUIC","quic_initial_www_google_com.bin",null,false,file=>{}) :
                name=="Strategy-Details" ? ArgumentsSurface(selected) :
                name=="Strategy-YouTube" ? YoutubeSurface(Root,()=>{}) :
                name=="Routes-AddApp" || name=="Routes-Running" || name=="Routes-AppRule" ? PreviewAppEditor(name) :
                name=="VPN-Details" ? SubscriptionSurface(vpnProfiles.Sources.First()) : name=="VPN-Import" ? ImportSurface() : name=="VPN-Replace" ? ImportSurface(vpnProfiles.Sources.First()) : name=="Reset" ? ResetSurface() : name == "Dns" ? DnsSurface() : name == "TestSelection" ? TestSelectionSurface(delegate { }) : Surface(name == "Flowseal2" ? "Flowseal 2.0.0" : name == "Updates" ? "Hosts и IPSet — пример" : name == "Guide" ? "Как обновить hosts" : "Диагностика — пример", content, null);
            dialog.Show(); dialog.UpdateLayout();
            var visual = (FrameworkElement)dialog.Content;
            CheckPreviewLayout(name,visual);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)visual.ActualWidth, (int)visual.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "artifacts"); Directory.CreateDirectory(directory);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap)); using (var file = File.Create(Path.Combine(directory, name + ".png"))) encoder.Save(file);
            dialog.Close();
        }
    }
}
