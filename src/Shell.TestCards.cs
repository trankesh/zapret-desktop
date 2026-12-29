using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        const string PulseGlyph="M2 12 H6 L10 3 L14 21 L18 12 H22";
        const string AdjustGlyph="M3 6 H8 M12 6 H21 M3 12 H13 M17 12 H21 M3 18 H6 M10 18 H21 M8 4 H12 V8 H8 Z M13 10 H17 V14 H13 Z M6 16 H10 V20 H6 Z";
        const string ListGlyph="M4 6 L5.5 7.5 L8 4.5 M11 6 H21 M4 12 L5.5 13.5 L8 10.5 M11 12 H21 M4 18 L5.5 19.5 L8 16.5 M11 18 H21";
        UIElement testWelcome,testActivity,testActions,testCurrentHeading;
        readonly Dictionary<Target,SweepSite> networkSites=new Dictionary<Target,SweepSite>();
        List<Target> networkTargets;
        ScrollViewer answersScroll;
        TestResult sweepWinner;
        Button testExport;
        const string NoTest="Проверка ещё не запускалась";
        static readonly string[] TestsHelp={
            "Проверка сети показывает, какие адреса отвечают с твоим текущим подключением. Стратегия и VPN при этом не меняются.",
            "При подборе сначала проверяем сеть без Zapret. Затем по очереди запускаем выбранные стратегии и повторяем проверку. На время теста отключи VPN.",
            "Один сайт может участвовать в нескольких проверках. Побеждает стратегия с наибольшим числом успешных ответов. При равном счёте сравниваем количество ответов на пинг.",
            "Лучший вариант выбирается для следующего запуска. Если Zapret работал до проверки, вернём прежнее подключение. Подбор можно остановить в любой момент."
        };
        void ExplainTests()
        {
            var items=TestsHelp.ToList();
            if (Ready && Bundle.IsV2(Root) && Flowseal2.YoutubeMode(Root)!="disabled")
                items.Add("Если включён YouTube WS, дополнительно открой видео в браузере. Ответ сайта не гарантирует, что видео загрузится.");
            StyledReport("Как проходит проверка",String.Join("\n\n",items));
        }
        DockPanel SectionTitle(string caption,string glyph,Button action=null)
        {
            var line=new DockPanel();
            if (action!=null) {
                DockPanel.SetDock(action,Dock.Right); line.Children.Add(action);
            }
            var icon=IconShape(glyph,22,Accent);
            icon.Margin=new Thickness(0,0,10,0); line.Children.Add(icon);
            var heading=Text(caption,19,null);
            heading.FontWeight=FontWeights.SemiBold;
            heading.VerticalAlignment=VerticalAlignment.Center; line.Children.Add(heading);
            return line;
        }
        Button QuestionButton(string title,Action click)
        {
            var b=IconButton("M12 2 A10 10 0 1 1 11.99 2 M9 9 A3 3 0 1 1 13 12 Q12 12.5 12 14 M12 17 V17.2",title,click);
            b.Width=b.Height=b.MinHeight=32;
            return b;
        }
        Button ItemLink(string label,string caption,Action open,string glyph=null,bool action=false)
        {
            var b=Button("",open,false,action);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch; b.Padding=new Thickness(12,9,12,9);
            var row=new DockPanel();
            var arrow=IconShape("M9 5 L16 12 L9 19",17,Muted);
            arrow.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(arrow,Dock.Right); row.Children.Add(arrow);
            if (!String.IsNullOrEmpty(glyph)) {
                var icon=IconShape(glyph,21,Accent); icon.Margin=new Thickness(0,0,10,0); row.Children.Add(icon);
            }
            var text=Stack(OneLine(label,15,null)); text.VerticalAlignment=VerticalAlignment.Center;
            if (caption!=null) {
                var hint=OneLine(caption,14,Muted); hint.Margin=new Thickness(0,3,0,0); text.Children.Add(hint);
            }
            row.Children.Add(text); b.Content=row;
            AutomationProperties.SetName(b,label+(caption!=null ? " · "+caption : ""));
            return b;
        }
        void StartTestSweep()
        {
            var candidates=Bundle.TestSubset(strategies,testSelection,settings.TestSelectedOnly);
            if (candidates.Count==0) throw new InvalidOperationException("Сначала выбери хотя бы одну стратегию для проверки.");
            var ignored=Guard(t=>Sweep(candidates,t),true);
        }
        UIElement TestsPage()
        {
            var grid=new Grid();
            Action refresh=null;
            Action pick=()=>ChooseTestStrategies(refresh);
            var scope=ItemLink("",null,pick,ListGlyph,true);
            var repeatScope=ItemLink("",null,pick,ListGlyph,true);
            refresh=()=>{
                string name=settings.TestSelectedOnly ? "Выбранные · "+testSelection.Count+" из "+strategies.Count :
                    "Все стратегии · "+strategies.Count;
                foreach (var b in new[]{scope,repeatScope}) {
                    var row=(DockPanel)b.Content;
                    ((TextBlock)((StackPanel)row.Children[row.Children.Count-1]).Children[0]).Text=name;
                    AutomationProperties.SetName(b,name+". Изменить список");
                }
            };
            refresh();
            var intro=Text("Сравним доступность сайтов и выберем лучшую стратегию для следующего запуска.",15,Muted);
            var start=Button("Начать подбор",StartTestSweep,true);
            var hero=Card(Stack(SectionTitle("Автоподбор",AdjustGlyph,QuestionButton("Как проходит проверка",ExplainTests)),
                new Border {Height=6},intro,new Border {Height=14},scope,start));
            hero.Margin=new Thickness(0,0,0,12);
            var check=Button("Проверить сеть",()=>{ var ignored=Guard(CurrentTest,false); });
            check.Style=(Style)Window.FindResource("Tonal");
            var simple=Card(Stack(SectionTitle("Текущее подключение",PulseGlyph),new Border {Height=8},
                Text("Узнай, какие сайты отвечают сейчас. Подключение останется прежним.",15,Muted),
                new Border {Height=14},check));
            var welcome=Stack(hero,simple);
            if (settings.AdvancedMode) { Gap(welcome,12); welcome.Children.Add(Button("DPI-тест Flowseal ↗",NativeTests)); }
            testWelcome=Scroll(welcome);
            grid.Children.Add(testWelcome);

            var header=new DockPanel();
            var help=QuestionButton("Как проходит проверка",ExplainTests);
            help.Width=help.Height=help.MinHeight=42; help.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(help,Dock.Right); header.Children.Add(help);
            repeatScope.Margin=new Thickness(0);
            header.Children.Add(repeatScope);
            currentTestButton=Button("Проверить сеть",()=>{ var ignored=Guard(CurrentTest,false); });
            cancelTest=Button("Отменить проверку",()=>{
                if (operation==null || networkTargets==null) return;
                cancelTest.IsEnabled=false; cancelTest.Content="Останавливаем…";
                operation.Cancel();
            },false,false);
            cancelTest.Style=(Style)Window.FindResource("Tonal");
            cancelTest.Margin=new Thickness(0,12,0,0);
            var again=Button("Автоподбор",StartTestSweep,true);
            var toolset=Stack(header,new Border {Height=8},ButtonGrid(2,currentTestButton,again));
            testExport=null;
            if (settings.AdvancedMode) {
                testExport=Button("Сохранить отчёт",ExportResults);
                Gap(toolset,8); toolset.Children.Add(ButtonGrid(2,testExport,Button("DPI Flowseal ↗",NativeTests)));
            }
            testActions=toolset;
            testCurrentHeading=SectionTitle("Текущее подключение",PulseGlyph);
            var top=Stack(testActions,testCurrentHeading);
            testProgress=Text(testStatus,14,Muted); testProgress.Margin=new Thickness(0,10,0,0);
            testProgress.Visibility=testStatus==NoTest ? Visibility.Collapsed : Visibility.Visible;
            top.Children.Add(testProgress);
            testMeter=new WaveIndicator { Margin=new Thickness(0,9,0,0), Visibility=Visibility.Collapsed };
            top.Children.Add(testMeter);
            top.Margin=new Thickness(0,0,0,14);
            var activity=new DockPanel();
            DockPanel.SetDock(top,Dock.Top); activity.Children.Add(top);
            DockPanel.SetDock(cancelTest,Dock.Bottom);activity.Children.Add(cancelTest);
            testResults=Stack(); answersScroll=(ScrollViewer)Scroll(testResults);
            activity.Children.Add(answersScroll); testActivity=activity; grid.Children.Add(testActivity);
            PaintTranscript(); UpdateTestProgress(); return grid;
        }

        UIElement AnswerLine(StandardRow row)
        {
            var state=Text("",14,Muted); SetOutcome(state,row);
            var content=Stack(SiteLine(row.Name,null,state));
            var detail=Text("",13,Muted);
            if (row.Checks!=null && row.Checks.Count>0) {
                if (settings.AdvancedMode) detail.Text=String.Join(" · ",row.Checks.Select(c=>c.Protocol+" — "+FriendlyStatus(c.Status)));
                else if (row.Checks.All(c=>c.Status=="UNSUP")) detail.Text="Способ проверки не поддерживается.";
                else if (row.Checks.Any(c=>c.Status=="SSL")) detail.Text="Не удалось проверить адрес или сертификат.";
                else if (row.Checks.Any(c=>c.Status=="OK") && row.Checks.Any(c=>c.Status!="OK"))
                    detail.Text="Успешных проверок — "+row.Checks.Count(c=>c.Status=="OK")+" из "+row.Checks.Count+".";
            }
            if (detail.Text.Length>0) { detail.Margin=new Thickness(35,3,0,0); content.Children.Add(detail); }
            return new Border { Child=content,BorderBrush=Tone("OutlineBrush"),BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,10,0,10) };
        }
        Border ResultCard(TestResult result,bool expand,bool best)
        {
            bool failed=result.Rows==null || result.Rows.Count==0;
            var title=OneLine(result.Strategy,16,null);
            title.FontWeight=FontWeights.SemiBold;
            title.VerticalAlignment=VerticalAlignment.Center;
            var value=Text(failed ? "Ошибка" : result.Total==0 ? result.PingOK+" пинг" :
                result.Passed+" из "+result.Total,14,failed ? Color("#FFB4AB") : best ? Tone("OnTonalBrush") : Muted);
            value.Margin=new Thickness(10,0,6,0);
            value.VerticalAlignment=VerticalAlignment.Center;
            var row=new DockPanel();
            DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);row.Children.Add(title);
            var item=new Expander { Header=row,HorizontalContentAlignment=HorizontalAlignment.Stretch,Foreground=Muted };
            Action populate=()=>{
                if (item.Content!=null) return;
                var details=Stack();
                if (failed) details.Children.Add(Text("Не удалось запустить стратегию. Открой журнал в настройках, чтобы узнать причину.",14,Muted));
                else {
                    if (result.Unsupported>0) {
                        var hint=Text("Не поддерживается проверок · "+result.Unsupported,14,Muted);
                        hint.Margin=new Thickness(0,0,0,8);details.Children.Add(hint);
                    }
                    foreach (var answer in result.Rows) details.Children.Add(AnswerLine(answer));
                }
                item.Content=details;
            };
            item.Expanded+=(s,e)=>{ populate(); FadeIn(item.Content as UIElement); };
            if (expand) { populate(); item.IsExpanded=true; }
            var card=Card(item); card.Padding=new Thickness(14,10,14,10); card.Margin=new Thickness(0,0,0,8);
            return card;
        }
        Border WinnerSummary(TestResult best,TestResult baseline)
        {
            var name=OneLine(best.Strategy,20,null); name.FontWeight=FontWeights.SemiBold;
            var summary=Text("Успешные проверки · "+best.Passed+" из "+best.Total,15,Tone("OnTonalBrush"));
            var top=OneLine(selected!=null && selected.Name==best.Strategy ? "Для следующего запуска" : "Лучший результат подбора",14,Tone("OnTonalBrush"));
            var body=Stack(top,new Border {Height=4},name,new Border {Height=4},summary);
            if (baseline!=null) {
                var delta=Text("Без Zapret — "+baseline.Passed+" из "+baseline.Total+
                    (best.Passed<=baseline.Passed ? ". Улучшения нет." : "."),14,Muted);
                delta.Margin=new Thickness(0,4,0,0); body.Children.Add(delta);
            }
            var next=strategies.FirstOrDefault(s=>s.Name==best.Strategy);
            if (next!=null && next!=selected) {
                Gap(body,10);
                body.Children.Add(Button("Выбрать для запуска",()=>{ if (busy) return;Choose(next);PaintTranscript(); },false,false));
            }
            var card=Card(body); card.Background=Tone("TonalBrush");card.Margin=new Thickness(0,0,0,14);card.Padding=new Thickness(15);
            return card;
        }
        void BeginCurrentNetwork(List<Target> targets)
        {
            networkTargets=targets;
            networkSites.Clear();
            foreach (var target in targets) networkSites.Add(target,TestSite(target));
            BeginTest("текущую сеть",targets.Count);
        }
        void ObserveNetworkTarget(List<Target> targets,Target target,StandardRow row)
        {
            if (!Window.Dispatcher.CheckAccess()) {
                Window.Dispatcher.BeginInvoke(new Action(()=>ObserveNetworkTarget(targets,target,row)));return;
            }
            SweepSite site;
            if (networkTargets!=targets || pendingTest==null || SweepLocked ||
                !networkSites.TryGetValue(target,out site) || site.Status==2 || row==null && site.Status!=0) return;
            MarkTestSite(site,row);
            if (row!=null) TestRow(row);
        }
        void PaintTranscript()
        {
            if (testResults==null || SweepLocked) return;
            testResults.Children.Clear(); RefreshTestActionButtons();
            bool empty=results.Count==0 && pendingTest==null;
            testWelcome.Visibility=empty ? Visibility.Visible : Visibility.Collapsed;
            testActivity.Visibility=empty ? Visibility.Collapsed : Visibility.Visible;
            if (testExport!=null) testExport.IsEnabled=results.Count>0 && !busy;
            if (empty) return;
            answersScroll.ScrollToTop();
            if (pendingTest!=null) {
                if (networkTargets!=null) foreach (var target in networkTargets) {
                    var item=networkSites[target].Background;
                    var parent=item.Parent as Panel;
                    if (parent!=null) parent.Children.Remove(item);
                    testResults.Children.Add(item);
                }
                return;
            }
            bool showBest=sweepWinner!=null && results.Contains(sweepWinner);
            if (showBest) {
                testResults.Children.Add(WinnerSummary(sweepWinner,results.FirstOrDefault(r=>r.Strategy=="Без Zapret")));
                testProgress.Visibility=Visibility.Collapsed;
            }
            var heading=Text(results.Count>1 ? "Результаты · "+results.Count : "Результат проверки",16,null);
            heading.FontWeight=FontWeights.SemiBold;heading.Margin=new Thickness(2,0,0,10);
            testResults.Children.Add(heading);
            // Keep the winner and the baseline together, then show the latest
            // completed runs. Only materialize the protocol details on demand.
            var ordered=results.AsEnumerable().Reverse();
            if (showBest) ordered=ordered.OrderBy(r=>r==sweepWinner ? 0 : r.Strategy=="Без Zapret" ? 1 : 2).ThenByDescending(r=>r.Passed).ThenByDescending(r=>r.PingOK);
            foreach (var result in ordered) testResults.Children.Add(ResultCard(result,results.Count==1,result==sweepWinner));
        }
        internal void PreviewCurrentNetwork()
        {
            if (!preview) throw new InvalidOperationException();
            Navigate("Tests");
            busy=true; RefreshTestActionButtons();
            foreach (var b in actions) b.IsEnabled=false;
            var addresses=Bundle.Targets(Root).Take(8).ToList();
            Progress("Проверяем текущее подключение…"); BeginCurrentNetwork(addresses);
            foreach (var entry in addresses.Take(6)) ObserveNetworkTarget(addresses,entry,null);
            foreach (var entry in addresses.Take(3)) ObserveNetworkTarget(addresses,entry,new StandardRow{
                Name=entry.Name,Checks=new List<ProtocolCheck> {new ProtocolCheck {Status="OK"}} });
            ObserveNetworkTarget(addresses,addresses[0],new StandardRow());
            ObserveNetworkTarget(new List<Target>(),addresses[3],new StandardRow());
            if (pendingRows.Count!=3 || testResults.Children.Count!=addresses.Count || !cancelTest.IsEnabled)
                throw new InvalidOperationException("Ошибка отображения проверки сети.");
        }
        internal void PreviewTestResults(bool expanded)
        {
            if (!preview) throw new InvalidOperationException();
            busy=false;results.Clear();RenderResults();
            var targets=Bundle.Targets(Root).Take(8).ToList();
            int number=0;
            foreach (var strategy in new[]{"Без Zapret","general","general (ALT1)","general (ALT2)","general (ALT3)"}) {
                int limit=new[]{11,18,16,23,17}[number++];
                var rows=new List<StandardRow>();
                foreach (var target in targets) {
                    var checks=new List<ProtocolCheck>();
                    foreach (var protocol in new[]{"HTTP","TLS1.2","TLS1.3"})
                        checks.Add(new ProtocolCheck {Protocol=protocol,Status=limit-->0 ? "OK" : "ERROR"});
                    rows.Add(new StandardRow {Name=target.Name,Checks=checks,Ping="32 ms"});
                }
                results.Add(StandardTest.Summarize(strategy,rows));
            }
            sweepWinner=StandardReport.Best(results.Skip(1));
            if (expanded) {
                var single=results[1]; results.Clear(); results.Add(single); sweepWinner=null;
            }
            testStatus=expanded ? "Проверка завершена" : "Подбор завершён";
            Navigate("Tests");
        }
        internal void ResetTestPreview()
        {
            if (!preview) throw new InvalidOperationException();
            results.Clear(); sweepWinner=null; testStatus=NoTest; RenderResults();
        }
    }
}
