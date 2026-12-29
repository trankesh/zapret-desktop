using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        Forms.NotifyIcon tray;
        Forms.ContextMenuStrip trayMenu;
        Icon trayIcon;
        bool forceExit, sessionEnding, windowClosed, exitPending, startInTray, trayHintShown;
        void InitializeTray(bool visible = true)
        {
            Window.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Zapret;component/icons/app.ico"));
            trayIcon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location) ?? (Icon)SystemIcons.Application.Clone();
            trayMenu = new Forms.ContextMenuStrip { Renderer = new TrayRenderer(), ShowImageMargin = false, BackColor = System.Drawing.Color.FromArgb(21, 21, 24), ForeColor = System.Drawing.Color.FromArgb(230, 230, 237) };
            var service = new Forms.ToolStripMenuItem { Enabled = false };
            var state = new Forms.ToolStripMenuItem { Enabled = false };
            var config = new Forms.ToolStripMenuItem { Enabled = false };
            var tunnel=new Forms.ToolStripMenuItem { Enabled=false };
            trayMenu.Items.Add(service); trayMenu.Items.Add(state); trayMenu.Items.Add(config); trayMenu.Items.Add(tunnel); trayMenu.Items.Add(new Forms.ToolStripSeparator());
            var open = new Forms.ToolStripMenuItem("Открыть Zapret"); open.Click += (s, e) => ShowFromTray(); trayMenu.Items.Add(open);
            var servers = new Forms.ToolStripMenuItem("Сервер VPN");
            var manage = new Forms.ToolStripMenuItem("Подписки VPN");
            manage.Click+=(s,e)=>{ if (!CanManageTrayVpn) return; ShowFromTray(); ShowSettings(SettingsTab.Vpn); };
            servers.DropDownOpening+=(s,e)=>BuildServerTray(servers);
            trayMenu.Items.Add(servers); trayMenu.Items.Add(manage);
            var cancelSweep = new Forms.ToolStripMenuItem("Отменить автоподбор"); cancelSweep.Click += (s,e)=>CancelSweep(); trayMenu.Items.Add(cancelSweep);
            var stop = new Forms.ToolStripMenuItem("Выключить обход"); stop.Click += async (s, e) => await Guard(async token => {
                CancelVpnBackground(); ClearCombinedSession();
                await vpn.StopAsync();
                if (engine.Running) await engine.StopAsync();
                else if (Engine.ServiceState() == "Running" && Engine.ServiceMatches(Root)) { await Engine.ServiceAction(Root, "stop", token); AddLog("Служба остановлена из трея."); }
            }, true); trayMenu.Items.Add(stop);
            trayMenu.Items.Add(new Forms.ToolStripSeparator());
            var exit = new Forms.ToolStripMenuItem("Выйти из приложения"); exit.Click += async (s, e) => await ExitApplication(); trayMenu.Items.Add(exit);
            trayMenu.Opening += (s, e) => {
                string status = Engine.ServiceState(); bool active = engine.Running || status == "Running";
                service.Text = "Служба: " + ServiceLabel(status);
                state.Text = partialTitle ?? ("Обход: " + (active ? "работает" : Engine.AnyWinws() ? "внешний процесс" : "выключен"));
                state.ToolTipText=partialDetail ?? "";
                string strategy = engine.Running ? engine.Active.Name : selected == null ? "не выбран" : selected.Name;
                if (status == "Running") using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret")) {
                    if (key != null) strategy = Convert.ToString(key.GetValue("zapret-discord-youtube", strategy));
                }
                config.Text = "Конфиг: " + strategy;
                var node=vpn.Running ? vpn.ActiveNode : vpnProfiles.Current;
                string serverName=node==null ? "" : ServerName(node).Replace("&","&&");
                string delay=DelayCaption(node);
                tunnel.Text=vpn.Running ? "VPN · "+serverName+(delay=="" ? "" : " · "+delay) :
                    vpn.Locked ? "Kill Switch · сеть заблокирована" : "VPN выключен";
                servers.Visible=vpnProfiles.Sources.Count!=0 && !setupVisible;
                servers.Enabled=CanManageTrayVpn && (!vpn.Locked || vpn.Running);
                manage.Visible=!setupVisible; manage.Enabled=CanManageTrayVpn;
                if (servers.DropDownItems.Count==0) servers.DropDownItems.Add("Серверы");
                stop.Enabled = !busy && (vpn.Engaged || engine.Running || status == "Running" && !String.IsNullOrWhiteSpace(Root) && Engine.ServiceMatches(Root));
                exit.Enabled = !exitPending && !SweepLocked;
                cancelSweep.Visible=SweepLocked; cancelSweep.Enabled=SweepLocked && !sweepLock.Cancelling;
                open.Text=SweepLocked ? "Показать автоподбор" : "Открыть Zapret";
                string tip=vpn.Running ? (active ? "Zapret + VPN" : "VPN")+" · "+ServerName(node) :
                    vpn.Locked ? "Kill Switch · сеть заблокирована" : "Zapret · " + (active ? "работает" : "выключен") + " · " + strategy;
                tray.Text = tip.Length > 63 ? tip.Substring(0, 62).TrimEnd()+"…" : tip;
            };
            tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "Zapret", ContextMenuStrip = trayMenu, Visible = visible };
            tray.DoubleClick += (s, e) => ShowFromTray();
            Window.StateChanged += (s, e) => { if (SweepLocked && Window.WindowState!=WindowState.Normal) { Window.WindowState=WindowState.Normal; return; } if (Window.WindowState == WindowState.Minimized && !setupVisible) HideToTray(); };
            Window.Loaded += (s, e) => { if (startInTray && !setupVisible) HideToTray(); };
            Application.Current.SessionEnding += (s, e) => { sessionEnding = true; forceExit = true; if (operation != null) operation.Cancel(); };
        }
        bool CanManageTrayVpn
        {
            get { return !busy && !editingVpn && !SweepLocked && !setupVisible && !windowClosed && !exitPending && !sessionEnding && !refreshInProgress; }
        }
        void BuildServerTray(Forms.ToolStripMenuItem menu)
        {
            for (int i=menu.DropDownItems.Count-1;i>=0;i--) {
                var previous=menu.DropDownItems[i]; menu.DropDownItems.RemoveAt(i); previous.Dispose();
            }
            var active=vpn.Running ? vpn.ActiveNode : vpnProfiles.Current;
            var favorites=vpnProfiles.Favorites;
            var choices=vpnProfiles.Sources.SelectMany(s=>s.Nodes)
                .Where(n=>favorites.Contains(n.Key) || active!=null && active.Key==n.Key)
                .OrderByDescending(n=>active!=null && active.Key==n.Key).ThenBy(LatencyOrder).Take(9).ToArray();
            foreach (var choice in choices) {
                var node=choice;
                string label=ServerName(node);
                if (label.Length>38) label=label.Substring(0,37)+"…";
                int delay;
                if (DisplayDelays.TryGetValue(node.Key,out delay) && delay>0) label+=" · "+delay+" мс";
                var item=new Forms.ToolStripMenuItem(label.Replace("&","&&"));
                item.Checked=active!=null && active.Key==node.Key && active.SameSettings(node.Outbound);
                item.ToolTipText=node.Protocol+" · "+vpnProfiles.SourceOf(node.Key).Name;
                item.Click+=async (s,e)=>{
                    if (!CanManageTrayVpn || item.Checked) return;
                    bool live=vpn.Running;
                    await SelectVpnServer(node);
                    if (tray==null || windowClosed) return;
                    bool ok=vpnProfiles.Selected==node.Key && (!live || vpn.Running && vpn.ActiveNode.SameSettings(node.Outbound));
                    tray.ShowBalloonTip(3500,ok ? live ? "Сервер VPN сменён" : "Сервер выбран" : "Смена сервера",
                        ok ? ServerName(node) : pickerNotice ?? "Проверь сервер в приложении.",
                        ok ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
                };
                menu.DropDownItems.Add(item);
            }
            if (choices.Length>0) menu.DropDownItems.Add(new Forms.ToolStripSeparator());
            var all=new Forms.ToolStripMenuItem("Все серверы…");
            all.Click+=(s,e)=>{
                if (!CanManageTrayVpn) return;
                ShowFromTray(); Navigate("Home");
                if (currentPage=="Home") { Window.UpdateLayout(); OpenStrategySheet(); OpenVpnPicker(); }
            };
            menu.DropDownItems.Add(all);
        }

        public void PreviewTray()
        {
            if (!preview) throw new InvalidOperationException();
            InitializeTray(false);
            if (tray.Icon == null || trayMenu.Items.Count < 8) throw new InvalidOperationException("Не удалось создать иконку и меню трея.");
        }
        public void ShowFromTray()
        {
            if (!Window.Dispatcher.CheckAccess()) { Window.Dispatcher.BeginInvoke(new Action(ShowFromTray)); return; }
            if (windowClosed) return;
            bool restoring=!Window.IsVisible;
            startInTray = false; Window.Show(); Window.WindowState = WindowState.Normal; Window.Activate();
            if (restoring && !SweepLocked) EnterPage(false);
        }
        void HideToTray()
        {
            if (SweepLocked) return;
            if (tray == null) return;
            Window.Hide(); Save();
            if (!trayHintShown && !startInTray) { tray.ShowBalloonTip(2500, "Zapret в трее", "Двойной щелчок — открыть. Правая кнопка — статус и управление.", Forms.ToolTipIcon.Info); trayHintShown = true; }
        }
        async Task ExitApplication()
        {
            if (SweepLocked && !sessionEnding) { ShowFromTray(); return; }
            if (exitPending || preview) return;
            exitPending = true;
            CancelVpnBackground();
            try {
                if (operation != null) operation.Cancel();
                for (int i = 0; busy && i < 300; i++) await Task.Delay(100);
                if (busy) { ShowFromTray(); MessageBox.Show(Window, "Операция ещё завершается. Повторите выход через несколько секунд.", "Zapret"); return; }
                if (leaveEditor != null) ShowFromTray();
                forceExit = true; Window.Close();
                if (!windowClosed) forceExit = false;
            }
            finally { exitPending = false; }
        }
        void DisposeTray()
        {
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            if (trayMenu != null) { trayMenu.Dispose(); trayMenu = null; }
            if (trayIcon != null) { trayIcon.Dispose(); trayIcon = null; }
        }
        sealed class TrayColors : Forms.ProfessionalColorTable
        {
            public override System.Drawing.Color ToolStripDropDownBackground { get { return System.Drawing.Color.FromArgb(21, 21, 24); } }
            public override System.Drawing.Color MenuBorder { get { return System.Drawing.Color.FromArgb(54, 54, 62); } }
            public override System.Drawing.Color MenuItemSelected { get { return System.Drawing.Color.FromArgb(48, 48, 55); } }
            public override System.Drawing.Color MenuItemBorder { get { return System.Drawing.Color.FromArgb(64, 64, 72); } }
            public override System.Drawing.Color SeparatorDark { get { return System.Drawing.Color.FromArgb(54, 54, 62); } }
            public override System.Drawing.Color SeparatorLight { get { return System.Drawing.Color.FromArgb(54, 54, 62); } }
        }
        sealed class TrayRenderer : Forms.ToolStripProfessionalRenderer
        {
            public TrayRenderer() : base(new TrayColors()) { RoundedEdges = false; }
            protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? System.Drawing.Color.FromArgb(230, 230, 237) : System.Drawing.Color.FromArgb(160, 160, 172);
                base.OnRenderItemText(e);
            }
        }
    }
}
