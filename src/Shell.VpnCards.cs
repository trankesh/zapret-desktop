using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        const string RefreshGlyph="M20 5 V11 H14 M20 11 A8 8 0 1 0 19 16";
        const string ShieldGlyph="M12 2 L20 5 V11 Q20 18 12 22 Q4 18 4 11 V5 Z M9 12 L11 14 L15.5 9.5";
        const string PlusGlyph="M12 4 V20 M4 12 H20";

        Brush Tone(string key) { return (Brush)Window.FindResource(key); }
        TextBlock OneLine(string text,double size,Brush ink)
        {
            var t=Text(text,size,ink);
            t.TextWrapping=TextWrapping.NoWrap; t.TextTrimming=TextTrimming.CharacterEllipsis;
            t.ToolTip=text; return t;
        }
        Viewbox IconShape(string path,double size,Brush stroke,bool fill=false)
        {
            var canvas=new Canvas {Width=24,Height=24};
            canvas.Children.Add(new System.Windows.Shapes.Path {
                Data=Geometry.Parse(path),Stroke=stroke,StrokeLineJoin=PenLineJoin.Round,StrokeThickness=1.85,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Fill=fill ? stroke : null
            });
            return new Viewbox {Width=size,Height=size,Child=canvas,VerticalAlignment=VerticalAlignment.Center};
        }
        Button IconButton(string path,string label,Action action,bool selected=false)
        {
            var b=Button("",action,false,false);
            b.Width=b.Height=44; b.Margin=new Thickness(0); b.Padding=new Thickness(0);
            b.Background=Brushes.Transparent; b.ToolTip=label;
            b.Content=IconShape(path,21,selected ? Accent : Muted,selected);
            AutomationProperties.SetName(b,label);
            return b;
        }
        Border Note(string message,bool warning)
        {
            var row=new DockPanel();
            var icon=IconShape(warning ? "M12 3 L22 21 H2 Z M12 9 V14 M12 17 V17.4" : "M12 2 A10 10 0 1 1 11.99 2 M12 11 V17 M12 7 V7.5",19,warning ? Color("#FFCD87") : Tone("OnTonalBrush"));
            icon.Margin=new Thickness(0,0,10,0); row.Children.Add(icon);
            row.Children.Add(Text(message,14,warning ? Color("#FFDEA4") : Tone("OnTonalBrush")));
            return new Border { Background=warning ? Color("#412F19") : Tone("TonalBrush"),CornerRadius=new CornerRadius(14),
                Padding=new Thickness(14,12,14,12),Child=row };
        }
        Border SectionCard(string heading,params UIElement[] rows)
        {
            var box=Stack(Label(heading));
            for (int i=0;i<rows.Length;i++) {
                if (i>0) box.Children.Add(new Border {Height=1,Background=Tone("OutlineBrush"),Opacity=.47,Margin=new Thickness(0,14,0,14)});
                box.Children.Add(rows[i]);
            }
            return Card(box);
        }
        UIElement VpnPreference(string name,string hint,Func<VpnProfiles,bool> read,Action<VpnProfiles,bool> write)
        {
            var toggle=new CheckBox { IsChecked=read(vpnProfiles) };
            toggle.Click+=(s,e)=>{
                if (busy) { toggle.IsChecked=read(vpnProfiles); return; }
                try {
                    CancelVpnBackground();
                    UpdateVpn(p=>write(p,toggle.IsChecked==true),true);
                    nextSubscriptionTick=0;
                } catch { toggle.IsChecked=read(vpnProfiles); MessageBox.Show(Window,"Не удалось сохранить настройку VPN.","VPN"); }
            };
            return ToggleRow(name,hint,toggle);
        }

        UIElement ProbeMethod()
        {
            var names=new[]{"via Proxy GET","via Proxy HEAD","TCP","ICMP"};
            var notes=new[]{
                "Рекомендуем. Открывает проверочный адрес через каждый ключ. Время включает установку соединения, TLS и ответ сайта.",
                "Запрашивает только заголовки через каждый ключ. Сайт должен поддерживать HEAD.",
                "Замеряет время открытия TCP-порта. Ключ не проверяется. Для серверов на UDP выбери GET.",
                "Проверяет отклик адреса без ключа. Некоторые серверы блокируют ICMP."
            };
            var selector=new ComboBox {ItemsSource=names,SelectedIndex=(int)vpnProfiles.PingMethod};
            AutomationProperties.SetName(selector,"Тип пинга");
            var help=Text("",14,Muted);
            Action describe=()=>help.Text=notes[(int)vpnProfiles.PingMethod]+(vpnProfiles.ProxyPing ? "" :
                " Во время работы VPN и при смене сервера используется GET через прокси.");
            describe();
            selector.SelectionChanged+=(s,e)=>{
                if (selector.SelectedIndex<0 || selector.SelectedIndex==(int)vpnProfiles.PingMethod) return;
                if (busy) { selector.SelectedIndex=(int)vpnProfiles.PingMethod; return; }
                try {
                    CancelVpnBackground();
                    UpdateVpn(p=>p.PingMethod=(VpnPingMethod)selector.SelectedIndex,true);
                    latencies.Clear(); verifiedDelays.Clear(); vpnHealth.Reset();
                    pickerNotice=null; describe(); RefreshVpn(); PaintPicker();
                } catch {
                    selector.SelectedIndex=(int)vpnProfiles.PingMethod;
                    MessageBox.Show(Window,"Не удалось сохранить тип пинга.","VPN");
                }
            };
            return Stack(Label("ТИП ПИНГА"),selector,new Border {Height=9},help);
        }

        UIElement ProbeSite()
        {
            var site=new ComboBox { ItemsSource=new[]{"Cloudflare · cp.cloudflare.com","Google · www.gstatic.com"},
                SelectedIndex=vpnProfiles.GoogleProbe ? 1 : 0 };
            AutomationProperties.SetName(site,"Сайт проверки HTTPS");
            site.SelectionChanged+=(s,e)=>{
                if (site.SelectedIndex<0 || (site.SelectedIndex==1)==vpnProfiles.GoogleProbe) return;
                if (busy) { site.SelectedIndex=vpnProfiles.GoogleProbe ? 1 : 0; return; }
                try {
                    CancelVpnBackground();
                    UpdateVpn(p=>p.GoogleProbe=site.SelectedIndex==1,true);
                    verifiedDelays.Clear(); vpnHealth.Reset(); pickerNotice=null; RefreshVpn(); PaintPicker();
                } catch {
                    site.SelectedIndex=vpnProfiles.GoogleProbe ? 1 : 0;
                    MessageBox.Show(Window,"Не удалось сохранить выбор сайта.","VPN");
                }
            };
            return Stack(Label("САЙТ ПРОВЕРКИ HTTPS"),site,new Border {Height=8},
                Text("Используется для проверки ключей, смены сервера и резерва. Попробуй другой сайт, если все серверы без ответа.",14,Muted));
        }

        UIElement AutomationPanel()
        {
            return SectionCard("АВТОМАТИЗАЦИЯ",
                VpnPreference("Пинг при запуске","Проверять все серверы при открытии приложения.",p=>p.PingOnLaunch,(p,v)=>p.PingOnLaunch=v),
                VpnPreference("Автовыбор сервера","На старте выбирать самый быстрый сервер текущей подписки.",p=>p.AutoSelect,(p,v)=>p.AutoSelect=v),
                VpnPreference("Обновлять подписки","При запуске и в фоне по расписанию каждой подписки.",p=>p.AutoRefresh,(p,v)=>p.AutoRefresh=v),
                VpnPreference("Только избранные","Для автовыбора и резерва использовать серверы со звёздочкой.",p=>p.FavoritesOnly,(p,v)=>p.FavoritesOnly=v),
                VpnPreference("Резервный сервер","Проверять VPN каждые 2 минуты. После двух сбоев искать замену в той же подписке.",p=>p.AutoRecover,(p,v)=>p.AutoRecover=v));
        }

        UIElement DataMeter(VpnSubscription item)
        {
            double percent=Math.Min(100.0,item.Used*100.0/item.Total.Value);
            var meter=new WaveIndicator {Maximum=100,Value=Motion ? 0 : percent,Height=12,Margin=new Thickness(0,9,0,9)};
            if (item.Used>=item.Total) meter.Foreground=Color("#FFCD87");
            AutomationProperties.SetName(meter,item.Usage);
            if (Motion) meter.Loaded+=(s,e)=>meter.MoveTo(percent);
            return meter;
        }
        UIElement QuotaPanel(VpnSubscription source,bool full)
        {
            var panel=new StackPanel();
            if (source.HasUsage) {
                var row=new DockPanel();
                if (source.Total>0) {
                    var pct=Text(Math.Min(9999,Math.Floor(100.0*source.Used/source.Total.Value))+"%",14,Muted);
                    pct.Margin=new Thickness(6,0,0,0); pct.VerticalAlignment=VerticalAlignment.Center;
                    DockPanel.SetDock(pct,Dock.Right); row.Children.Add(pct);
                }
                var amount=Text(VpnTime.Bytes(source.Used),23,null); amount.FontWeight=FontWeights.SemiBold;
                var rest=Text(source.Total>0 ? "из "+VpnTime.Bytes(source.Total.Value) : source.Total==0 ? "без лимита" : "использовано",14,Muted);
                rest.Margin=new Thickness(8,0,0,3); rest.VerticalAlignment=VerticalAlignment.Bottom;
                row.Children.Add(amount); row.Children.Add(rest); panel.Children.Add(row);
                if (source.Total>0) panel.Children.Add(DataMeter(source)); else Gap(panel,8);
                if (full) {
                    panel.Children.Add(Text("Получено  "+(source.Downloaded.HasValue ? VpnTime.Bytes(source.Downloaded.Value) : "—")+
                        "    ·    Отдано  "+(source.Uploaded.HasValue ? VpnTime.Bytes(source.Uploaded.Value) : "—"),14,Muted)); Gap(panel,8);
                }
            } else if (source.Total>0) { panel.Children.Add(Text("Лимит "+VpnTime.Bytes(source.Total.Value),16,null)); Gap(panel,6); }
            else if (!String.IsNullOrEmpty(source.Usage) && !source.Expires.HasValue) {
                panel.Children.Add(Text(source.Usage,15,Accent)); Gap(panel,6);
            } else if (full && source.Url!=null) {
                panel.Children.Add(Text("Провайдер не сообщил расход трафика.",14,Muted)); Gap(panel,6);
            }
            var detail=new List<string>();
            if (source.HasUsage && source.Total>0)
                detail.Add(source.Used>=source.Total ? "Лимит исчерпан" : "Осталось "+VpnTime.Bytes(source.Total.Value-source.Used));
            if (source.Expires>0) detail.Add((source.Expired ? "Истекла " : "До ")+VpnTime.Date(source.Expires.Value));
            if (detail.Count>0) panel.Children.Add(Text(String.Join("  ·  ",detail),14,source.Expired || source.Total>0 && source.Used>=source.Total ? Color("#FFCD87") : Muted));
            return panel;
        }

        UIElement SubscriptionTile(VpnSubscription source)
        {
            var body=new StackPanel();
            var header=new DockPanel();
            if (source.Url!=null) {
                Button refresh=null;
                refresh=IconButton(RefreshGlyph,"Обновить подписку",()=>{
                    if (busy) return;
                    refresh.IsEnabled=false;
                    var spin=new RotateTransform();
                    var icon=(Viewbox)refresh.Content; icon.RenderTransformOrigin=new Point(.5,.5); icon.RenderTransform=spin;
                    if (SystemParameters.ClientAreaAnimation) spin.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(900)){RepeatBehavior=RepeatBehavior.Forever});
                    var ignored=Guard(async token=>{
                        try { await ImportSubscription(source.Url,source.Alias,source,token); }
                        finally { spin.BeginAnimation(RotateTransform.AngleProperty,null); refresh.IsEnabled=true; }
                    },false);
                });
                refresh.Margin=new Thickness(6,0,0,0);
                DockPanel.SetDock(refresh,Dock.Right); header.Children.Add(refresh);
            }
            var title=OneLine(source.Name,19,null); title.FontWeight=FontWeights.SemiBold;
            var caption=OneLine(source.Nodes.Count+" "+ServerCount(source.Nodes.Count)+"  ·  "+source.Updated,14,Muted);
            caption.Margin=new Thickness(0,3,0,0);
            header.Children.Add(Stack(title,caption)); body.Children.Add(header);
            if (source.HasUsage || source.Expires>0 || !String.IsNullOrEmpty(source.Usage) || source.Total>0) {
                Gap(body,14); body.Children.Add(QuotaPanel(source,false));
            }
            string error;
            if (source.Url!=null && subscriptionErrors.TryGetValue(source.Url,out error)) {
                Gap(body,10); body.Children.Add(Note(error,true));
            }
            if (source.Skipped>0) { Gap(body,10); body.Children.Add(Text("Не удалось добавить · "+source.Skipped,14,Muted)); }
            Gap(body,14);
            var open=Button("Серверы",()=>{
                Navigate("Home"); OpenStrategySheet();
                if (vpnProfiles.Sources.Count>1) serverFilter=source.Nodes[0].Key;
                OpenVpnPicker();
            });
            open.Style=(Style)Window.FindResource("Tonal");
            body.Children.Add(ButtonGrid(2,open,Button("Управление",()=>EditSubscription(source))));
            return Card(body);
        }
        static string ServerCount(int count)
        {
            int n=count%10;
            return count%100>=11 && count%100<=14 ? "серверов" : n==1 ? "сервер" : n>=2 && n<=4 ? "сервера" : "серверов";
        }

        UIElement SourceCards()
        {
            var sources=new StackPanel();
            if (vpnProfiles.Sources.Count==0) {
                var panel=new StackPanel();
                var badge=new Border { Background=Tone("TonalBrush"),Height=48,Width=48,CornerRadius=new CornerRadius(16),HorizontalAlignment=HorizontalAlignment.Left,
                    Child=IconShape(ShieldGlyph,26,Tone("OnTonalBrush")) };
                panel.Children.Add(badge); Gap(panel,14);
                var title=Text("Добавь свой VPN",21,null); title.FontWeight=FontWeights.SemiBold; panel.Children.Add(title);
                Gap(panel,6); panel.Children.Add(Text("Подойдёт ссылка на подписку или ключ сервера от твоего провайдера.",15,Muted));
                Gap(panel,18); panel.Children.Add(Wide("Добавить подписку или ключ",AddSubscription,true));
                sources.Children.Add(Card(panel));
            } else {
                var row=new DockPanel {Margin=new Thickness(0,0,0,10)};
                var add=IconButton(PlusGlyph,"Добавить подписку или ключ",AddSubscription);
                add.Background=Tone("TonalBrush"); DockPanel.SetDock(add,Dock.Right); row.Children.Add(add);
                if (vpnProfiles.Sources.Count(s=>s.Url!=null)>1) {
                    var sync=IconButton(RefreshGlyph,"Обновить все подписки",()=>{var ignored=Guard(RefreshSubscriptions,false);});
                    sync.Margin=new Thickness(0,0,8,0); DockPanel.SetDock(sync,Dock.Right); row.Children.Add(sync);
                }
                var title=Text("Подписки",19,null); title.FontWeight=FontWeights.SemiBold; title.VerticalAlignment=VerticalAlignment.Center;
                row.Children.Add(title); sources.Children.Add(row);
                foreach (var source in vpnProfiles.Sources) {
                    if (sources.Children.Count>1) Gap(sources,10);
                    sources.Children.Add(SubscriptionTile(source));
                }
            }
            return sources;
        }
        static readonly string[] FormatNames={"Авто · sing-box","Список ссылок","Clash / Mihomo"};
        static readonly string[] Formats={null,"links","clash"};
        CheckBox DeviceSwitch(bool enabled)
        {
            var box=new CheckBox { IsChecked=enabled };
            AutomationProperties.SetName(box,"Передавать HWID");
            return box;
        }
        UIElement DeviceOptions(CheckBox toggle)
        {
            return ToggleRow("Передавать HWID","Если провайдер требует привязку, он получит ID профиля для своего сайта, версию Windows и тип ПК.",toggle);
        }

        void OpenProvider(string url)
        {
            Uri uri;
            if (!VpnImport.TryHttps(url,out uri)) throw new InvalidDataException("Проверь ссылку провайдера.");
            if (MessageBox.Show("Открыть сайт провайдера "+uri.IdnHost+" в браузере?","Внешняя ссылка",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri){ UseShellExecute=true });
        }

        void EditSubscription(VpnSubscription source)
        {
            if (busy) return;
            CancelVpnBackground();
            editingVpn=true;
            try { SubscriptionSurface(source).ShowDialog(); }
            finally { editingVpn=false; }
            RedrawVpnSettings();
        }
        Window SubscriptionSurface(VpnSubscription source)
        {
            Window dialog=null;
            var title=Text(source.Name,19,null); title.FontWeight=FontWeights.SemiBold;
            var summary=Stack(title,new Border {Height=10},QuotaPanel(source,true));
            if (source.Url!=null) {
                Uri origin;
                if (VpnImport.TryHttps(source.Url,out origin)) {
                    Gap(summary,8); summary.Children.Add(Text(origin.IdnHost,14,Accent));
                }
                Gap(summary,6); summary.Children.Add(Text("По данным провайдера на "+source.Updated,13,Muted));
            }
            var content=Stack(Card(summary));
            if (!String.IsNullOrEmpty(source.Announcement)) { Gap(content,12); content.Children.Add(Note(source.Announcement,false)); }
            var links=new List<Button>();
            if (!String.IsNullOrEmpty(source.AccountUrl)) links.Add(Button("Кабинет ↗",()=>OpenProvider(source.AccountUrl),false,false));
            if (!String.IsNullOrEmpty(source.SupportUrl)) links.Add(Button("Поддержка ↗",()=>OpenProvider(source.SupportUrl),false,false));
            if (links.Count>0) { Gap(content,12); content.Children.Add(ButtonGrid(2,links.ToArray())); }
            var name=new TextBox {Text=source.Name,MaxLength=80,Tag="Название подписки"};
            var options=Stack(Label("НАЗВАНИЕ"),name); Gap(content,12);
            var hwid=DeviceSwitch(source.SendHwid);
            var hours=new[]{0,1,3,6,12,24,48,168,-1};
            var intervals=new ComboBox { ItemsSource=new[]{"Авто · "+(source.RefreshHours>0 ? source.RefreshHours : 12)+" ч","Каждый час","Каждые 3 часа","Каждые 6 часов","Каждые 12 часов","Каждые сутки","Каждые 2 дня","Раз в неделю","Только вручную"},
                SelectedIndex=Math.Max(0,Array.IndexOf(hours,source.Interval)) };
            var format=new ComboBox { ItemsSource=FormatNames,SelectedIndex=Math.Max(0,Array.IndexOf(Formats,source.Format)) };
            if (source.Url!=null) {
                Gap(options,16); options.Children.Add(Label("ОБНОВЛЕНИЕ")); options.Children.Add(intervals); Gap(options,8);
                options.Children.Add(Text(vpnProfiles.AutoRefresh ? "Авто следует интервалу провайдера. Если он не указан, проверка идёт каждые 12 часов." :
                    "Для проверки по расписанию включи «Обновлять подписки» в настройках VPN.",14,Muted));
                Gap(options,16); options.Children.Add(Label("ФОРМАТ ОТВЕТА")); options.Children.Add(format);
                if (source.Format==null && source.ResponseFormat=="links") {
                    Gap(options,6); options.Children.Add(Text("Для этого провайдера автоматически выбран список ссылок.",14,Muted));
                }
                Gap(options,16); options.Children.Add(DeviceOptions(hwid));
                if (source.HwidActive) { Gap(options,6); options.Children.Add(Text("Провайдер использует привязку устройств.",14,Accent)); }
                if (source.SendHwid && !String.IsNullOrEmpty(vpnProfiles.DeviceSeed)) {
                    Gap(options,10);
                    var copy=Button("Скопировать HWID",()=>Clipboard.SetText(vpnProfiles.DeviceId(new Uri(source.Url))),false,false);
                    copy.Margin=new Thickness(0); options.Children.Add(copy);
                }
                Gap(options,12); options.Children.Add(Text("Настройки запроса применятся при следующем обновлении.",14,Muted));
            }
            content.Children.Add(Card(options));
            if (source.Skipped>0) {
                Gap(content,12); content.Children.Add(Note("Пропущено записей · "+source.Skipped+". Проверь формат подписки или запроси у провайдера список ссылок.",true));
            }
            Gap(content,14);
            var replace=Button("Заменить",()=>{
                if (busy) return;
                var import=ImportSurface(source);
                import.Owner=dialog;
                if (import.ShowDialog()==true) dialog.DialogResult=true;
            },false,false);
            replace.ToolTip="Заменить ссылку или файл и сохранить выбор совпадающих серверов";
            var remove=Button("Удалить",()=>{
                if (busy || vpn.Running && (source.Index.ContainsKey(vpn.ActiveNode.Key) || source.Index.ContainsKey(vpnProfiles.Selected ?? ""))) {
                    MessageBox.Show(dialog,"Сначала выбери сервер другой подписки или отключи VPN.","VPN"); return;
                }
                if (MessageBox.Show(dialog,"Убрать «"+source.Name+"» и её серверы?","Подписки",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                UpdateVpn(p=>p.Replace(source,null),true); vpnNotice=null;
                if (source.Url!=null) { subscriptionErrors.Remove(source.Url); retryRefresh.Remove(source.Url); }
                foreach (var n in source.Nodes) { latencies.Remove(n.Key); verifiedDelays.Remove(n.Key); }
                dialog.DialogResult=true;
            },false,false);
            remove.Foreground=Color("#FFB4AB");
            content.Children.Add(ButtonGrid(2,replace,remove));
            var save=Button("Сохранить",()=>{
                if (busy) return;
                var item=source.Copy();
                if (name.Text.Trim()!=source.Name && name.Text.Trim()!="") item.Name=item.Alias=name.Text.Trim();
                if (item.Url!=null) {
                    item.Interval=hours[intervals.SelectedIndex]; item.Format=Formats[format.SelectedIndex]; item.SendHwid=hwid.IsChecked==true;
                    if (item.Format!=source.Format) item.ResponseFormat=null;
                    if (!item.SendHwid) item.HwidActive=false;
                }
                UpdateVpn(p=>{ if (item.SendHwid) p.EnsureSeed(); p.Sources[p.Sources.IndexOf(source)]=item; },true);
                if (source.Url!=null) retryRefresh.Remove(source.Url);
                nextSubscriptionTick=0; dialog.DialogResult=true;
            },true,false);
            dialog=Surface("Подписка",content,ButtonGrid(2,Button("Отмена",()=>dialog.Close(),false,false),save));
            return dialog;
        }
    }
}
