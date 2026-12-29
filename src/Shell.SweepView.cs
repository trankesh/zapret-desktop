using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        sealed class SweepSite
        {
            public TextBlock State;
            public Border Background;
            public int Status;
        }
        readonly Dictionary<Target,SweepSite> sweepSites=new Dictionary<Target,SweepSite>();
        TextBlock sweepRound,sweepName,sweepSiteCount,sweepPercent,sweepSummary;
        StackPanel sweepSiteList;
        ScrollViewer sweepSiteScroll;
        int sweepGeneration,sweepActive,sweepDone,sweepAnswered;
        bool sweepManualScroll,sweepBaseline;

        Grid BuildSweepBoard()
        {
            var grid=new Grid { Margin=new Thickness(20,19,20,20) };
            grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            var title=Text("Подбор стратегии",27,null); title.FontWeight=FontWeights.SemiBold;
            sweepRound=Text("Подготовка",15,Tone("OnTonalBrush"));
            sweepRound.VerticalAlignment=VerticalAlignment.Center;
            sweepPercent=Text("",16,Tone("OnTonalBrush")); sweepPercent.FontWeight=FontWeights.SemiBold;
            var countLine=new DockPanel();
            DockPanel.SetDock(sweepPercent,Dock.Right); countLine.Children.Add(sweepPercent); countLine.Children.Add(sweepRound);
            sweepName=OneLine("Читаем список сайтов",24,null);
            sweepName.FontWeight=FontWeights.SemiBold;
            sweepOverlayProgress=Text("Готовим проверку…",14,Muted);
            sweepMeter=new WaveIndicator { IsIndeterminate=true, Margin=new Thickness(0,12,0,10) };
            var strategy=Stack(countLine,new Border {Height=7},sweepName,sweepMeter,sweepOverlayProgress);
            var card=Card(strategy);
            card.Background=Tone("TonalBrush");
            card.Margin=new Thickness(0,16,0,18);
            var group=Text("Проверка адресов",18,null); group.FontWeight=FontWeights.SemiBold;
            sweepSiteCount=Text("",15,Accent); sweepSiteCount.VerticalAlignment=VerticalAlignment.Center;
            var section=new DockPanel();
            DockPanel.SetDock(sweepSiteCount,Dock.Right); section.Children.Add(sweepSiteCount); section.Children.Add(group);
            sweepSummary=Text("",14,Muted); sweepSummary.Margin=new Thickness(0,4,0,12);
            grid.Children.Add(Stack(title,card,section,sweepSummary));
            sweepSiteList=Stack();
            sweepSiteScroll=(ScrollViewer)Scroll(sweepSiteList);
            sweepSiteScroll.PreviewMouseDown+=(s,e)=>sweepManualScroll=true;
            sweepSiteScroll.AddHandler(UIElement.PreviewMouseWheelEvent,new MouseWheelEventHandler((s,e)=>sweepManualScroll=true),true);
            Grid.SetRow(sweepSiteScroll,1); grid.Children.Add(sweepSiteScroll);
            Grid.SetRow(sweepOverlayCancel,2); grid.Children.Add(sweepOverlayCancel);
            return grid;
        }

        void FadeIn(UIElement element)
        {
            if (Motion) element.Play(UIElement.OpacityProperty,Glide(.62,1,220,false));
        }
        static readonly Dictionary<string,string> SiteTitles=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
            {"DiscordMain","Discord · сайт"},{"DiscordGateway","Discord · чаты"},
            {"DiscordCDN","Discord · файлы"},{"DiscordUpdates","Discord · обновления"},
            {"YouTubeWeb","YouTube · сайт"},{"YouTubeShort","YouTube · ссылки"},
            {"YouTubeImage","YouTube · обложки"},{"YouTubeVideoRedirect","YouTube · видео"},
            {"GoogleMain","Google · поиск"},{"GoogleGstatic","Google · ресурсы"},
            {"CloudflareWeb","Cloudflare · сайт"},{"CloudflareCDN","Cloudflare · файлы"},
            {"CloudflareDNS1111","DNS · 1.1.1.1"},{"CloudflareDNS1001","DNS · 1.0.0.1"},
            {"GoogleDNS8888","DNS · 8.8.8.8"},{"GoogleDNS8844","DNS · 8.8.4.4"}
        };
        static string SiteTitle(string name)
        {
            string label;
            return name!=null && SiteTitles.TryGetValue(name,out label) ? label : FriendlyTarget(name);
        }
        FrameworkElement SiteBadge(string name)
        {
            string key=name ?? "";
            foreach (string brand in new[] {"Discord","YouTube","Google","Cloudflare","GitHub","TikTok","Telegram","Twitch"}) {
                if (key.StartsWith(brand,StringComparison.OrdinalIgnoreCase)) {
                    var icon=ServiceBadge(brand=="Google" ? "Google Search" : brand);
                    icon.Width=icon.Height=24;
                    return icon;
                }
            }
            return IconShape(WebGlyph,23,Muted);
        }
        // Target completion is not the same as a successful connection. Keep
        // unsupported checks, partial responses and ping-only targets distinct.
        internal static string TestOutcome(StandardRow row,out int quality)
        {
            quality=0;
            if (row.Checks==null || row.Checks.Count==0) {
                if (String.IsNullOrEmpty(row.Ping) || row.Ping=="Timeout" || row.Ping=="n/a") return "Нет ответа";
                quality=2;
                return row.Ping.Replace(" ms"," мс");
            }
            int ok=row.Checks.Count(c=>c.Status=="OK");
            if (ok==row.Checks.Count) { quality=2; return "Есть ответ"; }
            if (ok>0) { quality=1; return "Частично"; }
            if (row.Checks.All(c=>c.Status=="UNSUP")) { quality=-1; return "Пропуск"; }
            if (row.Checks.Any(c=>c.Status=="SSL")) return "DNS / TLS";
            return "Нет ответа";
        }
        int SetOutcome(TextBlock state,StandardRow row)
        {
            int quality;
            state.Text=TestOutcome(row,out quality);
            state.Foreground=quality==2 ? Color("#94E6B9") : quality==1 ? Color("#F5CC8F") : quality==0 ? Color("#FFB4AB") : Muted;
            return quality;
        }
        static string TestAddress(Target target)
        {
            return target.Address.StartsWith("PING:",StringComparison.Ordinal) ? target.Address.Substring(5) : new Uri(target.Address).DnsSafeHost;
        }
        DockPanel SiteLine(string name,string address,TextBlock state)
        {
            var line=new DockPanel();
            state.VerticalAlignment=VerticalAlignment.Center;
            state.Margin=new Thickness(6,0,0,0);
            DockPanel.SetDock(state,Dock.Right);line.Children.Add(state);
            var badge=SiteBadge(name);
            badge.Margin=new Thickness(0,0,11,0);badge.VerticalAlignment=VerticalAlignment.Center;
            line.Children.Add(badge);
            var title=OneLine(SiteTitle(name),15,null);
            var text=Stack(title); text.VerticalAlignment=VerticalAlignment.Center;
            if (!String.IsNullOrEmpty(address)) {
                var domain=OneLine(address,13,Muted); domain.Margin=new Thickness(0,2,0,0);
                text.Children.Add(domain);
            }
            line.Children.Add(text);
            return line;
        }
        SweepSite TestSite(Target target)
        {
            string address=TestAddress(target);
            var state=Text("В очереди",14,Muted);
            var row=SiteLine(target.Name,address,state);
            var item=new Border { Background=Tone("ContainerBrush"),CornerRadius=new CornerRadius(12),
                Child=row, ToolTip=address,Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,0,6) };
            var site=new SweepSite { State=state,Background=item };
            item.Tag=site;
            return site;
        }
        int MarkTestSite(SweepSite site,StandardRow result)
        {
            int quality=-1;
            site.Status=result==null ? 1 : 2;
            if (result==null) {
                site.State.Text="Проверяем";
                site.State.Foreground=Accent;
                site.Background.Background=Tone("RaisedBrush");
            } else {
                quality=SetOutcome(site.State,result);
                site.Background.Background=Tone("ContainerBrush");
            }
            FadeIn(site.State);
            return quality;
        }

        int PrepareSweepPass(string name,List<Target> targets,bool baseline)
        {
            ++sweepGeneration;
            sweepActive=0; sweepDone=0; sweepAnswered=0; sweepBaseline=baseline; sweepManualScroll=false;
            sweepRound.Text=baseline ? "Для сравнения" : "Стратегия "+sweepStep+" из "+(sweepTotal-1);
            sweepName.Text=name; sweepName.ToolTip=name;
            sweepOverlayProgress.Text=baseline ? "Измеряем исходную доступность сайтов." : "Запускаем стратегию…";
            FadeIn(sweepName);
            sweepSites.Clear(); sweepSiteList.Children.Clear(); sweepSiteScroll.ScrollToTop();
            foreach (var target in targets) {
                var site=TestSite(target);
                sweepSites.Add(target,site);
                sweepSiteList.Children.Add(site.Background);
            }
            RefreshSweepSiteCount();
            FadeIn(sweepSiteList);
            BeginTest(name,targets.Count);
            return sweepGeneration;
        }

        Task<TestResult> RunSweepPass(string name,List<Target> targets,int generation,CancellationToken token)
        {
            sweepOverlayProgress.Text=sweepBaseline ? "Проверяем сеть без Zapret для сравнения." : "Проверяем сайты с этой стратегией.";
            FadeIn(sweepOverlayProgress);
            return StandardTest.Run(name,targets,token,null,(target,row)=>ObserveSweepTarget(generation,target,row));
        }

        void ObserveSweepTarget(int generation,Target target,StandardRow row)
        {
            if (!Window.Dispatcher.CheckAccess()) {
                Window.Dispatcher.BeginInvoke(new Action(()=>ObserveSweepTarget(generation,target,row)));
                return;
            }
            SweepSite site;
            if (!SweepLocked || sweepLock.Cancelling || generation!=sweepGeneration || !sweepSites.TryGetValue(target,out site)) return;
            if (row==null) {
                if (site.Status!=0) return;
                sweepActive++;
                MarkTestSite(site,null);
            } else {
                if (site.Status==2) return;
                if (site.Status==1) sweepActive--;
                sweepDone++;
                if (MarkTestSite(site,row)>0) sweepAnswered++;
                if (pendingTest!=null) TestRow(row);
                // Follow the work until the user scrolls. Leave completed rows
                // in their original positions so a manual comparison is stable.
                if (!sweepManualScroll && sweepSiteScroll.IsLoaded) {
                    var first=sweepSiteList.Children.OfType<Border>().FirstOrDefault(b=>((SweepSite)b.Tag).Status==1);
                    if (first!=null && first.TranslatePoint(new Point(),sweepSiteScroll).Y+first.ActualHeight>sweepSiteScroll.ViewportHeight) {
                        sweepSiteScroll.ScrollToVerticalOffset(Math.Max(0,first.TranslatePoint(new Point(),sweepSiteList).Y-60));
                    }
                }
            }
            RefreshSweepSiteCount();
        }

        void RefreshSweepSiteCount()
        {
            sweepSiteCount.Text=sweepDone+" из "+sweepSites.Count;
            sweepSummary.Text=sweepSites.Count==sweepDone ? "С ответом · "+sweepAnswered+"   Без ответа · "+(sweepDone-sweepAnswered) :
                "Сейчас проверяем · "+sweepActive+"    С ответом · "+sweepAnswered;
        }
    }
}
