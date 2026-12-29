using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ZapretDesktop;

// Exercise the real event handlers with a synthetic preview bundle only.
static class DesktopFixture
{
    static Shell shell;
    static Window main;
    static void Check(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:FrameworkElement
    {
        if (root is UIElement && !((UIElement)root).IsVisible) yield break;
        if (root is T) yield return (T)root;
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach (var child in Find<T>(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
    static T Field<T>(string name)
    {
        return (T)typeof(Shell).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(shell);
    }
    static Button Match(Window w,string text)
    {
        w.UpdateLayout();
        return Find<Button>(w).FirstOrDefault(b=>Find<TextBlock>(b).Any(t=>t.Text==text));
    }
    static Button Require(Window w,string text)
    {
        var b=Match(w,text);
        if (b==null) throw new InvalidOperationException("Missing button "+text+" / "+w.Title);
        return b;
    }
    static void Click(Window w,string text)
    {
        var b=Require(w,text);
        Check(b.IsEnabled,"Disabled control: "+text);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (w.IsVisible) w.UpdateLayout();
    }
    static void Type(Window w,string value)
    {
        var field=Find<TextBox>(w).Single(t=>!t.IsReadOnly);
        field.Text=value; w.UpdateLayout();
    }
    static void Modal(Window parent,string caption,Action<Window> check)
    {
        Exception error=null;
        bool started=false;
        var pending=parent.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            var modal=parent.OwnedWindows.Cast<Window>().FirstOrDefault(d=>d.IsVisible);
            try {
                Check(modal!=null,"Dialog not shown: "+caption);
                started=true;
                modal.UpdateLayout();
                Check(modal.Left<0 && !modal.ShowInTaskbar,"Test must not show a real window");
                check(modal);
            } catch (Exception ex) {error=ex;}
            finally { if (modal!=null && modal.IsVisible) modal.Close(); }
        }));
        Click(parent,caption);
        if (!started) pending.Abort();
        if (error!=null) throw new InvalidOperationException("In "+caption,error);
        Check(started,"Action did not open dialog: "+caption);
    }
    static void CheckRoutes()
    {
        shell.Navigate("Routes");
        Check(Match(main,"Сохранить изменения")==null,"Initial footer");
        foreach (string tab in new[]{"Приложения","Мои домены","Сервисы","Реестры"}) {
            Click(main,tab);
            var text=Find<TextBlock>(Require(main,tab)).Single(t=>t.Text==tab);
            var size=new FormattedText(text.Text,System.Globalization.CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
                new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,text.Foreground,VisualTreeHelper.GetDpi(text).PixelsPerDip);
            Check(text.ActualWidth+.5>=size.Width && text.ActualHeight>=size.Height-1,tab+" clipped");
        }
        Click(main,"Приложения");
        Modal(main,"Добавить приложение",picker=>{
            Check(Match(picker,"Google Chrome")!=null,"Installed list not loaded");
            Type(picker,"CHROME.EXE");
            Check(Match(picker,"Google Chrome")!=null && Match(picker,"Firefox")==null,"EXE filtering");
            Type(picker,"firefox");
            Modal(picker,"Firefox",rule=>{
                Click(rule,"Через VPN");
                Click(rule,"Добавить");
            });
        });
        Check(Match(main,"Сохранить изменения")!=null && Match(main,"Firefox")!=null,"Missing rule or footer");
        Check(Find<Image>(Require(main,"Firefox")).Any(i=>i.Source!=null),"Missing application icon");
        Modal(main,"Firefox",rule=>{Click(rule,"Напрямую");Click(rule,"Применить");});
        Check(AutomationProperties.GetName(Require(main,"Firefox")).Contains("Напрямую"),"Edited route not applied");
        Modal(main,"Firefox",rule=>Click(rule,"Убрать правило"));
        Check(Match(main,"Сохранить изменения")==null,"Undo should clear footer");
        Modal(main,"Добавить приложение",picker=>{
            Type(picker,"steamwebhelper");
            Check(Match(picker,"steamwebhelper.exe")==null,"Expected process-only app");
            Click(picker,"Искать среди процессов");
            Type(picker,"Steam Web Helper");
            Check(Match(picker,"steamwebhelper.exe")!=null,"Process filter must match the visible title");
            Modal(picker,"steamwebhelper.exe",rule=>{ Click(rule,"Через Zapret"); Click(rule,"Добавить"); });
        });
        Check(Match(main,"steamwebhelper.exe")!=null,"Missing selected process");
        Click(main,"Отменить правки");
        Check(Match(main,"Сохранить изменения")==null,"Cancel did not hide footer");
        Modal(main,"Добавить приложение",picker=>{
            Modal(picker,"Ввести имя",rule=>{
                Type(rule,@"C:\fixture\app.exe"); Click(rule,"Добавить");
                Check(Find<TextBlock>(rule).Any(t=>t.Text.Contains("без пути")),"Path was accepted");
                Type(rule,"new-process.exe");
                Click(rule,"Добавить");
            });
        });
        Check(Match(main,"new-process.exe")!=null,"Manual rule missing");
        Click(main,"Сохранить изменения");
        var rules=Path.Combine(Field<Settings>("settings").Root,"lists","routes-apps.tsv");
        Check(Match(main,"Сохранить изменения")==null &&
            File.ReadAllText(rules).Trim()=="new-process.exe\tZapret","Save did not persist the app rule");
        shell.Navigate("Home"); shell.Navigate("Routes");
        Click(main,"Приложения");
        Check(Match(main,"new-process.exe")!=null,"Rule missing after reopening routes");
        Modal(main,"new-process.exe",rule=>{ Click(rule,"Через VPN"); Click(rule,"Применить"); });
        Click(main,"Сохранить изменения");
        Check(File.ReadAllText(rules).Trim()=="new-process.exe\tVpn","Edited route was not saved");
        Modal(main,"new-process.exe",rule=>Click(rule,"Убрать правило"));
        Click(main,"Сохранить изменения");
        Check(File.ReadAllText(rules).Length==0 && Match(main,"Сохранить изменения")==null,"Removal not saved");
        Console.WriteLine("PASS routes, full labels, filters, app icons, process lookup, manual entry, validation, save, reopen, edit, removal and undo");
    }
    static void CheckStrategies()
    {
        shell.Navigate("Settings");
        Click(main,"Zapret");
        Click(main,"Настроить стратегию");
        var initial=Field<Strategy>("selected").Name;
        Modal(main,initial,dialog=>{
            Type(dialog,"ALT2");
            Click(dialog,"general (ALT2)");
        });
        Check(Field<Strategy>("selected").Name==initial,"Browsing changed startup strategy");
        Modal(main,"general (ALT2)",dialog=>Click(dialog,initial));
        Check(Match(main,"Сохранить")==null,"Initial packet editor dirty");
        Modal(main,"YouTube / Google · QUIC",dialog=>{
            Type(dialog,"google 2");
            Click(dialog,"Google 2"); Click(dialog,"Готово");
        });
        Check(Match(main,"Сохранить")!=null && !Require(main,"Проверить стратегию").IsEnabled,"Uncommitted replacement");
        Click(main,"Отменить");
        Check(Match(main,"Сохранить")==null && Require(main,"Проверить стратегию").IsEnabled,"Packet undo failed");
        Modal(main,"Параметры запуска",details=>{
            var parts=Find<Expander>(details).ToArray();
            var discord=parts.Single(p=>Find<TextBlock>(p).Any(t=>t.Text=="Голосовой чат Discord"));
            Check(discord.Content==null && parts.Any(p=>Find<TextBlock>(p).Any(t=>t.Text=="YouTube WS")),"Missing profile labels");
            discord.IsExpanded=true;details.UpdateLayout();
            Check(Find<TextBlock>(discord).Any(t=>t.Text.Contains("--filter-udp=")),"Missing profile data");
        });
        Click(main,"Для всех");
        Modal(main,"YouTube WS",dialog=>{
            Check(!Require(dialog,"Сохранить").IsEnabled,"YouTube WS unchanged");
            Click(dialog,"WS Fake");
            Check(Require(dialog,"Сохранить").IsEnabled,"YouTube WS not staged");
            Click(dialog,"Отмена");
        });
        Click(main,"Для стратегии");
        shell.Navigate("Tests");
        string all="Все стратегии · "+Field<List<Strategy>>("strategies").Count;
        Modal(main,all,w=>{
            Click(w,"Снять все");
            Check(!Require(w,"Готово").IsEnabled,"Empty scope accepted");
            Type(w,"hostfakesplit");
            Check(Match(w,"general (ALT3)")!=null && Match(w,"general (ALT2)")==null,"Picking strategies by method");
            Type(w,"ALT3");
            var option=Require(w,"general (ALT3)");
            Click(w,"general (ALT3)");
            Check(AutomationProperties.GetItemStatus(option)=="Выбрано","Missing checked status");
            Click(w,"general (ALT3)");
            Check(!Require(w,"Готово").IsEnabled,"Could not uncheck strategy");
            Click(w,"general (ALT3)"); Click(w,"Готово");
        });
        var settings=Field<Settings>("settings");
        Check(settings.TestSelectedOnly && settings.TestStrategies.Single()=="general (ALT3)","Subset not saved");
        Modal(main,"Выбранные · 1 из 24",w=>{ Click(w,"Выбрать все"); Click(w,"Готово"); });
        Check(!settings.TestSelectedOnly && settings.TestStrategies.Single()=="general (ALT3)","Returning to all lost subset");
        Modal(main,all,w=>{ Click(w,"Мой список"); Click(w,"Готово"); });
        Check(settings.TestSelectedOnly && settings.TestStrategies.Single()=="general (ALT3)","Restoring subset");
        shell.PreviewSweepLock(true); main.UpdateLayout();
        Check(Find<Button>(main).Count(b=>b.IsEnabled)==1,"User actions unlocked during sweep");
        shell.PreviewSweepLock(false);
        Console.WriteLine("PASS strategy preview and draft undo, common settings, scope changes, remembered subset and modal lock");
    }
    static void CheckStatusRefresh()
    {
        shell.Navigate("Home"); main.UpdateLayout();
        var poll=typeof(Shell).GetMethod("PollStatus",BindingFlags.Instance|BindingFlags.NonPublic);
        var label=Field<TextBlock>("liveState");
        string initial=label.Text;
        for (int i=0;i<2;++i) {
            var task=(System.Threading.Tasks.Task)poll.Invoke(shell,null);
            Check(!task.IsCompleted && Field<bool>("polling"),"Status refresh blocked dispatcher");
            if (i==1) {
                shell.Navigate("Home");
                label=Field<TextBlock>("liveState");
            }
            label.Text="newer";
            var frame=new DispatcherFrame();
            var timeout=new DispatcherTimer {Interval=TimeSpan.FromSeconds(4)};
            timeout.Tick+=(s,e)=>frame.Continue=false;
            task.GetAwaiter().OnCompleted(()=>frame.Continue=false);
            timeout.Start(); Dispatcher.PushFrame(frame); timeout.Stop();
            Check(task.Status==System.Threading.Tasks.TaskStatus.RanToCompletion && !Field<bool>("polling") &&
                label.Text==(i==0 ? initial : "newer"),"Status check #"+i+" / "+task.Status+" / "+label.Text+" / "+task.Exception);
        }
        Console.WriteLine("PASS asynchronous status refresh and stale result protection");
    }
    static void CheckFullRow(Button choose,bool selected)
    {
        var wrapper=(Grid)choose.Parent;
        var card=(Border)wrapper.Parent;
        var edge=wrapper.Children.OfType<Border>().Single(b=>b.Name=="PickerOutline");
        var tint=(Border)wrapper.Children[0];
        var star=wrapper.Children.OfType<Button>().Last();
        var top=edge.TranslatePoint(new Point(),card);
        Check(choose!=star && Grid.GetColumnSpan(edge)==2 && Grid.GetColumnSpan(tint)==2 &&
            Math.Abs(top.X)<1 && Math.Abs(top.Y)<1 && !edge.IsHitTestVisible &&
            Math.Abs(edge.ActualWidth-card.ActualWidth)<1 && Math.Abs(edge.ActualHeight-card.ActualHeight)<1 &&
            Math.Abs(edge.ActualWidth-star.TranslatePoint(new Point(star.ActualWidth,0),card).X)<1 &&
            edge.CornerRadius==card.CornerRadius && edge.BorderThickness.Left==1,"Picker outline must include the star");
        Check((((SolidColorBrush)edge.BorderBrush).Color.A!=0)==selected,"Wrong picker selection outline");
        Check(choose.FocusVisualStyle==null && star.FocusVisualStyle!=null,"Favorite has no distinct keyboard marker");
        var split=star.TranslatePoint(new Point(),card).X;
        var right=choose.TranslatePoint(new Point(choose.ActualWidth,0),card).X;
        Check(Math.Abs(right-split)<.5,"Gap between the picker button and the favorite");
        foreach (var target in new[]{choose,star}) {
            double x=split+(target==choose ? -1 : 1);
            var underPointer=card.InputHitTest(new Point(x,card.ActualHeight/2)) as DependencyObject;
            while (underPointer!=null && !(underPointer is Button)) underPointer=VisualTreeHelper.GetParent(underPointer);
            Check(underPointer==target,"Wrong click target beside the favorite");
            Check(target.Template.Triggers.OfType<Trigger>().All(t=>t.Property!=UIElement.IsKeyboardFocusedProperty),
                "A focused button should not draw a second partial frame");
            var hit=(Border)target.Template.FindName("HitArea",target);
            Check(hit.BorderThickness.Left==0 && hit.BorderThickness.Right==0,"A partial border remains");
            var pressed=typeof(System.Windows.Controls.Primitives.ButtonBase).GetProperty("IsPressed").GetSetMethod(true);
            pressed.Invoke(target,new object[]{true});main.UpdateLayout();
            Check(edge.Background!=null && ((SolidColorBrush)edge.Background).Color.A>0,"Press did not cover the row");
            pressed.Invoke(target,new object[]{false});main.UpdateLayout();
            Check(edge.Background==null,"Pressed state was not cleared");
        }
    }

    static void CheckMintLogo(System.Drawing.Icon icon,string role)
    {
        using (var bitmap=icon.ToBitmap()) {
            int mint=0,white=0,orange=0;
            for (int y=0;y<bitmap.Height;y++) for (int x=0;x<bitmap.Width;x++) {
                var pixel=bitmap.GetPixel(x,y);
                if (pixel.A<160) continue;
                if (pixel.G>160 && pixel.G>pixel.R+30 && pixel.B>pixel.R+25) mint++;
                if (pixel.R>200 && pixel.G>220 && pixel.B>210) white++;
                if (pixel.R>230 && pixel.G>130 && pixel.B<120) orange++;
            }
            Check(bitmap.Width>=16 && mint>=8 && white>=5 && orange==0,role+" no mint artwork");
        }
    }
    static void CheckIcons()
    {
        shell.PreviewTray();
        using (var native=System.Drawing.Icon.ExtractAssociatedIcon(typeof(Shell).Assembly.Location))
            CheckMintLogo(native,"EXE");
        CheckMintLogo(Field<System.Drawing.Icon>("trayIcon"),"Tray");
        var icon=(System.Windows.Media.Imaging.BitmapFrame)main.Icon;
        var frames=icon.Decoder.Frames;
        var sizes=new[]{16,20,24,28,32,36,40,48,56,64,72,80,96,128,192,256};
        Check(sizes.All(size=>frames.Any(f=>f.PixelWidth==size && f.PixelHeight==size)),"Window icon resolution missing");
        foreach (var frame in frames) {
            var pixels=new System.Windows.Media.Imaging.FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
            var bytes=new byte[frame.PixelWidth*frame.PixelHeight*4];
            pixels.CopyPixels(bytes,frame.PixelWidth*4,0);
            int mint=0;
            for(int i=0;i<bytes.Length;i+=4)
                if(bytes[i+3]>160 && bytes[i+1]>160 && bytes[i+1]>bytes[i+2]+30 && bytes[i]>bytes[i+2]+25) mint++;
            Check(mint>=8 && bytes[3]<32,"Incorrect window icon "+frame.PixelWidth);
        }
        Console.WriteLine("PASS native EXE and tray artwork, 16 WPF icon frames from 16 to 256 px");
    }

    static void CheckPicker()
    {
        shell.PreviewVpn(true);
        var settings=Field<Settings>("settings");
        var selected=Field<Strategy>("selected");
        var other=Field<List<Strategy>>("strategies").First(st=>st.Name=="general (ALT3)");
        var overlay=Field<Grid>("strategyOverlay");
        Click(main,"Стратегия Zapret");
        shell.PreviewStrategyHeaderHitTest();
        var search=Find<TextBox>(overlay).Single();
        var scroller=(ScrollViewer)((DockPanel)Field<Border>("strategySheet").Child).Children[1];
        var starName="В избранные · "+other.Name;
        Func<string,Button> star=label=>Find<Button>(overlay).Single(b=>AutomationProperties.GetName(b)==label);
        Action<Button> press=button=>{ button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); main.UpdateLayout(); };
        var current=Find<Button>(overlay).Single(b=>AutomationProperties.GetItemStatus(b)=="Выбрано" && b.Content is DockPanel);
        CheckFullRow(current,true);
        var choose=Require(main,other.Name);
        CheckFullRow(choose,false);
        var wrapper=(Grid)choose.Parent;
        var card=(Border)wrapper.Parent;
        var tint=(Border)wrapper.Children[0];
        var favorite=star(starName);
        Check(wrapper.Children.Contains(favorite) && favorite.ActualHeight>=44 && card.ActualWidth>300 &&
            card.CornerRadius.TopLeft==14 && !tint.IsHitTestVisible && Math.Abs(tint.ActualWidth-card.ActualWidth)<1 &&
            Math.Abs(tint.ActualHeight-card.ActualHeight)<1,"Strategy hit areas or hover changed");
        press(favorite);
        Check(Field<Strategy>("selected")==selected && settings.FavoriteStrategies.Single()==other.Name,"Favorite changed selection");
        scroller.ScrollToVerticalOffset(85); main.UpdateLayout();
        var position=scroller.VerticalOffset;
        press(choose);
        CheckFullRow(choose,true);
        CheckFullRow(current,false);
        Check(overlay==Field<Grid>("strategyOverlay") && Field<Strategy>("selected")==other && settings.Strategy==other.Name &&
            AutomationProperties.GetItemStatus(choose)=="Выбрано" && Math.Abs(scroller.VerticalOffset-position)<.01 && position>0 &&
            choose.IsVisible,"Selecting a strategy closed or displaced the picker");
        Click(main,"Сервер VPN");
        Check(scroller.VerticalOffset==0,"Strategy scroll position leaked to VPN");
        Click(main,"Стратегия Zapret");
        Check(Math.Abs(scroller.VerticalOffset-position)<.01,"Strategy scroll position lost on return");
        scroller.ScrollToTop(); main.UpdateLayout();
        search.Text="hostfakesplit"; main.UpdateLayout();
        Check(Match(main,other.Name)!=null && !Find<Button>(overlay).Any(b=>Find<TextBlock>(b).Any(t=>t.Text==selected.Name)),"Method search");
        search.Clear(); main.UpdateLayout();
        Func<ComboBox> filter=()=>Find<ComboBox>(overlay).Single();
        filter().SelectedIndex=1; main.UpdateLayout();
        Check(Find<Button>(overlay).Count(b=>AutomationProperties.GetName(b).StartsWith("Убрать из избранных"))==1 &&
            Match(main,other.Name)!=null,"Favorites not isolated");
        search.Text="ALT3"; main.UpdateLayout();
        Click(main,"Сервер VPN");
        Check(search.Text=="" && filter().SelectedIndex==0,"Strategy query leaked to VPN");
        CheckFullRow(Require(main,"Финляндия"),true);
        CheckFullRow(Require(main,"Германия"),false);
        var vpnStar=star("В избранные · Германия");
        press(vpnStar);
        Check(vpnStar==star("Убрать из избранных · Германия") && settings.FavoriteStrategies.SequenceEqual(new[]{other.Name}),"VPN star affected strategy favorites");
        Click(main,"Стратегия Zapret");
        Check(search.Text=="ALT3" && filter().SelectedIndex==1,"Lost strategy filter");
        search.Clear(); main.UpdateLayout();
        press(star("Убрать из избранных · "+other.Name));
        Check(settings.FavoriteStrategies.Length==0 && Find<TextBlock>(overlay).Any(t=>t.Text.Contains("Нажми звёздочку")),"No empty favorites hint");
        filter().SelectedIndex=0; main.UpdateLayout();
        press(Require(main,selected.Name));
        Click(main,"Настроить");
        Check(Field<Grid>("strategyOverlay")==null && Field<Strategy>("selected")==selected && Match(main,"Параметры запуска")!=null,"Settings shortcut");
        Console.WriteLine("PASS full-width Zapret and VPN hover, press, outline, adjacent click targets, persistent selection, method search, independent favorites and editor shortcut");
    }
    [STAThread] public static int Main()
    {
        try {
            var app=new Application();
            var dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desktop-data");
            typeof(Shell).Assembly.GetType("ZapretDesktop.ApplicationPaths").GetField("DataDirectory").SetValue(null,dir);
            shell=new Shell(true);main=shell.Window;
            main.ShowInTaskbar=false;main.ShowActivated=false;
            main.WindowStartupLocation=WindowStartupLocation.Manual;main.Left=-20000;main.Top=0;
            main.Show();main.Dispatcher.Invoke(DispatcherPriority.Loaded,new Action(()=>{}));
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(main.Dispatcher));
            CheckStatusRefresh();CheckRoutes();CheckStrategies();CheckPicker();CheckIcons();
            main.Close(); app.Shutdown(); return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
    }
}
