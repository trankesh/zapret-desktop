using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        const string ArrowBackGlyph="M20 12 H4 M11 5 L4 12 L11 19";
        const string GamepadGlyph="M7 6 H17 Q20 6 21 11 L22 16 Q22 22 17 17 L15 15 H9 L7 17 Q2 22 2 16 L3 11 Q4 6 7 6 Z M6 11 H10 M8 9 V13 M16 12 H16.3 M18 10 H18.3";
        internal ScrollViewer StrategyScroll { get; private set; }
        Action<bool> previewStrategyChange;
        Action previewStrategyBrowse;

        Window EditorStrategyPicker(Strategy editing,Action<Strategy> pick)
        {
            Window dialog=null;
            var search=new TextBox { Tag="Поиск стратегии или метода",Margin=new Thickness(0,0,0,12) };
            AutomationProperties.SetName(search,"Поиск стратегии");
            var list=Stack();
            var scroll=(ScrollViewer)Scroll(list);
            var head=Stack(Text("Открой вариант, чтобы посмотреть или изменить его. Выбор на главной сохранится.",14,Muted),new Border {Height=12},search);
            DockPanel.SetDock(head,Dock.Top);
            var body=new DockPanel {Children={head,scroll}};
            Action draw=()=>{
                list.Children.Clear();
                foreach (var st in strategies.Where(s=>StrategyMatches(s,search.Text))) {
                    string caption=st==editing ? "Открыта в редакторе" : StrategySubtitle(st,st==selected);
                    var card=PickerCard(StrategyIcon,st.Name,caption,st.Name+" · "+st.Methods,st==editing,
                        ()=>{ dialog.Close();pick(st); },true);
                    list.Children.Add(card.Card);
                }
                if (list.Children.Count==0) list.Children.Add(Text("Стратегии не найдены.",15,Muted));
                scroll.ScrollToTop();
            };
            search.TextChanged+=(s,e)=>draw();
            draw();
            dialog=Surface("Открыть стратегию",body,Button("Отмена",()=>dialog.Close(),false,false),true);
            return dialog;
        }
        void PacketHelp()
        {
            StyledReport("Зачем менять пакеты",
                "Стратегия уже содержит готовые настройки. Если сайты, видео и голосовые чаты работают, менять ничего не нужно.\n\n"+
                "Пакеты, или фейки, — небольшие файлы, которые Zapret использует при установке соединения. Если что-то не открывается, сначала попробуй автоподбор на вкладке «Проверка».\n\n"+
                "Если хочешь попробовать замену, останови Zapret и измени один пакет. Начни с варианта того же типа. Сохрани изменения и проверь нужный сервис.\n\n"+
                "Чтобы отменить замену одного пакета, выбери «Как в стратегии». Кнопка «Вернуть исходные пакеты» сбросит все замены только для открытой стратегии после сохранения.");
        }
        Button PacketRow(StrategyDraft draft,string key,Action redraw)
        {
            string file=draft.Original(key);
            string title=PacketPurpose(key,file);
            string replacement=draft.Replacement(key);
            bool pending=draft.Changed(key);
            bool shared=key=="ACTIVE_GAME" || key=="ACTIVE_DISCORD";
            string caption=replacement==null ? (shared ? PacketName(file) : "Из набора · "+PacketName(file)) :
                "Замена · "+PacketTitle(replacement);
            if (pending) caption="Изменено · "+(replacement==null ? "как в стратегии" : PacketTitle(replacement));
            string brand=key.Contains("_google") ? "YouTube" : key=="ACTIVE_DISCORD" ? "Discord" : null;
            Action pick=()=>PacketPicker(draft.Root,title,file,replacement,false,choice=>{
                draft.Set(key,choice);
                redraw();
            }).ShowDialog();
            var row=brand!=null ? BrandedLink(brand,title,caption,pick) :
                ItemLink(title,caption,pick,key=="ACTIVE_GAME" ? GamepadGlyph : LayersGlyph);
            row.ToolTip=replacement ?? file;
            if (pending) row.Background=Tone("TonalBrush");
            return row;
        }
        UIElement StrategiesPage()
        {
            if (!Ready || strategies.Count==0) return Card(Stack(Text("В наборе нет доступных стратегий.",16,null),
                new Border {Height=14},Button("К настройкам Zapret",()=>ShowSettings(SettingsTab.Zapret),true,false)));
            string root=Root;
            bool modern=Bundle.IsV2(root);
            var back=IconButton(ArrowBackGlyph,"Вернуться в настройки Zapret",()=>ShowSettings(SettingsTab.Zapret));
            back.Margin=new Thickness(-8,0,4,0);
            var title=Text("Стратегии",27,null); title.FontWeight=FontWeights.SemiBold;title.VerticalAlignment=VerticalAlignment.Center;
            var bar=new DockPanel {Margin=new Thickness(0,-5,0,10),Children={back,title}};
            var local=Button("Для стратегии",delegate {},false,false);
            var common=Button("Для всех",delegate {},false,false);
            var tabs=Segments(0,local,common);tabs.Margin=new Thickness(0,0,0,12);
            if (!modern) tabs.Visibility=Visibility.Collapsed;
            var top=Stack(bar,tabs);
            var box=Stack();
            var scroll=StrategyScroll=(ScrollViewer)Scroll(box);
            var save=Button("Сохранить",delegate {},true,false);
            var undo=Button("Отменить",delegate {},false,false);
            var feedback=Text("",14,Accent);
            var barActions=ButtonGrid(2,save,undo);
            var footer=Stack(feedback,barActions); footer.Margin=new Thickness(0,10,0,0);
            var page=new DockPanel();
            DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(footer,Dock.Bottom);
            page.Children.Add(top);page.Children.Add(footer);page.Children.Add(scroll);

            bool shared=false;
            Strategy editing=selected ?? strategies.First();
            StrategyDraft draft=null;
            string loadError=null;
            Action<Strategy> load=st=>{
                draft=null; editing=st; loadError=null;
                try { draft=new StrategyDraft(st,root); }
                catch (Exception ex) { loadError=ex.Message; }
            };
            load(editing);
            Action<string,bool> report=(message,error)=>{
                bool dirty=draft!=null && draft.Dirty;
                bool notice=!String.IsNullOrEmpty(message);
                footer.Visibility=dirty || notice ? Visibility.Visible : Visibility.Collapsed;
                barActions.Visibility=dirty ? Visibility.Visible : Visibility.Collapsed;
                feedback.Text=notice ? message : dirty ? "Пакеты изменены. Сохрани перед проверкой." : "";
                feedback.Foreground=error ? Color("#FFB4AB") : notice ? Accent : Muted;
                feedback.Margin=new Thickness(0,0,0,dirty ? 8 : 0);
            };
            Action draw=null;
            Func<bool> commit=()=>{
                try {
                    if (draft==null || !draft.Dirty) return true;
                    CanChangePackets(root); if (!preview) draft.Save(); else draft.Undo();
                    draw();report(ChangedNotice(),false);return true;
                } catch (Exception error) {report(error.Message,true);return false;}
            };
            Func<bool> leave=()=>{
                if (draft==null || !draft.Dirty || preview) return true;
                var reply=MessageBox.Show(Window,"Сохранить замены для «"+editing.Name+"»?","Пакеты стратегии",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
                if (reply==MessageBoxResult.Cancel) return false;
                if (reply==MessageBoxResult.No) {draft.Undo();return true;}
                return commit();
            };
            leaveEditor=leave;
            Action<Strategy> browse=st=>{
                if (st==editing || !leave()) return;
                load(st); draw();scroll.ScrollToTop();TabFade(box);
            };
            draw=()=>{
                double before=MouseScrolling.Offset(scroll);
                box.Children.Clear();report(null,false);
                if (shared) {
                    box.Children.Add(CommonStrategySettings()); return;
                }
                bool isSelected=editing==selected;
                var picker=ItemLink(editing.Name,isSelected ? "Выбрана для запуска" : "Открыта для настройки",
                    ()=>EditorStrategyPicker(editing,browse).ShowDialog(),LayersGlyph);
                var check=Button(isSelected ? "Проверить стратегию" : "Проверить",()=>{
                    if (busy || (draft!=null && draft.Dirty)) return;
                    var ignored=Guard(t=>Sweep(new[]{editing}.ToList(),t,false),true);
                },false,false);
                check.IsEnabled=draft!=null && !draft.Dirty;
                check.Style=(Style)Window.FindResource("Tonal");
                var choice=Stack(picker);
                if (isSelected) choice.Children.Add(check);
                else {
                    var set=Button("Для запуска",()=>{
                        if (busy || (draft!=null && draft.Dirty)) return;
                        Choose(editing); draw(); report("Выбрана для следующего запуска.",false);
                    },true,false);
                    set.IsEnabled=check.IsEnabled;
                    choice.Children.Add(ButtonGrid(2,check,set));
                }
                var header=Card(choice); header.Padding=new Thickness(10);
                box.Children.Add(header);Gap(box,12);
                var packets=SectionTitle("Сменные пакеты",AdjustGlyph,QuestionButton("Зачем менять пакеты",PacketHelp));
                box.Children.Add(packets);Gap(box,5);
                if (draft==null) {
                    box.Children.Add(Note("Не удалось прочитать параметры этой стратегии. "+loadError,true)); return;
                }
                if (draft.Slots.Length==0) box.Children.Add(Text("В этом варианте нет сменных пакетов.",14,Muted));
                else {
                    box.Children.Add(Text("Если всё работает, оставь исходные пакеты. Замены действуют только для "+editing.Name+".",14,Muted));
                    Gap(box,12);
                    foreach (string key in draft.Slots)
                        box.Children.Add(PacketRow(draft,key,draw));
                }
                if (draft.HasReplacements) {
                    var reset=Button("Вернуть исходные пакеты",()=>{ draft.Reset();draw(); },false,false);
                    box.Children.Add(reset);
                }
                Gap(box,6);
                var args=ItemLink("Параметры запуска","Методы, профили и аргументы",()=>ShowArguments(editing),ListGlyph);
                args.IsEnabled=!draft.Dirty;
                args.Background=Tone("ContainerBrush"); args.Margin=new Thickness(0);
                box.Children.Add(args);
                scroll.ScrollToVerticalOffset(before);
            };
            Action<bool> switchTab=all=>{
                if (all==shared || !leave()) return;
                shared=all; SetSegment(tabs,all ? 1 : 0);draw();scroll.ScrollToTop();TabFade(box);
            };
            local.Click+=(s,e)=>switchTab(false);
            common.Click+=(s,e)=>switchTab(true);
            save.Click+=(s,e)=>commit();
            undo.Click+=(s,e)=>{draft.Undo();draw();};
            if (preview) {
                previewStrategyBrowse=()=>{
                    var current=selected;
                    if (strategies.Count<2) return;
                    browse(strategies.First(st=>st!=current));
                    if (selected!=current || draft==null || draft.Dirty) throw new InvalidOperationException("Просмотр изменил выбранную стратегию.");
                    browse(current);
                };
                previewStrategyChange=modified=>{
                    if (draft==null) throw new InvalidOperationException("Не открыт редактор.");
                    if (modified) draft.Set(draft.Slots[0],"quic_initial_www_google_com_2.bin");
                    else draft.Undo();
                    draw();scroll.ScrollToTop();
                    if (draft.Dirty!=modified || (footer.Visibility==Visibility.Visible)!=modified)
                        throw new InvalidOperationException("Проверь видимость панели сохранения пакетов.");
                };
            }
            draw();return page;
        }
        internal void PreviewStrategyDraft(bool change)
        {
            if (!preview || currentPage!="Strategies") throw new InvalidOperationException();
            if (change) previewStrategyBrowse();
            previewStrategyChange(change);
        }
    }
}
