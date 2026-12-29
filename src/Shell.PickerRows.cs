using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        const string ZapretGlyph="M14 2 L4 14 H11 L10 22 L20 10 H13 Z";
        const string FavoriteGlyph="M12 2 L15 8.5 L22 9.3 L16.8 14.2 L18.2 21.3 L12 17.7 L5.8 21.3 L7.2 14.2 L2 9.3 L9 8.5 Z";
        bool showStrategyFavorites;

        internal void PreviewStrategyStars()
        {
            if (!preview) throw new InvalidOperationException();
            settings.FavoriteStrategies=strategies.Where((s,i)=>i==0 || i==3).Select(s=>s.Name).ToArray();
        }
        Grid PickerTools(ComboBox filter,Button action)
        {
            var row=new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(110)});
            row.Children.Add(filter);
            action.Margin=new Thickness(8,0,0,0); action.Padding=new Thickness(6,7,6,7);
            Grid.SetColumn(action,1); row.Children.Add(action);
            return row;
        }

        // One visual surface, two independent keyboard and pointer targets.
        // Overlays never change layout or intercept a click on the star.
        sealed class PickerSurface : Grid { }
        sealed class PickerRow
        {
            internal Border Card;
            internal Action<bool,string> Select;
        }
        PickerRow PickerCard(Func<bool,FrameworkElement> leading,string name,string detail,string tip,bool selectedRow,
            Action choose,bool enabled,FrameworkElement trailing=null,bool favorite=false,Action<bool> saveStar=null)
        {
            var panel=new DockPanel();
            var leadingSlot=new Border {VerticalAlignment=VerticalAlignment.Center};
            if (leading!=null) {
                leadingSlot.Margin=new Thickness(0,0,10,0);
                panel.Children.Add(leadingSlot);
            }
            if (trailing!=null) { DockPanel.SetDock(trailing,Dock.Right); panel.Children.Add(trailing); }
            var caption=OneLine(name,16,null);
            caption.FontWeight=FontWeights.SemiBold;
            var subtitle=OneLine(detail,13,Muted);
            subtitle.Margin=new Thickness(0,3,0,0);
            panel.Children.Add(Stack(caption,subtitle));
            var button=Button("",choose,false,false);
            var style=(Style)Window.FindResource("ServerPart");
            button.Style=style; button.Content=panel; button.IsEnabled=enabled;
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            // Keep space before the star inside the button so both hit areas meet.
            button.Padding=new Thickness(11,9,saveStar==null ? 11 : 9,9); button.Margin=new Thickness(0);
            button.ToolTip=tip;
            var wrapper=new PickerSurface();
            wrapper.ColumnDefinitions.Add(new ColumnDefinition());
            var hover=new Border {Background=Brushes.White,Opacity=0,CornerRadius=new CornerRadius(14),IsHitTestVisible=false};
            wrapper.Children.Add(hover); wrapper.Children.Add(button);
            Button star=null;
            if (saveStar!=null) {
                wrapper.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(48)});
                Grid.SetColumnSpan(hover,2);
                Action redraw=()=>{
                    string label=favorite ? "Убрать из избранных" : "В избранные";
                    star.ToolTip=label;
                    AutomationProperties.SetName(star,label+" · "+name);
                    star.Content=IconShape(FavoriteGlyph,21,favorite ? Accent : Muted,favorite);
                    if (Motion && star.IsLoaded) {
                        var glyph=(Viewbox)star.Content;
                        var scale=new ScaleTransform();
                        glyph.RenderTransformOrigin=new Point(.5,.5);
                        glyph.RenderTransform=scale;
                        scale.Play(ScaleTransform.ScaleXProperty,Glide(.75,1,210,true));
                        scale.Play(ScaleTransform.ScaleYProperty,Glide(.75,1,210,true));
                    }
                };
                star=Button("",()=>{
                    if (busy) return;
                    saveStar(!favorite);
                    favorite=!favorite;
                    redraw();
                },false,false);
                star.Width=48; star.Margin=new Thickness(0); star.Padding=new Thickness(0);
                star.Style=style; star.FocusVisualStyle=(Style)Window.FindResource("PickerFavoriteFocus");
                star.IsEnabled=!busy; Grid.SetColumn(star,1);
                redraw(); wrapper.Children.Add(star);
            }
            var frame=new Border {Name="PickerOutline",CornerRadius=hover.CornerRadius,BorderThickness=new Thickness(1),
                IsHitTestVisible=false,SnapsToDevicePixels=true};
            Grid.SetColumnSpan(frame,wrapper.ColumnDefinitions.Count);
            var pressedStyle=new Style(typeof(Border));
            foreach (var target in wrapper.Children.OfType<Button>()) {
                var down=new DataTrigger {Binding=new Binding("IsPressed") {Source=target},Value=true};
                down.Setters.Add(new Setter(Border.BackgroundProperty,Color("#14FFFFFF")));
                pressedStyle.Triggers.Add(down);
            }
            frame.Style=pressedStyle;
            wrapper.Children.Add(frame);
            var card=new Border {CornerRadius=hover.CornerRadius,Child=wrapper,Margin=new Thickness(0,0,0,6)};
            Action updateOutline=()=>{
                // In multi-select lists the checkmark already marks each row.
                Brush edge=card.IsKeyboardFocusWithin ? Accent :
                    selectedRow && star!=null ? Tone("OnTonalBrush") : Brushes.Transparent;
                frame.BorderBrush=ShiftColor(frame.BorderBrush,edge,Motion && frame.IsLoaded);
            };
            card.IsKeyboardFocusWithinChanged+=(s,e)=>updateOutline();
            card.MouseEnter+=(s,e)=>TintPicker(hover,button.IsEnabled || star!=null && star.IsEnabled);
            card.MouseLeave+=(s,e)=>TintPicker(hover,false);
            Action<bool,string> select=(on,text)=>{
                selectedRow=on; updateOutline();
                card.Background=ShiftColor(card.Background,Tone(on ? "TonalBrush" : "RaisedBrush"),Motion && card.IsLoaded);
                if (leading!=null) leadingSlot.Child=leading(on);
                caption.Foreground=on ? Tone("OnTonalBrush") : Color("#E6EDE9");
                subtitle.Text=text; subtitle.ToolTip=text;
                var ping=trailing as TextBlock;
                AutomationProperties.SetName(button,name+", "+text+(ping==null ? "" : ", "+ping.Text));
                AutomationProperties.SetItemStatus(button,on ? "Выбрано" : "");
            };
            select(selectedRow,detail);
            return new PickerRow {Card=card,Select=select};
        }

        Viewbox StrategyIcon(bool active)
        {
            return IconShape(ZapretGlyph,25,active ? Tone("OnTonalBrush") : Muted,active);
        }
        static bool StrategyMatches(Strategy item,string search)
        {
            string query=search.Trim();
            return item.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
                (item.Methods ?? "").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        }
        static string StrategySubtitle(Strategy st,bool active)
        {
            return (active ? "Выбрана · " : "")+(String.IsNullOrWhiteSpace(st.Methods) ? "Стратегия Zapret" : st.Methods);
        }
        void RenderStrategies(StackPanel list,string search,TextBlock title,Action render)
        {
            title.Text=selected==null ? "Выбор стратегии" : selected.Name;
            title.ToolTip=selected==null ? null : selected.Methods;
            var filter=new ComboBox {ItemsSource=new[]{"Все стратегии","Избранные"},SelectedIndex=showStrategyFavorites ? 1 : 0,
                MinHeight=40,ToolTip="Фильтр стратегий"};
            AutomationProperties.SetName(filter,"Показать стратегии");
            filter.SelectionChanged+=(s,e)=>{
                if (filter.SelectedIndex<0) return;
                showStrategyFavorites=filter.SelectedIndex==1;
                render();
            };
            var edit=Button("Настроить",()=>Navigate("Strategies"),false,false);
            edit.ToolTip="Открыть настройки выбранной стратегии";
            edit.IsEnabled=selected!=null && !busy;
            list.Children.Add(PickerTools(filter,edit)); Gap(list,12);
            var favorites=new HashSet<string>(settings.FavoriteStrategies ?? new string[0],StringComparer.OrdinalIgnoreCase);
            var rows=new Dictionary<Strategy,PickerRow>();
            foreach (var st in strategies.Where(s=>StrategyMatches(s,search) && (!showStrategyFavorites || favorites.Contains(s.Name)))) {
                var item=st;
                bool active=selected==item;
                Action choose=()=>{
                    if (busy || selected==item) return;
                    var previous=selected;
                    Choose(item); RefreshVpn();
                    title.Text=item.Name; title.ToolTip=item.Methods;
                    edit.IsEnabled=true;
                    PickerRow prev;
                    if (previous!=null && rows.TryGetValue(previous,out prev)) prev.Select(false,StrategySubtitle(previous,false));
                    rows[item].Select(true,StrategySubtitle(item,true));
                };
                rows[item]=PickerCard(StrategyIcon,item.Name,StrategySubtitle(item,active),
                    item.Name+" · "+item.Methods+"\nДля следующего подключения",active,choose,!busy,null,favorites.Contains(item.Name),on=>{
                        var before=settings.FavoriteStrategies;
                        if (on) favorites.Add(item.Name); else favorites.Remove(item.Name);
                        settings.FavoriteStrategies=favorites.OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
                        try { Save(); }
                        catch {
                            settings.FavoriteStrategies=before;
                            if (on) favorites.Remove(item.Name); else favorites.Add(item.Name);
                            throw;
                        }
                        if (showStrategyFavorites) render();
                    });
                list.Children.Add(rows[item].Card);
            }
            if (rows.Count==0) list.Children.Add(Text(showStrategyFavorites && String.IsNullOrWhiteSpace(search) ?
                "Нажми звёздочку рядом со стратегией, чтобы добавить её сюда." : "Стратегии не найдены",14,Muted));
        }
    }
}
