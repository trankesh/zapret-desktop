using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        Grid modeButtons;
        CheckBox killToggle;
        string ChosenMode { get { return settings.ConnectionMode ?? (vpnProfiles.Current==null ? "Zapret" : "Both"); } }
        bool WantVpn { get { return ChosenMode!="Zapret"; } }
        bool WantZapret { get { return ChosenMode!="Vpn"; } }
        Border ConnectionModes(Action changed)
        {
            var track=modeButtons=new Grid { Height=40 };
            var offset=new TranslateTransform();
            var highlight=new Border { Background=(Brush)Window.FindResource("TonalBrush"),CornerRadius=new CornerRadius(12),
                HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false,RenderTransform=offset };
            Grid.SetColumnSpan(highlight,3); track.Children.Add(highlight);
            Action<RadioButton,bool> move=(choice,animate)=>{
                if (choice.ActualWidth<=0) return;
                double end=choice.TranslatePoint(new Point(),track).X;
                highlight.Width=choice.ActualWidth;
                MarkTab(highlight,end,animate && Motion);
            };
            Action<string,string,string,string> segment=(value,label,hint,icon)=>{
                var button=new RadioButton { Name=value,Content=label,Tag=Geometry.Parse(icon),ToolTip=hint,IsChecked=ChosenMode==value,
                    Style=(Style)Window.FindResource("ConnectionSegment") };
                System.Windows.Automation.AutomationProperties.SetName(button,hint);
                Grid.SetColumn(button,track.ColumnDefinitions.Count);
                track.ColumnDefinitions.Add(new ColumnDefinition());
                track.Children.Add(button);
                button.SizeChanged+=(s,e)=>{ if (button.IsChecked==true) move(button,false); };
                button.Checked+=(s,e)=>{
                    if (ChosenMode==value) return;
                    string previous=settings.ConnectionMode;
                    settings.ConnectionMode=value;
                    try { Save(); }
                    catch (Exception error) {
                        settings.ConnectionMode=previous;
                        track.Children.OfType<RadioButton>().First(b=>b.Name==ChosenMode).IsChecked=true;
                        MessageBox.Show(Window,error.Message,"Zapret"); return;
                    }
                    move(button,true); changed(); RefreshStatus();
                };
            };
            segment("Zapret","Zapret","Только Zapret",ZapretGlyph);
            segment("Vpn","VPN","Только VPN","M12 2 L20 5 V11 Q20 18 12 22 Q4 18 4 11 V5 Z M9 12 L11 14 L15.5 9.5");
            segment("Both","Вместе","Zapret и VPN","M12 3 L22 8 L12 13 L2 8 Z M2 12 L12 17 L22 12 M2 16 L12 21 L22 16");
            return new Border { Width=330,Padding=new Thickness(4),CornerRadius=new CornerRadius(15),
                Background=(Brush)Window.FindResource("ContainerBrush"),Child=track,HorizontalAlignment=HorizontalAlignment.Center };
        }
        internal void PreviewMode(string mode)
        {
            if (!preview) throw new InvalidOperationException();
            var page=homeRoot;
            var position=connect.TranslatePoint(new Point(),Window);
            var buttons=modeButtons.Children.OfType<RadioButton>().ToArray();
            buttons.Single(b=>b.Name==mode).IsChecked=true;
            Window.UpdateLayout();
            if (ChosenMode!=mode || buttons.Count(b=>b.IsChecked==true)!=1 || page!=homeRoot ||
                (connect.TranslatePoint(new Point(),Window)-position).Length>1 ||
                gameToggle.IsVisible!=WantZapret || !WantZapret && pickerTitle.Text!=ServerName(vpnProfiles.Current) ||
                !(WantZapret ? statusFlag : titleFlag).IsVisible || (WantZapret ? titleFlag : statusFlag).IsVisible ||
                ServerName(vpnProfiles.Current)!="Финляндия")
                throw new InvalidOperationException("Ошибка при смене режима подключения: "+mode);
        }

        static readonly Dictionary<string,BitmapImage> FlagsCache=new Dictionary<string,BitmapImage>();
        internal static string Country(string name)
        {
            var flag=Regex.Match(name,@"(?:\uD83C[\uDDE6-\uDDFF]){2}");
            if (flag.Success) return new string(new[]{(char)('A'+flag.Value[1]-0xDDE6),(char)('A'+flag.Value[3]-0xDDE6)});
            var code=Regex.Match(name.Trim(),@"^(?:\[|\()?([A-Z]{2})(?:\b|[_0-9])");
            if (code.Success) return code.Groups[1].Value=="UK" ? "GB" : code.Groups[1].Value;
            foreach (var pair in Regions.Value)
                if (name.IndexOf(pair.Key,StringComparison.OrdinalIgnoreCase)>=0) return pair.Value;
            return "";
        }
        static readonly Lazy<KeyValuePair<string,string>[]> Regions=new Lazy<KeyValuePair<string,string>[]>(()=>{
            var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures)) {
                try {
                    var r=new RegionInfo(culture.Name);
                    names[r.DisplayName]=names[r.EnglishName]=r.TwoLetterISORegionName;
                } catch (ArgumentException) {}
            }
            names["Нидерланды"]="NL"; names["Германия"]="DE"; names["Финляндия"]="FI";
            return names.OrderByDescending(x=>x.Key.Length).ToArray();
        });
        // Labels are immutable for the life of a node. A weak cache avoids scanning
        // every region on each keystroke or retaining names after a subscription is removed.
        sealed class ServerLabel
        {
            internal readonly string Name,Code,Search;
            internal ServerLabel(VpnNode node)
            {
                string name=Regex.Replace(node.Name,@"(?:\uD83C[\uDDE6-\uDDFF]){2}","").Trim();
                string code=node.CountryCode ?? Country(node.Name);
                Code=code=="UK" ? "GB" : code;
                string country="",english="";
                if (Code.Length==2) {
                    try {
                        var region=new RegionInfo(Code);
                        country=Code=="FI" ? "Финляндия" : region.DisplayName;
                        english=region.EnglishName;
                    } catch (ArgumentException) { country=Code; }
                }
                bool shorthand=name=="" || name.Trim('[',']','(',')').Equals(code,StringComparison.OrdinalIgnoreCase);
                Name=shorthand && country!="" ? country : name=="" ? node.Name : name;
                Search=String.Join(" ",node.Name,Code,country,english,node.Protocol);
            }
        }
        static readonly ConditionalWeakTable<VpnNode,ServerLabel> Labels=new ConditionalWeakTable<VpnNode,ServerLabel>();
        static ServerLabel LabelFor(VpnNode node) { return Labels.GetValue(node,n=>new ServerLabel(n)); }
        static string ServerName(VpnNode node) { return LabelFor(node).Name; }
        static BitmapImage ServerFlag(VpnNode node)
        {
            string code=LabelFor(node).Code;
            if (code=="") return null;
            BitmapImage image;
            if (!FlagsCache.TryGetValue(code,out image)) {
                using (var stream=typeof(Shell).Assembly.GetManifestResourceStream("Vpn.flags.zip"))
                using (var zip=new ZipArchive(stream,ZipArchiveMode.Read)) {
                    var entry=zip.GetEntry(code.ToLowerInvariant()+".png");
                    if (entry!=null) using (var input=entry.Open()) using (var bytes=new MemoryStream()) {
                        input.CopyTo(bytes); bytes.Position=0;
                        image=new BitmapImage(); image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad;
                        image.StreamSource=bytes; image.EndInit(); image.Freeze();
                    }
                }
                FlagsCache[code]=image;
            }
            return image;
        }
        readonly Dictionary<string,int> latencies=new Dictionary<string,int>();
        CancellationTokenSource latencyCheck;
        void CancelLatency()
        {
            if (flushDelays!=null) flushDelays();
            var source=latencyCheck; latencyCheck=null; waitingDelays=null; flushDelays=null;
            if (source!=null) source.Cancel();
        }

        void ShowDelay(TextBlock ping,int ms,bool verify,bool waiting)
        {
            ping.Text=waiting ? "…" : ms==0 ? "—" : ms<0 ? "н/д" : ms+" мс";
            ping.Foreground=!waiting && ms>0 ? Tone("OnTonalBrush") : Muted;
            ping.ToolTip=waiting ? "Проверка идёт" : ms>0 ? verify ? CheckMethod+" через сервер · "+CheckHost : "Отклик сервера по "+CheckMethod :
                ms==0 ? "Пинг ещё не измерен" : "Нет ответа";
        }

        void TintPicker(Border tint,bool over)
        {
            double start=tint.Opacity;
            tint.Play(UIElement.OpacityProperty,null);
            tint.Opacity=over ? .085 : 0;
            if (Motion) tint.Play(UIElement.OpacityProperty,Glide(start,tint.Opacity,over ? 85 : 130,false));
        }

        int serverLimit=60;
        bool showFavorites;
        string serverFilter;
        int LatencyOrder(VpnNode node)
        {
            int value;
            return !DisplayDelays.TryGetValue(node.Key,out value) ? Int32.MaxValue-1 : value<0 ? Int32.MaxValue : value;
        }

        void RenderServers(StackPanel list,string search,TextBlock title,Action render)
        {
            visibleDelays.Clear();
            var selectedNode=vpn.Running ? vpn.ActiveNode : vpnProfiles.Current;
            title.Text=selectedNode==null ? "Выбери сервер" : ServerName(selectedNode);
            title.ToolTip=vpn.Running ? "Нажми на сервер для переключения" : WantVpn ? "Для следующего подключения" : "Выбран режим «Zapret»";
            var sources=vpnProfiles.Sources;
            if (sources.Count==0) {
                list.Children.Add(Text("Добавь подписку или ключ, чтобы здесь появились серверы.",15,Muted)); Gap(list,12);
                list.Children.Add(Button("Добавить VPN",()=>ShowSettings(SettingsTab.Vpn),true,false)); return;
            }
            if (sources.Count<2 || !sources.Any(s=>s.Nodes[0].Key==serverFilter)) serverFilter=null;
            var filterItems=new List<string>{"Все серверы","Избранные"};
            if (sources.Count>1) filterItems.AddRange(sources.Select(s=>s.Name));
            int current=serverFilter==null ? 0 : sources.FindIndex(s=>s.Nodes[0].Key==serverFilter)+2;
            var filter=new ComboBox {ItemsSource=filterItems,SelectedIndex=showFavorites ? 1 : current,MinHeight=40,ToolTip="Фильтр серверов"};
            System.Windows.Automation.AutomationProperties.SetName(filter,"Показать серверы");
            filter.SelectionChanged+=(s,e)=>{
                if (filter.SelectedIndex<0) return;
                showFavorites=filter.SelectedIndex==1;
                serverFilter=filter.SelectedIndex>=2 && filter.SelectedIndex-2<sources.Count ? sources[filter.SelectedIndex-2].Nodes[0].Key : null;
                serverLimit=60; pickerNotice=null; render();
            };
            var subscriptions=Button("Подписки",()=>ShowSettings(SettingsTab.Vpn),false,false);
            list.Children.Add(PickerTools(filter,subscriptions)); Gap(list,8);
            var favorites=new HashSet<string>(vpnProfiles.Favorites);
            var query=(search ?? "").Trim();
            var nodes=sources.Where(s=>serverFilter==null || s.Nodes[0].Key==serverFilter)
                .SelectMany(s=>s.Nodes.Select(n=>new { Node=n,Source=s.Name }))
                .Where(x=>!showFavorites || favorites.Contains(x.Node.Key))
                .Where(x=>query=="" || LabelFor(x.Node).Search.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
                    x.Source.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)
                .OrderBy(x=>LatencyOrder(x.Node)).ToArray();
            var items=nodes.Select(x=>x.Node).ToArray();
            bool measuring=latencyCheck!=null;
            bool verify=CheckThroughVpn;
            var check=Button(measuring ? "Остановить" : "Замерить пинг",()=>{},false,false);
            check.ToolTip=verify ? CheckMethod+" через каждый сервер до "+CheckHost :
                "Быстрый замер по "+CheckMethod+". Для проверки ключа выбери via Proxy GET в настройках VPN.";
            check.IsEnabled=!busy && (measuring || (!vpn.Locked || vpn.Running) && nodes.Length>0);
            check.Click+=async (sender,e)=>{
                if (busy) return;
                if (latencyCheck!=null) {
                    CancelLatency(); pickerNotice="Остановлено · проверено "+measured+" из "+totalMeasurements;
                    RefreshVpn(); PaintPicker(); return;
                }
                CancelVpnBackground();
                await MeasureServers(items,null,CancellationToken.None);
            };
            var fastest=Button("Самый быстрый",()=>{},false,false);
            fastest.ToolTip=verify ? "Проверить показанные серверы по HTTPS и выбрать самый быстрый. Открытые соединения могут прерваться." :
                "Замерить задержку и выбрать самый быстрый из показанных серверов";
            fastest.Style=(Style)Window.FindResource("Tonal");
            fastest.IsEnabled=!busy && (!vpn.Locked || vpn.Running) && !measuring && nodes.Length>0;
            fastest.Click+=async (s,e)=>{
                if (busy || vpn.Locked && !vpn.Running || latencyCheck!=null) return;
                CancelVpnBackground(); await MeasureServers(items,items,CancellationToken.None);
            };
            list.Children.Add(ButtonGrid(2,check,fastest));
            measurementWave=null;
            if (measuring) {
                var progress=new DockPanel {Margin=new Thickness(1,4,1,4)};
                measurementText=Text(measured+" / "+totalMeasurements,13,Muted);
                measurementText.VerticalAlignment=VerticalAlignment.Center;
                measurementText.Margin=new Thickness(10,0,0,0);
                DockPanel.SetDock(measurementText,Dock.Right);
                progress.Children.Add(measurementText);
                measurementWave=new WaveIndicator {Maximum=100,Value=100.0*measured/Math.Max(totalMeasurements,1)};
                System.Windows.Automation.AutomationProperties.SetName(measurementWave,"Проверка серверов VPN");
                progress.Children.Add(measurementWave);
                list.Children.Add(progress);
            } else {
                string hint=pickerNotice ?? (DisplayDelays.Count>0 && (!vpn.Running || vpnProfiles.ProxyPing) ? "" :
                    verify ? CheckMethod+" через VPN · "+CheckHost : "Задержка до сервера · "+CheckMethod);
                measurementText=null;
                if (hint=="") Gap(list,12);
                else {
                    measurementText=Text(hint,13,Muted); measurementText.Margin=new Thickness(3,6,3,7);
                    list.Children.Add(measurementText);
                }
            }
            foreach (var row in nodes.Take(serverLimit)) {
                var item=row.Node;
                bool selectedRow=selectedNode!=null && selectedNode.Key==item.Key && (!vpn.Running || selectedNode.SameSettings(item.Outbound));
                int ms;
                if (!DisplayDelays.TryGetValue(item.Key,out ms)) ms=0;
                var flag=ServerFlag(item);
                Func<bool,FrameworkElement> icon=null;
                if (flag!=null) icon=active=>new Image {Source=flag,Width=25,Height=19,Stretch=Stretch.Uniform};
                var ping=Text("",13,Muted);
                ping.VerticalAlignment=VerticalAlignment.Center; ping.Margin=new Thickness(6,0,0,0);
                ShowDelay(ping,ms,verify,waitingDelays!=null && waitingDelays.Contains(item.Key));
                visibleDelays[item.Key]=ping;
                FrameworkElement status=ping;
                if (item.Key==switchingKey) {
                    status=new WaveIndicator { Circular=true,IsIndeterminate=true,Width=32,Height=32,Margin=new Thickness(6,0,0,0) };
                    System.Windows.Automation.AutomationProperties.SetName(status,"Идёт проверка сервера");
                }
                string detail=item.Key==switchingKey ? "Проверяем связь…" :
                    (selectedRow ? (vpn.Running ? "Активен · " : "Выбран · ") : "")+item.Protocol+(sources.Count>1 ? " · "+row.Source : "");
                string tip=ServerName(item)+" · "+item.Protocol+" · "+row.Source+
                    (vpn.Running ? "\nПри смене сервера открытые соединения могут прерваться." : "");
                var card=PickerCard(icon,ServerName(item),detail,tip,selectedRow,
                    ()=>{var ignored=SelectVpnServer(item);},!busy && (!vpn.Locked || vpn.Running),status,favorites.Contains(item.Key),on=>{
                        UpdateVpn(p=>{ p.Favorites.Remove(item.Key); if (on) p.Favorites.Add(item.Key); },true);
                        if (showFavorites) PaintPicker();
                    });
                list.Children.Add(card.Card);
            }
            if (nodes.Length==0) list.Children.Add(Text(showFavorites && search=="" ? "Нажми звёздочку рядом с сервером, чтобы добавить его сюда." : "Серверы не найдены",14,Muted));
            if (nodes.Length>serverLimit) list.Children.Add(Button("Показать ещё · "+(nodes.Length-serverLimit),()=>{ serverLimit+=60; render(); },false,false));
        }
    }

    internal static class ServerLatency
    {
        // Only measure the advertised endpoint. Never probe LAN or loopback from a subscription.
        internal static bool Public(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address=address.MapToIPv4();
            var b=address.GetAddressBytes();
            if (b.Length==16) return (b[0]&0xe0)==0x20 && !address.IsIPv6Teredo &&
                !(b[0]==0x20 && (b[1]==0x02 || b[1]==0x01 && b[2]==0x0d && b[3]==0xb8));
            return b[0]!=0 && b[0]!=10 && b[0]!=127 && b[0]<224 && !(b[0]==169 && b[1]==254) &&
                !(b[0]==172 && b[1]>=16 && b[1]<32) && !(b[0]==192 && (b[1]==168 || b[1]==0 && (b[2]==0 || b[2]==2))) &&
                !(b[0]==100 && b[1]>=64 && b[1]<=127) && !(b[0]==198 && (b[1]==18 || b[1]==19 || b[1]==51 && b[2]==100)) &&
                !(b[0]==203 && b[1]==0 && b[2]==113);
        }
        static async Task<bool> Within(Task task,int milliseconds,CancellationToken token)
        {
            // The .NET Framework has no cancellable DNS or TCP overload. Observe
            // late failures even when a short UI timeout wins the race.
            using (var budget=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                if (await Task.WhenAny(task,Task.Delay(milliseconds,budget.Token)).ConfigureAwait(false)==task) {
                    budget.Cancel();
                    return true;
                }
                var ignored=task.ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
                return false;
            }
        }
        internal static async Task<int> Measure(VpnNode node,CancellationToken token,bool icmp)
        {
            try {
                string host=node.Outbound["server"].ToString().TrimEnd('.');
                token.ThrowIfCancellationRequested();
                if (host.EndsWith(".local",StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase) ||
                    (!host.Contains(".") && !host.Contains(":"))) return -1;
                IPAddress literal;
                var lookup=IPAddress.TryParse(host,out literal) ? Task.FromResult(new[]{literal}) : Dns.GetHostAddressesAsync(host);
                if (!await Within(lookup,3000,token).ConfigureAwait(false)) return -1;
                var addresses=(await lookup.ConfigureAwait(false)).Where(Public).OrderBy(a=>a.AddressFamily==AddressFamily.InterNetwork ? 0 : 1);
                foreach (var address in addresses.Take(2)) {
                    token.ThrowIfCancellationRequested();
                    try {
                        if (icmp) {
                            using (var ping=new Ping()) {
                                var response=ping.SendPingAsync(address,2000);
                                if (!await Within(response,2100,token).ConfigureAwait(false)) continue;
                                var result=await response.ConfigureAwait(false);
                                if (result.Status==IPStatus.Success) return Math.Max(1,(int)result.RoundtripTime);
                            }
                        } else using (var tcp=new TcpClient(address.AddressFamily)) {
                            var watch=Stopwatch.StartNew();
                            var connect=tcp.ConnectAsync(address,Convert.ToInt32(node.Outbound["server_port"]));
                            if (await Within(connect,2400,token).ConfigureAwait(false)) {
                                await connect.ConfigureAwait(false); return Math.Max(1,(int)watch.ElapsedMilliseconds);
                            }
                        }
                    } catch (SocketException) {} catch (PingException) {}
                }
            } catch (SocketException) {} catch (ArgumentException) {} catch (InvalidOperationException) {}
            return -1;
        }
    }
}
