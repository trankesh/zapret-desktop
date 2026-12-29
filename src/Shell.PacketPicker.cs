using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        static readonly Dictionary<string,string> PacketNames=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
            {"steam_chat_com","Steam Chat"},{"steamcommunity_com","Steam Community"},{"steamstatic_com","Steam Static"},
            {"tencent_com","Tencent"},{"rutube_ru","Rutube"},{"sochi_park","Сочи Парк"},{"5ka_ru","Пятёрочка"},
            {"www_sferum_ru","Сферум"},{"teamspeak_com","TeamSpeak"},{"www_google_com","Google 1"},
            {"www_google_com_2","Google 2"},{"www_google_com_3","Google 3"},{"max_ru","MAX"},
            {"4pda_to","4PDA"},{"lemana_pro","Лемана ПРО"},{"awswaf_com","AWS WAF"},
            {"stun","STUN 1"},{"stun2","STUN 2"},{"ACTIVE_DISCORD_UDP","Общий пакет Discord"},{"ACTIVE_GAME_UDP","Общий пакет игр"}
        };
        static string PacketFamily(string file)
        {
            if (String.IsNullOrEmpty(file)) return "";
            if (file.StartsWith("quic_",StringComparison.OrdinalIgnoreCase)) return "QUIC";
            if (file.StartsWith("tls_",StringComparison.OrdinalIgnoreCase)) return "TLS";
            if (file.StartsWith("stun",StringComparison.OrdinalIgnoreCase)) return "STUN";
            if (file.StartsWith("ACTIVE_",StringComparison.OrdinalIgnoreCase)) return "UDP";
            return "";
        }
        static string PacketName(string file)
        {
            if (String.IsNullOrEmpty(file)) return "Свой файл";
            string key=Regex.Replace(Path.GetFileNameWithoutExtension(file),@"^(quic_initial_|tls_clienthello_)","",RegexOptions.IgnoreCase);
            string label;
            return PacketNames.TryGetValue(key,out label) ? label : Path.GetFileNameWithoutExtension(file).Replace('_',' ');
        }
        static string PacketTitle(string file)
        {
            string family=PacketFamily(file),name=PacketName(file);
            return family=="" || family=="STUN" || family=="UDP" ? name : name+" · "+family;
        }
        static string PacketPurpose(string key,string file)
        {
            if (key=="ACTIVE_DISCORD") return "Голосовой чат Discord";
            if (key=="ACTIVE_GAME") return "Игры · UDP";
            if (key=="stun" || key=="stun2") return "Звонки · "+PacketName(file);
            var google=Regex.Match(key,@"^(?:tls|quic)_google([23]?)$");
            if (google.Success) {
                string number=google.Groups[1].Value;
                return "YouTube / Google · "+PacketFamily(file)+(number=="" ? "" : " "+number);
            }
            return PacketTitle(file);
        }
        static string[] PacketFiles(string root,bool common)
        {
            return Directory.GetFiles(Path.Combine(root,"bin"),"*.bin")
                .Where(path=>new FileInfo(path).Length>0)
                .Select(Path.GetFileName).Where(n=>!common || !n.StartsWith("ACTIVE_",StringComparison.OrdinalIgnoreCase))
                .OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        Button OptionRow(string title,string subtitle,bool selectedOption,Action activate,bool technical=false)
        {
            var b=Button("",activate,false,false);
            var row=new DockPanel();
            var icon=IconShape(selectedOption ? "M4 12 L9 17 L20 6" : "M9 5 L16 12 L9 19",selectedOption ? 21 : 16,selectedOption ? Accent : Muted);
            icon.Margin=new Thickness(10,0,0,0);
            DockPanel.SetDock(icon,Dock.Right); row.Children.Add(icon);
            var heading=OneLine(title,16,selectedOption ? Tone("OnTonalBrush") : null);
            heading.FontWeight=FontWeights.SemiBold;
            var text=Stack(heading); text.VerticalAlignment=VerticalAlignment.Center;
            if (!String.IsNullOrWhiteSpace(subtitle)) {
                var note=technical ? OneLine(subtitle,13,Muted) : Text(subtitle,14,Muted);
                note.Margin=new Thickness(0,3,0,0); text.Children.Add(note);
            }
            row.Children.Add(text);
            b.Content=row;
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch; b.Padding=new Thickness(13,10,13,10);
            b.Margin=new Thickness(0,0,0,7); b.Background=Tone(selectedOption ? "TonalBrush" : "ContainerBrush");
            AutomationProperties.SetName(b,title+(subtitle==null ? "" : " · "+subtitle));
            AutomationProperties.SetItemStatus(b,selectedOption ? "Выбрано" : "");
            return b;
        }

        // Per-strategy edits stay in a draft. The common packet picker writes
        // a real Flowseal file, so it has a separate confirmation step.
        Window PacketPicker(string root,string purpose,string original,string current,bool common,Action<string> apply)
        {
            var files=PacketFiles(root,common);
            Window dialog=null;
            string draft=current;
            string family=PacketFamily(original);
            var heading=Text(purpose,18,null); heading.FontWeight=FontWeights.SemiBold;
            var hint=Text(common ? "Этот пакет используется во всех стратегиях без своей замены." :
                "Выбери замену только для этой стратегии. Исходный файл сохранится.",14,Muted);
            var search=new TextBox {Tag="Поиск по названию или файлу",Margin=new Thickness(0,12,0,12)};
            AutomationProperties.SetName(search,"Поиск пакета");
            var list=Stack();
            var scroll=(ScrollViewer)Scroll(list);
            var error=Text("",14,Color("#FFB4AB")); error.Visibility=Visibility.Collapsed; error.Margin=new Thickness(0,0,0,10);
            var accept=Button(common ? "Применить" : "Готово",()=>{
                if (common && String.IsNullOrEmpty(draft)) return;
                try { apply(draft); dialog.Close(); }
                catch (Exception ex) {error.Text=ex.Message;error.Visibility=Visibility.Visible;}
            },true,false);
            Action render=null;
            Func<string,bool> chosen=file=>String.Equals(file,draft,StringComparison.OrdinalIgnoreCase);
            Action<string> select=file=>{
                draft=file; error.Visibility=Visibility.Collapsed;
                double before=MouseScrolling.Offset(scroll); render();scroll.ScrollToVerticalOffset(before);
            };
            render=()=>{
                list.Children.Clear();accept.IsEnabled=!chosen(current);
                string term=search.Text.Trim();
                if (!common && term.Length==0)
                    list.Children.Add(OptionRow("Как в стратегии",PacketTitle(original),draft==null,()=>select(null)));
                var filtered=files.Where(f=>f.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 ||
                    PacketTitle(f).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)
                    .Where(f=>common || !String.Equals(f,original,StringComparison.OrdinalIgnoreCase)).ToArray();
                var groups=filtered.GroupBy(f=>{
                    var type=PacketFamily(f);
                    if (type=="UDP") return "Общие пакеты";
                    return type=="" ? "Другие файлы" : type;
                }).OrderBy(g=>g.Key==family ? 0 : g.Key=="QUIC" ? 1 : g.Key=="TLS" ? 2 : 3);
                foreach (var group in groups) {
                    var title=Label(group.Key.ToUpperInvariant());
                    title.Margin=new Thickness(2,list.Children.Count==0 ? 2 : 10,0,8);list.Children.Add(title);
                    foreach (var file in group.OrderBy(f=>PacketName(f),StringComparer.CurrentCultureIgnoreCase)) {
                        var button=OptionRow(PacketName(file),file,chosen(file),()=>select(file),true);
                        button.ToolTip=file; list.Children.Add(button);
                    }
                }
                if (list.Children.Count==0) list.Children.Add(Text("Нет подходящих пакетов.",15,Muted));
            };
            var header=Stack(heading,new Border {Height=5},hint,search);
            var body=new DockPanel();DockPanel.SetDock(header,Dock.Top);
            body.Children.Add(header); body.Children.Add(scroll);
            var footer=Stack(error,ButtonGrid(2,Button("Отмена",()=>dialog.Close(),false,false),accept));
            dialog=Surface("Выбор пакета",body,footer,true);
            search.TextChanged+=(s,e)=>{render();scroll.ScrollToTop();}; render();
            if (current!=null) dialog.Loaded+=(s,e)=>{
                var selectedRow=list.Children.OfType<Button>().FirstOrDefault(b=>AutomationProperties.GetItemStatus(b)=="Выбрано");
                if (selectedRow!=null) selectedRow.BringIntoView();
            };
            return dialog;
        }
    }
}
