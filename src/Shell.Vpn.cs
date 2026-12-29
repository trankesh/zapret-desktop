using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        enum SettingsTab { App, Zapret, Vpn }
        SettingsTab settingsTab;
        ScrollViewer settingsScroll;
        VpnProfiles vpnProfiles=new VpnProfiles();
        VpnCore vpn;
        string vpnError, vpnNotice;
        TextBlock vpnHome, vpnState, vpnScope;
        Image titleFlag,statusFlag;
        static DockPanel FlagLine(TextBlock caption,out Image flag)
        {
            var line=new DockPanel { HorizontalAlignment=HorizontalAlignment.Center,Margin=caption.Margin };
            caption.Margin=new Thickness(0);
            flag=new Image { Width=24,Height=17,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed };
            line.Children.Add(flag); line.Children.Add(caption);
            return line;
        }
        Button vpnAction, vpnTabButton;
        ComboBox vpnMode;
        bool vpnPicker;

        void LoadVpn()
        {
            vpn=new VpnCore(data);
            if (preview) return;
            try { vpnProfiles=VpnProfiles.Load(data); }
            catch (InvalidDataException ex) { vpnError=ex.Message; }
        }
        void UpdateVpn(Action<VpnProfiles> change,bool live=false)
        {
            if (vpnError!=null) throw new InvalidOperationException(vpnError);
            if (vpn.Engaged && !live) throw new InvalidOperationException("Сначала отключи VPN, чтобы изменить подключение.");
            var next=vpnProfiles.Copy();
            change(next);
            if (!preview) next.Save(data);
            vpnProfiles=next;
            RefreshVpn();
        }
        void RefreshVpn(bool? knownReady=null)
        {
            vpn.SelectProbe(vpnProfiles.GoogleProbe,vpnProfiles.HeadProbe);
            if (vpn.UnexpectedExit && !busy && !connectionChanging) {
                CancelVpnBackground(); vpn.StopChildren();
                vpnNotice=vpn.Locked ? "Туннель остановился. Kill Switch блокирует сеть. Нажми «Отключить», чтобы снять блокировку." : "Туннель остановился. Трафик больше не идёт через VPN.";
                AddLog(vpnNotice);
                if (!combinedSession || !engine.Running && Engine.ServiceState()!="Running") {
                    if (tray!=null) tray.ShowBalloonTip(5000,"VPN отключён",vpnNotice,System.Windows.Forms.ToolTipIcon.Warning);
                    if (Window.IsVisible && !SweepLocked) MessageBox.Show(Window,vpnNotice,"VPN",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            }
            var node=vpn.Running ? vpn.ActiveNode : vpnProfiles.Current;
            string display=node==null ? null : ServerName(node);
            string label=vpn.Running ? "VPN включён · "+(display ?? vpn.ActiveName) : vpn.Locked ? "Kill Switch · сеть заблокирована" : node==null ? "VPN · не выбран" : "VPN выключен · "+display;
            string delay=DelayCaption(node);
            if (delay!="") label+=" · "+delay;
            if (vpnHome!=null) {
                var flag=node==null ? null : ServerFlag(node);
                titleFlag.Source=WantZapret ? null : flag;
                statusFlag.Source=WantZapret && (!vpn.Locked || vpn.Running) ? flag : null;
                titleFlag.Visibility=titleFlag.Source==null ? Visibility.Collapsed : Visibility.Visible;
                statusFlag.Visibility=statusFlag.Source==null ? Visibility.Collapsed : Visibility.Visible;
                pickerTitle.Text=WantZapret ? (selected==null ? "Выбрать стратегию" : selected.Name) :
                    (node==null ? "Выбрать сервер" : display);
                vpnHome.Text=WantZapret || vpn.Locked && !vpn.Running ? label :
                    node==null ? "Сервер VPN не выбран" : node.Protocol+" · "+(vpn.Running ? "VPN включён" : "VPN выключен")+(delay=="" ? "" : " · "+delay);
                vpnHome.ToolTip=label;
                vpnHome.Foreground=vpn.Running ? Accent : Muted;
            }
            if (vpnState!=null) vpnState.Text=label;
            if (vpnScope!=null) vpnScope.Text=vpnProfiles.AllTraffic ? "VPN · весь трафик с исключениями" : "VPN · выбранные сайты и приложения";
            if (vpnMode!=null) vpnMode.IsEnabled=!busy && !vpn.Engaged;
            if (modeButtons!=null) modeButtons.IsEnabled=!busy && !vpn.Engaged && !engine.Running;
            if (killToggle!=null) killToggle.IsEnabled=!busy && !vpn.Engaged;
            if (vpnAction!=null) {
                vpnAction.IsEnabled=!busy && (vpn.Engaged || (knownReady ?? Ready) && node!=null);
                vpnAction.Content=vpn.Running ? "Отключить VPN" : vpn.Locked ? "Снять блокировку" : "Включить VPN";
            }
        }
        bool OfferVpnScope()
        {
            if (vpn.Engaged || !Ready || vpnProfiles.Current==null || vpnProfiles.AllTraffic || HasVpnRoutes()) return true;
            bool apply=false,sites=false;
            Window dialog=null;
            var panel=Stack(Text("Выбери, какие сайты и приложения будут использовать VPN.",16,Muted),
                new Border {Height=20},
                Card(Stack(Label("ВЫБОРОЧНО"),Text("На странице маршрутов отметь приложения, сервисы или домены правилом «Через VPN». Остальные сайты будут открываться как обычно.",15,null),
                    new Border {Height=16},Button("Выбрать маршруты",()=>{sites=true; dialog.Close();},false,false))),
                new Border {Height=12},
                Card(Stack(Label("ВЕСЬ ТРАФИК"),Text("VPN будет использоваться по умолчанию. Исключения и сайты с правилом Zapret сохранят свои маршруты.",15,null),
                    new Border {Height=16},Button("Применить и подключить",()=>{apply=true; dialog.Close();},true,false))));
            dialog=Surface("Что отправлять через VPN",panel,Button("Отмена",()=>dialog.Close(),false,false));
            dialog.ShowDialog();
            if (sites) Navigate("Routes");
            if (apply) UpdateVpn(p=>p.AllTraffic=true);
            return apply;
        }
        bool HasVpnRoutes()
        {
            var routes=new DomainRoutes(Root);
            return routes.HasVpn;
        }
        async Task StartVpn(CancellationToken token)
        {
            NeedBundle();
            await FinishVpnPreparation(token);
            CancelVpnBackground();
            var node=vpnProfiles.Current;
            if (node==null) throw new InvalidOperationException("Выбери сервер на главной вкладке VPN.");
            string routeRoot=Root;
            var routes=await Task.Run(()=>new DomainRoutes(routeRoot),token);
            token.ThrowIfCancellationRequested();
            if (!vpnProfiles.AllTraffic && !routes.HasVpn)
                throw new InvalidOperationException("Выбери приложение, сервис или домен в «Маршрутах» и задай «Через VPN». Для всего трафика смени режим в настройках VPN.");
            CancelLatency();
            await vpn.Start(node,routes,vpnProfiles.AllTraffic,vpnProfiles.KillSwitch,token,WantZapret);
            vpnNotice=null;
            AddLog("Туннель VPN запущен.");
        }
        void ShowSettings(SettingsTab tab)
        {
            if (currentPage=="Settings" && settingsTab==tab) { if (settingsScroll!=null) settingsScroll.ScrollToTop(); return; }
            lastSettingsSection=currentPage=="Settings" ? (int)settingsTab : -1;
            settingsTab=tab; Navigate("Settings");
        }
        UIElement SettingsPage()
        {
            var host=new DockPanel();
            int from=lastSettingsSection; lastSettingsSection=-1;
            var tabs=settingsSegments=Segments((int)settingsTab,Button("Приложение",()=>ShowSettings(SettingsTab.App),settingsTab==SettingsTab.App,false),
                Button("Zapret",()=>ShowSettings(SettingsTab.Zapret),settingsTab==SettingsTab.Zapret,false),
                Button("VPN",()=>ShowSettings(SettingsTab.Vpn),settingsTab==SettingsTab.Vpn,false));
            tabs.Margin=new Thickness(0,0,0,12); DockPanel.SetDock(tabs,Dock.Top); host.Children.Add(tabs);
            settingsScroll=(ScrollViewer)Scroll(settingsTab==SettingsTab.Vpn ? VpnSettings() : settingsTab==SettingsTab.App ? AppSettings() : ZapretSettings());
            host.Children.Add(settingsScroll);
            if (from>=0 && from!=(int)settingsTab) {
                if (Motion) SettleMark((Border)tabs.Children[1]);
                TabFade(settingsScroll);
            }
            return host;
        }

        UIElement VpnSettings()
        {
            if (vpnError!=null) return Card(Text(vpnError,15,Muted));
            var content=new StackPanel();
            if (!String.IsNullOrEmpty(vpnNotice)) { content.Children.Add(Note(vpnNotice,false)); Gap(content,12); }
            content.Children.Add(SourceCards()); Gap(content,14);
            if (!vpnProfiles.AllTraffic && vpnProfiles.Current!=null && Ready && !HasVpnRoutes() && !vpn.Engaged)
                content.Children.Add(new Border {Margin=new Thickness(0,0,0,14),Child=Note("Выбери сайты или приложения для VPN в «Маршрутах» или включи VPN для всего трафика ниже.",true)});
            content.Children.Add(AutomationPanel()); Gap(content,14);
            content.Children.Add(Card(Stack(ProbeMethod(),new Border {Height=18},ProbeSite()))); Gap(content,14);
            vpnState=Text("",16,null);
            var mode=vpnMode=new ComboBox { ItemsSource=new[]{"Сайты и приложения из маршрутов","Весь трафик, кроме исключений"},SelectedIndex=vpnProfiles.AllTraffic ? 1 : 0,
                Margin=new Thickness(0,10,0,10),IsEnabled=!vpn.Running };
            var hint=Text("",14,Muted);
            Action describe=()=>hint.Text=vpnProfiles.AllTraffic ? "Правила «Через Zapret» и «Напрямую» идут вне VPN. Локальная сеть остаётся доступной." :
                "В «Маршрутах» выбери «Через VPN» для приложения, сервиса или домена. Остальные подключения идут без VPN.";
            describe();
            mode.SelectionChanged+=(sender,e)=>{
                if ((mode.SelectedIndex==1)==vpnProfiles.AllTraffic) return;
                if (busy) { mode.SelectedIndex=vpnProfiles.AllTraffic ? 1 : 0; return; }
                try { UpdateVpn(p=>p.AllTraffic=mode.SelectedIndex==1); describe(); }
                catch (Exception ex) { mode.SelectedIndex=vpnProfiles.AllTraffic ? 1 : 0; MessageBox.Show(Window,ex.Message,"VPN"); }
            };
            vpnAction=Wide("Включить VPN",()=>{
                if (busy || !OfferVpnScope()) return;
                var ignored=Guard(async token=>{
                    if (vpn.Engaged) { CancelVpnBackground(); ClearCombinedSession(); await vpn.StopAsync(); }
                    else await StartVpn(token);
                    RedrawVpnSettings();
                },true);
            });
            var connectPanel=Stack(Label("ПОДКЛЮЧЕНИЕ"),vpnState,mode,hint,new Border {Height=12},
                Wide(vpn.Running ? "Сменить сервер" : "Выбрать сервер",()=>{ Navigate("Home"); OpenStrategySheet(); OpenVpnPicker(); }),vpnAction,
                Text("Туннель использует Cloudflare DNS по HTTPS. При смене сервера открытые соединения могут прерваться.",14,Muted));
            content.Children.Add(Card(connectPanel));
            Gap(content,14);
            var kill=killToggle=new CheckBox { IsChecked=vpnProfiles.KillSwitch };
            kill.Click+=(s,e)=>{
                try { UpdateVpn(p=>p.KillSwitch=kill.IsChecked==true); }
                catch (Exception ex) { kill.IsChecked=vpnProfiles.KillSwitch; MessageBox.Show(Window,ex.Message,"VPN"); }
            };
            content.Children.Add(Card(Stack(Label("ЗАЩИТА СОЕДИНЕНИЯ"),
                ToggleRow("Kill Switch","При сбое туннеля блокирует сеть на ПК до нажатия «Отключить» или выхода из приложения. Во время работы учитывает прямые маршруты. Может ограничить доступ к локальной сети.",kill),
                new Border {Height=12},Text("Встроены sing-box "+VpnCore.Version+" и Xray 26.11.9",14,Muted))));
            return content;
        }

        void AddSubscription()
        {
            if (busy) return;
            CancelVpnBackground();
            editingVpn=true;
            try {
                if (ImportSurface().ShowDialog()!=true) return;
            } finally { editingVpn=false; }
            if (!setupVisible) {
                if (currentPage=="Home" && !vpnPicker && strategySheet==null) Navigate("Home");
                else { RedrawVpnSettings(); PaintPicker(); }
            }
        }

        Window ImportSurface(VpnSubscription replace=null)
        {
            Window dialog=null;
            string action=replace==null ? "Добавить" : "Заменить";
            string bulk=null;
            bool waiting=false;
            var name=new TextBox { Tag="Название (необязательно)",MaxLength=80,Text=replace==null ? "" : replace.Name };
            var secret=new PasswordBox { MaxLength=8192,MinHeight=46,Tag="HTTPS-ссылка или ключ сервера" };
            System.Windows.Automation.AutomationProperties.SetName(secret,"Ссылка или ключ VPN");
            var device=DeviceSwitch(false);
            var formats=new ComboBox {ItemsSource=FormatNames,SelectedIndex=0};
            var destination=Text("",14,Accent); destination.Margin=new Thickness(0,9,0,0);
            var status=Text("",14,Color("#FFCD87")); status.Visibility=Visibility.Collapsed;
            status.Margin=new Thickness(0,0,0,12);
            var options=Card(Stack(Label("ПОДПИСКА"),DeviceOptions(device),new Border {Height=14},Label("ФОРМАТ ОТВЕТА"),formats));
            var confirm=Button(action,()=>{},true,false);
            var summary=OneLine("",15,Tone("OnTonalBrush"));
            var received=new Border {Padding=new Thickness(14,12,14,12),Child=summary,CornerRadius=new CornerRadius(12),
                Background=Tone("TonalBrush"),Visibility=Visibility.Collapsed};
            var clear=IconButton("M6 6 L18 18 M6 18 L18 6","Очистить",()=>{bulk=null; secret.Clear(); secret.Focus();});
            clear.Visibility=Visibility.Collapsed;
            var inputHost=new Grid(); inputHost.ColumnDefinitions.Add(new ColumnDefinition());
            inputHost.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});
            inputHost.Children.Add(secret); inputHost.Children.Add(received);
            var prompt=Text("Вставь ссылку или ключ",15,Muted); prompt.Margin=new Thickness(14,0,0,0);
            prompt.VerticalAlignment=VerticalAlignment.Center; prompt.IsHitTestVisible=false; inputHost.Children.Add(prompt);
            clear.Margin=new Thickness(6,0,0,0); Grid.SetColumn(clear,1); inputHost.Children.Add(clear);
            Action update=()=>{
                string input=bulk ?? secret.Password.Trim();
                prompt.Visibility=input=="" && !secret.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
                confirm.IsEnabled=input!="";
                clear.Visibility=input!="" ? Visibility.Visible : Visibility.Collapsed;
                secret.Visibility=bulk==null ? Visibility.Visible : Visibility.Collapsed;
                received.Visibility=bulk!=null ? Visibility.Visible : Visibility.Collapsed;
                if (bulk!=null) summary.Text="Профиль загружен · "+VpnTime.Bytes(System.Text.Encoding.UTF8.GetByteCount(bulk));
                bool online=true;
                destination.Visibility=Visibility.Collapsed;
                try {
                    string value=VpnImport.Unwrap(input);
                    online=value=="" || VpnImport.IsSubscription(value);
                    Uri address;
                    if (online && VpnImport.TryHttps(value,out address)) {
                        destination.Text="Сайт подписки · "+address.IdnHost+(address.IsDefaultPort ? "" : ":"+address.Port);
                        destination.Visibility=Visibility.Visible;
                    }
                } catch (InvalidDataException) { online=false; }
                catch (UriFormatException) { online=false; }
                options.Visibility=online ? Visibility.Visible : Visibility.Collapsed;
                status.Visibility=Visibility.Collapsed;
            };
            Action<string> fill=value=>{
                value=(value ?? "").Trim();
                if (value.Length>2097152) { status.Text="Выбери список не больше 2 МБ."; status.Visibility=Visibility.Visible; return; }
                bulk=value.Length>8192 || value.Contains("\n") || value.Contains("\r") ? value : null;
                secret.Password=bulk==null ? value : "";
                update();
            };
            secret.PasswordChanged+=(s,e)=>update();
            secret.IsKeyboardFocusedChanged+=(s,e)=>{ using (var value=secret.SecurePassword) prompt.Visibility=value.Length==0 && bulk==null && !secret.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed; };
            clear.Click+=(s,e)=>{ update(); secret.Focus(); };
            var wave=new WaveIndicator {IsIndeterminate=true,Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,12)};
            StackPanel panel=null;
            Func<Func<string>,Task> readQr=async decode=>{
                if (waiting) return;
                waiting=true; confirm.IsEnabled=false; panel.IsEnabled=false;
                status.Visibility=Visibility.Collapsed; wave.Visibility=Visibility.Visible;
                confirm.Content="Чтение QR…";
                try {
                    string value=await Task.Run(decode);
                    if (dialog.IsVisible) fill(value);
                } catch (InvalidDataException ex) { status.Text=ex.Message; status.Visibility=Visibility.Visible; }
                catch { status.Text="Не удалось прочитать QR-код. Подойдёт изображение PNG, JPG или BMP."; status.Visibility=Visibility.Visible; }
                finally {
                    waiting=false; panel.IsEnabled=true; confirm.Content=action;
                    confirm.IsEnabled=bulk!=null || secret.Password.Trim()!="";
                    wave.Visibility=Visibility.Collapsed;
                }
            };
            Action pasteText=async ()=>{
                if (waiting) return;
                try {
                    string value=Clipboard.GetText();
                    if (!String.IsNullOrWhiteSpace(value)) { fill(value); return; }
                    var bitmap=Clipboard.GetImage();
                    if (bitmap==null) { status.Text="Скопируй ссылку, ключ или изображение QR-кода."; status.Visibility=Visibility.Visible; return; }
                    if (!bitmap.IsFrozen) bitmap.Freeze();
                    await readQr(()=>VpnQr.Decode(bitmap));
                } catch { status.Text="Буфер обмена недоступен. Попробуй скопировать ещё раз."; status.Visibility=Visibility.Visible; }
            };
            DataObject.AddPastingHandler(secret,(s,e)=>{ e.CancelCommand(); pasteText(); });
            secret.PreviewKeyDown+=(s,e)=>{
                if (e.Key==System.Windows.Input.Key.V && System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control) {
                    e.Handled=true; pasteText();
                }
            };
            var paste=Button("Вставить",pasteText,false,false);
            var open=Button("Из файла",async ()=>{
                var choose=new Microsoft.Win32.OpenFileDialog { Title="Профиль VPN или QR-код",CheckFileExists=true,Multiselect=false,
                    Filter="Профили VPN и QR-коды|*.conf;*.txt;*.json;*.yaml;*.yml;*.ini;*.list;*.wg;*.png;*.jpg;*.jpeg;*.bmp|QR-коды|*.png;*.jpg;*.jpeg;*.bmp|Все файлы|*.*" };
                if (choose.ShowDialog(dialog)!=true) return;
                var file=choose.FileName;
                if (VpnQr.IsImage(file)) { await readQr(()=>VpnQr.ReadFile(file)); return; }
                try { fill(VpnImport.ReadLocalFile(file)); }
                catch (InvalidDataException ex) { status.Text=ex.Message; status.Visibility=Visibility.Visible; }
                catch { status.Text="Не удалось прочитать профиль. Выбери текстовый файл в UTF-8."; status.Visibility=Visibility.Visible; }
            },false,false);
            panel=Stack(Text(replace==null ? "Вставь ссылку, ключ или QR-код. Можно открыть профиль или картинку из файла." :
                "Вставь новую ссылку, ключ или файл. Старый список заменится только после успешной проверки.",16,Muted),
                new Border {Height=18},inputHost,destination,new Border {Height=10},ButtonGrid(2,paste,open),new Border {Height=12},name,
                new Border {Height=14},options,new Border{Height=14},
                Text("Ключи и подписки хранятся в зашифрованном виде для твоей учётной записи Windows.",14,Muted));
            var cancel=Button("Отмена",()=>{if (waiting && operation!=null) operation.Cancel(); else dialog.Close();},false,false);
            confirm.IsDefault=true;
            confirm.Click+=async (sender,e)=>{
                if (waiting || busy || preview) return;
                var input=bulk ?? secret.Password.Trim();
                if (input=="") return;
                bool success=false;
                waiting=true; status.Visibility=Visibility.Collapsed;
                panel.IsEnabled=false; confirm.IsEnabled=false;
                confirm.Content="Загрузка…"; wave.Visibility=Visibility.Visible;
                try {
                    await Guard(async token=>{
                        try {
                            await ImportSubscription(input,name.Text.Trim(),null,token,device.IsChecked==true,Formats[formats.SelectedIndex],replace);
                            success=true;
                        } catch (OperationCanceledException) { status.Text="Загрузка отменена. Список не изменился."; }
                        catch (InvalidDataException ex) { status.Text=ex.Message; }
                        catch { status.Text="Не удалось сохранить профиль. Проверь доступ к папке данных."; }
                    },false);
                } finally {
                    waiting=false; wave.Visibility=Visibility.Collapsed; panel.IsEnabled=true; confirm.Content=action; confirm.IsEnabled=true;
                }
                if (!dialog.IsVisible) return;
                if (success) dialog.DialogResult=true;
                else { status.Visibility=Visibility.Visible; status.BringIntoView(); }
            };
            dialog=Surface(replace==null ? "Добавить VPN" : "Заменить источник",panel,Stack(wave,status,ButtonGrid(2,cancel,confirm)));
            dialog.Closing+=(s,e)=>{ if (waiting && operation!=null) operation.Cancel(); };
            dialog.Closed+=(s,e)=>{ bulk=null; secret.Clear(); };
            dialog.PreviewKeyDown+=(s,e)=>{ if (e.Key==System.Windows.Input.Key.Escape) { if (waiting && operation!=null) operation.Cancel(); else dialog.Close(); e.Handled=true; } };
            if (preview && replace!=null) {
                fill("happ://add/https://feed.example/sub/key");
                if (!confirm.IsEnabled || destination.Text!="Сайт подписки · feed.example" || destination.Visibility!=Visibility.Visible || device.IsChecked==true)
                    throw new InvalidOperationException("Ошибка предпросмотра нового источника VPN.");
            }
            update(); return dialog;
        }

        void OpenVpnPicker()
        {
            if (vpnTabButton!=null) vpnTabButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

        internal void PreviewVpnTabReset() { if (preview) settingsTab=SettingsTab.App; }

        internal void PreviewVpnAutomation()
        {
            if (!preview) throw new InvalidOperationException();
            vpnProfiles.AutoSelect=true; vpnProfiles.PingOnLaunch=true; vpnProfiles.AutoRefresh=true;
            vpnProfiles.AllTraffic=true;
            settingsTab=SettingsTab.Vpn;
            Navigate("Settings"); Window.UpdateLayout();
            var content=(StackPanel)MouseScrolling.Body(settingsScroll);
            var options=(FrameworkElement)content.Children[2];
            settingsScroll.ScrollToVerticalOffset(options.TranslatePoint(new Point(),settingsScroll).Y);
            Window.UpdateLayout();
        }
        internal void PreviewProbeMethod()
        {
            if (!preview) throw new InvalidOperationException();
            var content=(StackPanel)MouseScrolling.Body(settingsScroll);
            var options=(Border)content.Children[4];
            var selector=(ComboBox)((StackPanel)((StackPanel)options.Child).Children[0]).Children[1];
            if (selector.SelectedIndex!=0 || !CheckThroughVpn || CheckMethod!="GET") throw new InvalidOperationException("GET не выбран по умолчанию.");
            foreach(var index in new[]{1,2,3,0}) {
                selector.SelectedIndex=index;
                if (CheckMethod!=new[]{"GET","HEAD","TCP","ICMP"}[index]) throw new InvalidOperationException("Не изменился метод пинга.");
            }
            var demo=vpnProfiles.Sources[0].Nodes;
            for (int i=0;i<demo.Count;i++) verifiedDelays[demo[i].Key]=new[]{39,62,74,98}[i];
            settingsScroll.ScrollToVerticalOffset(MouseScrolling.Offset(settingsScroll)+options.TranslatePoint(new Point(),settingsScroll).Y);
            Window.UpdateLayout();
        }

        void CheckLongServerList()
        {
            var panel=(DockPanel)strategySheet.Child;
            var header=(StackPanel)((Border)panel.Children[0]).Child;
            var controls=(StackPanel)((Grid)header.Children[header.Children.Count-1]).Children[0];
            var search=(TextBox)controls.Children[1];
            var list=(StackPanel)MouseScrolling.Body((ScrollViewer)panel.Children[1]);
            Func<int> visible=()=>list.Children.OfType<Border>().Count(row=>row.Child is Grid);
            var original=vpnProfiles;
            try {
                var many=VpnImport.Parse(String.Join("\n",Enumerable.Range(1,1000).Select(i=>"trojan://demo@s"+i+".example:443#FI-"+i)),"Локальный тест",null);
                vpnProfiles=new VpnProfiles(); vpnProfiles.Sources.Add(many); vpnProfiles.Selected=many.Nodes[0].Key;
                vpnProfiles.Favorites.Add(many.Nodes[999].Key);
                search.Text="Finland";
                if (visible()!=60) throw new InvalidOperationException("Список VPN не ограничил число видимых серверов.");
                search.Text="fi-1000";
                if (visible()!=1) throw new InvalidOperationException("Сервер в конце списка не найден.");
                showFavorites=true;
                search.Text="Локальный тест";
                if (visible()!=1) throw new InvalidOperationException("Неверная фильтрация избранных серверов.");
            } finally { vpnProfiles=original; showFavorites=false; search.Clear(); }
        }

        internal void PreviewServerHover()
        {
            if (!preview || !vpnPicker) throw new InvalidOperationException();
            var root=(DockPanel)strategySheet.Child;
            var list=(StackPanel)MouseScrolling.Body((ScrollViewer)root.Children[1]);
            var card=list.Children.OfType<Border>().First(row=>row.Child is Grid);
            var wrapper=(Grid)card.Child;
            var tint=(Border)wrapper.Children[0];
            card.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){ RoutedEvent=UIElement.MouseEnterEvent });
            if (tint.Opacity<=0 || tint.IsHitTestVisible || Math.Abs(tint.ActualWidth-card.ActualWidth)>1 ||
                Math.Abs(tint.ActualHeight-card.ActualHeight)>1 || wrapper.Children.OfType<Button>().Count()!=2)
                throw new InvalidOperationException("Подсветка строки сервера не закрывает всю карточку.");
        }

        internal void PreviewLatency()
        {
            if (!preview || !vpnPicker || vpnProfiles.Sources.Count==0) throw new InvalidOperationException();
            var nodes=vpnProfiles.Sources[0].Nodes;
            totalMeasurements=nodes.Count; measured=2;
            latencyCheck=new CancellationTokenSource();
            waitingDelays=new System.Collections.Generic.HashSet<string>(nodes.Skip(2).Select(n=>n.Key));
            try {
                PaintPicker();
                if (visibleDelays[nodes[0].Key].Text!="39 мс" || visibleDelays[nodes[2].Key].Text!="…" || measurementWave.Value!=50)
                    throw new InvalidOperationException("Ошибка промежуточного отображения пинга.");
            } finally { latencyCheck.Dispose(); latencyCheck=null; waitingDelays=null; }
        }

        internal void PreviewSwitch()
        {
            if (!preview || !vpnPicker || vpnProfiles.Sources.Count==0) throw new InvalidOperationException();
            PreviewStrategyHeaderHitTest();
            CheckLongServerList();
            var source=vpnProfiles.Sources[0];
            switchingKey=source.Nodes[1].Key;
            pickerNotice="Проверяем новый сервер…"; PaintPicker();
            switchingKey=null; pickerNotice=null;
        }
        internal void PreviewVpnSession()
        {
            if (!preview || vpnProfiles.Current==null) throw new InvalidOperationException();
            PreviewActiveButton(); ShowConnectionState(false,true,false);
            sessionDuration.Text="01:12:07";
            vpnHome.Text=vpnProfiles.Current.Protocol+" · VPN включён · 39 мс"; vpnHome.Foreground=Accent;
            connect.Foreground=Accent;
            if (!sessionDuration.IsVisible || connectWave.Visibility!=Visibility.Visible)
                throw new InvalidOperationException("Пропал индикатор времени подключения VPN.");
        }
        internal void PreviewVpnInteractions()
        {
            if (!preview || vpnProfiles.Current==null || settingsTab!=SettingsTab.Vpn) throw new InvalidOperationException();
            var menu=new System.Windows.Forms.ToolStripMenuItem();
            try {
                BuildServerTray(menu); BuildServerTray(menu);
                if (menu.DropDownItems.Count!=3 || !((System.Windows.Forms.ToolStripMenuItem)menu.DropDownItems[0]).Checked)
                    throw new InvalidOperationException("Не выбран активный сервер в трее.");
            } finally { menu.Dispose(); }
            var panel=(DockPanel)Find<ContentControl>("Page").Content;
            var tabs=(Grid)panel.Children[0];
            SetSegment(tabs,1); SetSegment(tabs,2);
            var active=tabs.Children.OfType<Button>().Last();
            Respond(active,true); Respond(active,false);
            if ((int)tabs.Tag!=2 || active.FontWeight!=FontWeights.SemiBold)
                throw new InvalidOperationException("Некорректное выделение раздела VPN.");
        }

        public void PreviewVpn(bool picker)
        {
            if (!preview) throw new InvalidOperationException();
            if (!picker) { settingsTab=SettingsTab.Vpn; Navigate("Settings"); return; }
            var demo=VpnImport.Parse("trojan://demo@fi.example:443#FI\nhy2://demo@de.example:443#Германия\ntrojan://demo@nl.example:443#Нидерланды\nss://YWVzLTEyOC1nY206ZGVtbw==@fr.example:443#Франция","Север","https://subscription.example/demo");
            demo.Updated="14.12.2026 12:05"; demo.RefreshHours=6;
            demo.Stats("upload=2147483648; download=36077725286; total=107374182400; expire=1830297600");
            vpnProfiles.Favorites.Add(demo.Nodes[0].Key);
            demo.Announcement="Подписка активна. Доступны все регионы.";
            vpnProfiles.Sources.Add(demo); vpnProfiles.Selected=demo.Nodes[0].Key;
            verifiedDelays[demo.Nodes[0].Key]=39; verifiedDelays[demo.Nodes[1].Key]=62;
            verifiedDelays[demo.Nodes[2].Key]=74; verifiedDelays[demo.Nodes[3].Key]=98;
            settingsTab=SettingsTab.App;
            Navigate("Home"); Window.UpdateLayout(); OpenStrategySheet(); OpenVpnPicker();
        }
    }
}
