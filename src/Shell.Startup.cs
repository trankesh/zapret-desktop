using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ZapretDesktop
{
    internal static class ConnectionStart
    {
        internal static async Task<string> Run(string mode,bool zapretRunning,Func<Task> startVpn,Func<Task> startZapret,Action stopVpn,CancellationToken token=default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            if (mode!="Vpn" && mode!="Zapret" && mode!="Both") throw new InvalidOperationException("Выбери режим на главной.");
            if (mode=="Vpn" && zapretRunning) throw new InvalidOperationException("Сначала отключи Zapret.");
            if (mode=="Vpn") { await startVpn(); return null; }
            if (mode=="Zapret") { if (!zapretRunning) await startZapret(); return null; }
            Exception vpnError=null;
            try { await startVpn(); }
            catch (Exception error) { token.ThrowIfCancellationRequested(); vpnError=error; }
            try {
                token.ThrowIfCancellationRequested();
                if (!zapretRunning) await startZapret();
            } catch (Exception error) {
                if (token.IsCancellationRequested) {
                    if (vpnError==null) stopVpn();
                    token.ThrowIfCancellationRequested();
                }
                if (vpnError!=null) throw new InvalidOperationException("Не удалось подключиться.\nVPN: "+vpnError.Message+"\nZapret: "+error.Message);
                return "Zapret не запустился. "+error.Message;
            }
            return vpnError==null ? null : "VPN не запустился. "+vpnError.Message;
        }
    }

    public sealed partial class Shell
    {
        Button homeSelector;
        TextBlock sessionDuration;
        static string ElapsedCaption(TimeSpan value)
        {
            return ((int)value.TotalHours).ToString("00")+":"+value.Minutes.ToString("00")+":"+value.Seconds.ToString("00");
        }
        // The lifetime of the connection is independent of the current page.
        // Count from activation (or discovery of our running service), not from
        // the most recent navigation, tray restore or VPN endpoint change.
        readonly System.Diagnostics.Stopwatch connectionSession=new System.Diagnostics.Stopwatch();
        TimeSpan sessionLead;
        System.Windows.Threading.DispatcherTimer sessionTick;
        void UnbindSessionClock()
        {
            if (sessionTick!=null) sessionTick.Stop();
            sessionDuration=null;
        }
        void BindSessionClock()
        {
            connect.ApplyTemplate();
            var text=sessionDuration=(TextBlock)connect.Template.FindName("SessionClock",connect);
            Typography.SetNumeralAlignment(text,FontNumeralAlignment.Tabular);
            if (!preview) AttachSessionTimer(text);
        }
        void AttachSessionTimer(TextBlock text)
        {
            if (sessionTick==null) {
                sessionTick=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background,Window.Dispatcher);
                sessionTick.Tick+=(s,e)=>UpdateSessionClock();
            }
            text.IsVisibleChanged+=(s,e)=>{ if (text==sessionDuration) UpdateSessionClock(); };
        }
        void UpdateSessionClock()
        {
            if (sessionTick==null) return;
            sessionTick.Stop();
            if (!connectionSession.IsRunning || sessionDuration==null || !sessionDuration.IsVisible || sessionDuration.Tag==null) return;
            TimeSpan elapsed=sessionLead+connectionSession.Elapsed;
            sessionDuration.Text=ElapsedCaption(elapsed);
            sessionTick.Interval=TimeSpan.FromMilliseconds(1001-elapsed.Milliseconds);
            sessionTick.Start();
        }
        void SetSessionVisible(bool show)
        {
            var text=sessionDuration;
            if (text==null || (text.Tag!=null)==show) return;
            text.Tag=show ? "Timing" : null;
            var label=(StackPanel)connect.Template.FindName("PowerLabel",connect);
            var position=label.RenderTransform as TranslateTransform;
            if (position==null || position.IsFrozen) label.RenderTransform=position=new TranslateTransform();
            double start=position.Y,opacity=text.Opacity;
            position.Play(TranslateTransform.YProperty,null);
            position.Y=show ? -13 : 0;
            text.Play(UIElement.OpacityProperty,null);
            text.Opacity=show ? 1 : 0;
            if (show) {
                text.Text=ElapsedCaption(sessionLead+connectionSession.Elapsed);
                text.Visibility=Visibility.Visible;
            }
            UpdateSessionClock();
            if (Motion && connect.IsVisible && connect.IsLoaded) {
                position.Play(TranslateTransform.YProperty,Glide(start,position.Y,show ? 260 : 175,false));
                var fade=Glide(opacity,text.Opacity,show ? 245 : 95,false);
                if (!show) fade.Completed+=(s,e)=>{ if (text.Tag==null) text.Visibility=Visibility.Collapsed; };
                text.Play(UIElement.OpacityProperty,fade);
            } else if (!show) text.Visibility=Visibility.Collapsed;
        }
        void TrackSession(bool zapretUp,bool vpnUp)
        {
            bool online=zapretUp || vpnUp;
            if (!connectionChanging && !SweepLocked) {
                if (online && !connectionSession.IsRunning) {
                    sessionLead=vpnUp ? vpn.Session.Elapsed : TimeSpan.Zero;
                    connectionSession.Start();
                } else if (!online) {
                    connectionSession.Reset();
                    sessionLead=TimeSpan.Zero;
                }
            }
            SetSessionVisible(online && !connectionChanging && !SweepLocked && !(vpn.Locked && !vpnUp));
        }
        bool combinedSession;
        string partialTitle,partialDetail;
        void ClearCombinedSession()
        {
            combinedSession=false; partialTitle=null; partialDetail=null;
        }
        void CheckCombinedSession(bool zapretUp,bool vpnUp)
        {
            if (!combinedSession || connectionChanging || busy || SweepLocked || sessionEnding) return;
            if (!zapretUp && !vpnUp) {
                ClearCombinedSession();
                return;
            }
            if (zapretUp && vpnUp) { partialTitle=null; partialDetail=null; return; }
            string title=vpnUp ? "Работает только VPN" : "Работает только Zapret";
            if (partialTitle==title) return;
            string reason=(partialTitle==null ? partialDetail : null) ?? (vpnUp ? "Zapret остановился." : "VPN отключился.");
            partialTitle=title;
            partialDetail=reason+(vpnUp ? "" : vpn.Locked ? " Kill Switch блокирует сеть." : " Трафик может идти напрямую.");
            AddLog(title+". "+partialDetail);
            if (tray!=null) tray.ShowBalloonTip(7000,title,partialDetail,System.Windows.Forms.ToolTipIcon.Warning);
        }
        void ShowConnectionState(bool zapretUp,bool vpnUp,bool external)
        {
            CheckCombinedSession(zapretUp,vpnUp);
            TrackSession(zapretUp,vpnUp);
            if (liveState==null) return;
            liveState.Text=partialTitle ?? (vpnUp ? (zapretUp ? "Zapret и VPN включены" : "Включён только VPN") :
                zapretUp ? "Zapret работает" : external ? "Zapret запущен другой программой" : "Готов к запуску");
            if (connectionChanging) liveState.Text=disconnecting ? "Завершаем сеанс" :
                WantVpn ? (WantZapret ? "Запуск Zapret и VPN" : "Запуск VPN") : "Запуск стратегии";
            if (vpn.Locked && !vpnUp) liveState.Text="Kill Switch · сеть заблокирована";
            liveState.Foreground=partialTitle!=null || vpn.Locked && !vpnUp ? Color("#FFCD87") : Muted;
            liveState.ToolTip=partialDetail;
        }
        internal void PreviewPartialConnection()
        {
            if (!preview) throw new InvalidOperationException();
            combinedSession=true;
            ShowConnectionState(false,true,false);
            if (liveState.Text!="Работает только VPN") throw new InvalidOperationException("Нет предупреждения о сбое Zapret.");
            ShowConnectionState(true,true,false);
            if (partialTitle!=null) throw new InvalidOperationException("Предупреждение осталось после восстановления.");
            PreviewActiveButton();
            ShowConnectionState(true,false,false);
            if (liveState.Text!="Работает только Zapret" || !partialDetail.Contains("напрямую"))
                throw new InvalidOperationException("Нет предупреждения о сбое VPN.");
            ClearCombinedSession();
        }
        internal void PreviewSelectorHover()
        {
            if (!preview) throw new InvalidOperationException();
            var state=(Border)homeSelector.Template.FindName("State",homeSelector);
            state.Opacity=0.08;
            if (((StackPanel)homeSelector.Content).Children.Count!=2 || homeSelector.ActualWidth<280)
                throw new InvalidOperationException("Проверь область выбора стратегии и сервера.");
        }

        public void ApplyStartup()
        {
            if (preview || setupVisible || startInTray) return;
            startInTray=true;
            Window.Loaded+=ConnectAtLogin;
            Window.WindowState=WindowState.Minimized;
        }
        async void ConnectAtLogin(object sender,RoutedEventArgs e)
        {
            Window.Loaded-=ConnectAtLogin;
            if (busy || setupVisible || vpn.Engaged || engine.Running || windowClosed) return;
            await Guard(async token=>{
                try { await ChangeConnection(token,true); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { StartupMessage("Не удалось подключиться при входе. "+error.Message); }
            },true);
        }
        void StartupMessage(string text)
        {
            RecordStartupNotice(text);
            if (tray!=null) tray.ShowBalloonTip(6000,"Zapret",text,System.Windows.Forms.ToolTipIcon.Warning);
        }

        Border StartupCard()
        {
            string exe=ApplicationPaths.SourceExecutable;
            bool scheduled=!preview && AutoStart.Enabled(exe);
            string readError=preview ? null : AutoStart.ReadError;
            bool legacy=!preview && AutoStart.BypassEnabled(Root);
            var toggle=new CheckBox { IsChecked=scheduled || legacy,IsEnabled=readError==null && !busy };
            string mode=WantVpn ? (WantZapret ? "Вместе" : "VPN") : "Zapret";
            var row=(FrameworkElement)ToggleRow("Подключаться с Windows",
                "Программа откроется в трее и включит последний режим. Сейчас выбран «"+mode+"».",toggle);
            var body=Stack(row);
            if (legacy) body.Children.Add(Text("Включён старый запуск службы. Выключи и снова включи переключатель, чтобы использовать режим с главной.",14,Muted));
            if (readError!=null) {
                body.Children.Add(Text("Не удалось проверить автозапуск. "+readError,14,Muted));
                body.Children.Add(Wide("Проверить снова",()=>{ if (setupVisible) RenderSetup(); else Navigate("Settings"); }));
            }
            if (!String.IsNullOrWhiteSpace(startupHint)) body.Children.Add(Text(startupHint,14,Muted));
            toggle.Click+=async (sender,e)=>{
                if (preview || busy) { toggle.IsChecked=scheduled || legacy; return; }
                bool enabled=toggle.IsChecked==true;
                toggle.IsEnabled=false;
                await Guard(async token=>{
                    if (enabled) {
                        NeedBundle();
                        if (!WantZapret && vpnProfiles.Current==null) throw new InvalidOperationException("Сначала выбери VPN-сервер или режим «Zapret» на главной.");
                        if (!WantZapret && !vpnProfiles.AllTraffic && !HasVpnRoutes()) throw new InvalidOperationException("Сначала выбери сайты или приложения для VPN в «Маршрутах» или включи VPN для всего трафика.");
                        if (!WantVpn && selected==null) throw new InvalidOperationException("Сначала выбери стратегию.");
                        settings.ConnectionMode=ChosenMode;
                        if (WantZapret && selected!=null) settings.Strategy=selected.Name;
                        Save();
                    }
                    // Retire only the previous automatic service for this bundle. Leave the current session alone.
                    if (!enabled && AutoStart.BypassEnabled(Root))
                        await Engine.RunTool("sc.exe",new[]{"config","zapret","start=","demand"},token);
                    AutoStart.Set(exe,enabled);
                    startupHint=null;
                    AddLog(enabled ? "Автоподключение включено." : "Автоподключение выключено.");
                },true);
                if (setupVisible) RenderSetup();
                else if (currentPage=="Settings") Navigate("Settings");
            };
            return Card(body);
        }
    }
}
