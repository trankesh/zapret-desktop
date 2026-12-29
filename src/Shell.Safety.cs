using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ZapretDesktop
{
    internal sealed class SweepInterlock
    {
        public bool Active { get; private set; }
        public bool Cancelling { get; private set; }
        public void Begin() { if (Active) throw new InvalidOperationException("Подбор уже идёт."); Active=true; Cancelling=false; }
        public bool Cancel() { if (!Active || Cancelling) return false; Cancelling=true; return true; }
        public void End() { Active=false; Cancelling=false; }
    }
    public sealed partial class Shell
    {
        readonly SweepInterlock sweepLock=new SweepInterlock();
        readonly Dictionary<UIElement,bool> lockedElements=new Dictionary<UIElement,bool>();
        Border sweepOverlay;
        TextBlock sweepOverlayProgress;
        WaveIndicator sweepMeter;
        Button sweepOverlayCancel;
        string bundleProblem;
        string notifiedBundleRoot;
        // Check the arranged control rectangles in exported WPF screens, including scroll viewports.
        internal void CheckPreviewLayout(string name,FrameworkElement visual)
        {
            if (!preview) throw new InvalidOperationException();
            FrameworkElement root=visual;
            if (visual==Window.Content) {
                if (sweepOverlay!=null) root=sweepOverlay;
                else if (strategyOverlay!=null) root=strategyOverlay;
            }
            var boxes=new List<Rect>();
            CollectControls(root,root,new Rect(root.RenderSize),boxes);
            for (int i=0;i<boxes.Count;i++) for (int j=0;j<i;j++) {
                Rect a=boxes[i],b=boxes[j];
                double dx=Math.Max(a.Left,b.Left)-Math.Min(a.Right,b.Right);
                double dy=Math.Max(a.Top,b.Top)-Math.Min(a.Bottom,b.Bottom);
                if (dx<3 && dy<-2 || dx<-2 && dy<-1)
                    throw new InvalidOperationException("Проверь отступы "+name+" · "+a+" / "+b);
            }
        }
        static void CollectControls(FrameworkElement root,DependencyObject element,Rect clip,List<Rect> boxes)
        {
            var item=element as FrameworkElement;
            if (item!=null) {
                if (!item.IsVisible) return;
                // The two buttons within a picker row must meet. Check their
                // joint separately and keep the normal spacing between rows.
                var row=item as PickerSurface;
                if (row!=null) {
                    var parts=row.Children.OfType<Button>().ToArray();
                    if (parts.Length==2) {
                        double end=parts[0].TranslatePoint(new Point(parts[0].ActualWidth,0),row).X;
                        double start=parts[1].TranslatePoint(new Point(),row).X;
                        if (Math.Abs(end-start)>.5) throw new InvalidOperationException("Проверь границу у звезды в списке");
                    }
                }
                if (row!=null || item is ScrollViewer || item is Button || item is CheckBox || item is ComboBox || item is TextBox || item is PasswordBox) {
                    var box=new Rect(item.TranslatePoint(new Point(),root),item.RenderSize);
                    box.Intersect(clip);
                    if (box.IsEmpty) return;
                    if (item is ScrollViewer) clip=box;
                    else { if (box.Width>2 && box.Height>2) boxes.Add(box); return; }
                }
            }
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
                CollectControls(root,VisualTreeHelper.GetChild(element,i),clip,boxes);
        }
        bool SweepLocked { get { return sweepLock.Active; } }
        void LockSweep()
        {
            CancelVpnBackground();
            sweepLock.Begin();
            var root=(Grid)Window.Content;
            foreach (UIElement child in root.Children) { lockedElements[child]=child.IsEnabled; child.IsEnabled=false; }
            sweepOverlayCancel=new Button { Content="Отменить подбор",Style=(Style)Window.FindResource("Tonal"),
                MinHeight=46,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,14,0,0),IsDefault=true };
            sweepOverlayCancel.Click+=(s,e)=>CancelSweep();
            sweepOverlay=new Border { Background=Tone("CanvasBrush"),Child=BuildSweepBoard() };
            Grid.SetRowSpan(sweepOverlay,root.RowDefinitions.Count); Panel.SetZIndex(sweepOverlay,1000); root.Children.Add(sweepOverlay); sweepOverlayCancel.Focus(); TabFade(sweepOverlay);
        }
        void UnlockSweep()
        {
            if (sweepOverlay!=null) ((Grid)Window.Content).Children.Remove(sweepOverlay);
            foreach (var pair in lockedElements) pair.Key.IsEnabled=pair.Value;
            lockedElements.Clear(); sweepOverlay=null; sweepOverlayCancel=null; sweepOverlayProgress=null; sweepMeter=null;
            sweepSites.Clear(); sweepRound=null; sweepName=null; sweepSiteCount=null; sweepPercent=null; sweepSummary=null; sweepSiteList=null; sweepSiteScroll=null;
            sweepLock.End();
            EnterPage(true);
        }
        void CancelSweep()
        {
            if (!sweepLock.Cancel()) return;
            if (sweepOverlayCancel!=null) { sweepOverlayCancel.IsEnabled=false; sweepOverlayCancel.Content="Завершаем проверку…"; }
            if (sweepOverlayProgress!=null) sweepOverlayProgress.Text="Сохраняем результаты и возвращаем прежнее подключение. Подожди немного.";
            if (sweepMeter!=null) sweepMeter.IsIndeterminate=true;
            if (sweepPercent!=null) sweepPercent.Text="";
            if (sweepSummary!=null) sweepSummary.Text="Останавливаем оставшиеся запросы…";
            if (operation!=null) operation.Cancel();
        }
        void SweepKey(object sender,KeyEventArgs e)
        {
            if (!SweepLocked) return;
            if (e.Key==Key.Tab) return;
            if (e.Key==Key.Escape || e.Key==Key.Enter || e.Key==Key.Space) CancelSweep();
            e.Handled=true;
        }
        void CheckBundleLocation()
        {
            if (preview || preparingBundle) return;
            ApplyBundleProblem(Bundle.RuntimeProblem(Root));
        }
        void ApplyBundleProblem(string problem)
        {
            if (preview || preparingBundle) return;
            string previous=bundleProblem; bundleProblem=problem;
            if (bundleProblem==null) { notifiedBundleRoot=null; if (previous!=null && setupVisible && setupStep==1 && !busy) { Reload(); RenderSetup(); } return; }
            if (busy) { if (operation!=null) { if (SweepLocked) CancelSweep(); else operation.Cancel(); } return; }
            if (Window.OwnedWindows.Cast<Window>().Any(w=>w.IsVisible)) return;
            if (!setupVisible || setupStep!=1) StartSetup();
            if (!Window.IsVisible && tray!=null && notifiedBundleRoot!=Root) tray.ShowBalloonTip(6000,"Выбери набор Flowseal","Папка набора недоступна. Открой Zapret и укажи её новое расположение.",System.Windows.Forms.ToolTipIcon.Warning);
            notifiedBundleRoot=Root;
        }
        public void PreviewSweepLock(bool enabled)
        {
            if (!preview) throw new InvalidOperationException();
            if (enabled) {
                Navigate("Tests"); LockSweep();
                var sample=Bundle.Targets(Root).Take(8).ToList();
                sweepTotal=25; sweepStep=8;
                int pass=PrepareSweepPass("general (ALT8)",sample,false);
                sweepOverlayProgress.Text="Проверяем сайты с этой стратегией.";
                foreach (var target in sample.Take(6)) ObserveSweepTarget(pass,target,null);
                for (int i=0;i<3;i++) {
                    var item=sample[i];
                    ObserveSweepTarget(pass,item,new StandardRow { Name=item.Name, Ping="32 ms", Checks=new List<ProtocolCheck> {
                        new ProtocolCheck { Status="OK" },new ProtocolCheck { Status=i==1 ? "ERROR" : "OK" }
                    }});
                }
                ObserveSweepTarget(pass-1,sample[3],new StandardRow());
                ObserveSweepTarget(pass,sample[0],new StandardRow());
                if (sweepDone!=3 || sweepActive!=3 || sweepAnswered!=3) throw new InvalidOperationException("Счётчик адресов ошибся.");
                Navigate("Settings");
                if (currentPage!="Tests" || Find<Button>("NavSettings").IsEnabled || !sweepOverlayCancel.IsEnabled) throw new InvalidOperationException("Блокировка интерфейса не сработала.");
            } else { CancelSweep(); CancelSweep(); if (!SweepLocked || !sweepLock.Cancelling || sweepOverlayCancel.IsEnabled || Find<Button>("NavSettings").IsEnabled) throw new InvalidOperationException("Отмена слишком рано разблокировала интерфейс."); UnlockSweep(); sweepTotal=0; RenderResults(); if (!Find<Button>("NavSettings").IsEnabled) throw new InvalidOperationException("Интерфейс не разблокирован."); }
        }
        public void PreviewSetupVpn()
        {
            if (!preview) throw new InvalidOperationException();
            var demo=VpnImport.Parse("trojan://demo@fi.example:443#FI","Пример подписки",null);
            vpnProfiles.Sources.Add(demo); vpnProfiles.Selected=demo.Nodes[0].Key;
            setupMode="Both";
            PreviewSetup(3);
        }
        void PreviewSetupButton(string name)
        {
            var button=actions.Single(b=>b.Content is TextBlock && ((TextBlock)b.Content).Text==name);
            if (!button.IsEnabled || button.Visibility!=Visibility.Visible) throw new InvalidOperationException(name+" недоступно");
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        public void PreviewSetupSafety()
        {
            if (!preview) throw new InvalidOperationException();
            int version=settings.SetupVersion;
            string mode=settings.ConnectionMode;
            PreviewSetup(3);
            PreviewSetupButton("Пропустить");
            if (setupStep!=4 || settings.ConnectionMode!=mode) throw new InvalidOperationException("Пропуск изменил режим.");
            PreviewSetupButton("На главную");
            if (setupVisible || currentPage!="Home") throw new InvalidOperationException("Мастер остался открыт.");
            PreviewSetup(2); PreviewSetupButton("Пропустить");
            if (setupStep!=3) throw new InvalidOperationException("Не удалось пропустить обновления.");
            setupMode="Both"; PreviewSetup(3); PreviewSetupButton("Продолжить");
            if (setupStep!=4 || settings.ConnectionMode!="Both") throw new InvalidOperationException("Не сохранён режим подключения.");
            settings.ConnectionMode=mode;
            vpnProfiles=new VpnProfiles();
            foreach (int step in new[]{1,2,3,4}) {
                setupVisible=true; setupStep=step; FinishSetup(false);
                if (setupVisible || currentPage!="Home" || busy) throw new InvalidOperationException("Необязательные шаги не удалось пропустить.");
            }
            settings.SetupVersion=version;
            settings.Root=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Zapret-missing-example-"+Guid.NewGuid().ToString("N"));
            bundleProblem=Bundle.RuntimeProblem(Root); setupVisible=true; setupStep=1; RenderSetup();
        }
        public void PreviewSkipSetup()
        {
            if (!preview || Ready) throw new InvalidOperationException();
            PreviewSetupButton("Пропустить всё и открыть главную");
            if (!Ready || setupVisible || currentPage!="Home" || busy || selected==null || settings.SetupVersion!=1)
                throw new InvalidOperationException("Быстрый старт не подключил встроенный набор.");
        }
    }
}
