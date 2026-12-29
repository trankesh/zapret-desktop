using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ZapretDesktop
{
    public sealed partial class Shell
    {
        static readonly string[] YoutubeTitles={"Выключено","WS Fake","WS Disorder","WS Disorder 2"};
        static readonly string[] YoutubeHints={
            "Обычная работа выбранной стратегии без дополнительного режима YouTube.",
            "Другой способ обработки видео. Попробуй его, если стандартный режим не помог.",
            "Исходная настройка Flowseal. Начни с неё.",
            "Ещё один вариант, если видео по-прежнему не загружается."
        };
        string YoutubeLabel(string root)
        {
            int index=Array.IndexOf(Flowseal2.YoutubeModes,Flowseal2.YoutubeMode(root));
            return YoutubeTitles[index]+(index==2 ? " · по умолчанию" : "");
        }
        void CanChangePackets(string root)
        {
            NeedBundle();
            if (!AutoStart.SamePath(Root,root)) throw new InvalidOperationException("Набор изменился. Открой настройки ещё раз.");
            EnsureStopped();
        }
        string ChangedNotice()
        {
            return !preview && Engine.ServiceMatches(Root) ?
                "Сохранено. Переустанови службу Zapret, чтобы она использовала новые параметры." :
                "Сохранено. Изменения вступят в силу при следующем запуске Zapret.";
        }
        Window YoutubeSurface(string root,Action saved)
        {
            Window dialog=null;
            string initial=Flowseal2.YoutubeMode(root),next=initial;
            var hint=Text("Если видео не загружается, попробуй другой режим. Проверь воспроизведение в браузере. Скорость может измениться.",15,Muted);
            var choices=Stack(); var body=Stack(hint,new Border {Height=15},choices);
            var error=Text("",14,Color("#FFB4AB")); error.Visibility=Visibility.Collapsed;
            error.Margin=new Thickness(0,0,0,10);
            var apply=Button("Сохранить",()=>{
                try {
                    CanChangePackets(root);
                    if (Flowseal2.YoutubeMode(root)!=initial) throw new IOException("Режим уже изменился. Открой настройки заново.");
                    if (!preview) Flowseal2.SaveYoutubeMode(root,next);
                    saved();dialog.Close();
                } catch (Exception ex) {error.Text=ex.Message;error.Visibility=Visibility.Visible;}
            },true,false);
            Action render=null;
            render=()=>{
                choices.Children.Clear();
                for (int i=0;i<Flowseal2.YoutubeModes.Length;i++) {
                    string mode=Flowseal2.YoutubeModes[i];
                    choices.Children.Add(OptionRow(YoutubeTitles[i],YoutubeHints[i],next==mode,()=>{
                        next=mode;error.Visibility=Visibility.Collapsed; render();
                    }));
                }
                apply.IsEnabled=initial!=next;
            };
            render();
            dialog=Surface("YouTube WS",body,Stack(error,ButtonGrid(2,Button("Отмена",()=>dialog.Close(),false,false),apply)));
            return dialog;
        }
        Button YoutubeLink(string root,Action saved)
        {
            return BrandedLink("YouTube","YouTube WS",YoutubeLabel(root),()=>YoutubeSurface(root,saved).ShowDialog());
        }
        Button BrandedLink(string service,string title,string hint,Action open)
        {
            var b=ItemLink(title,hint,open);
            var row=(DockPanel)b.Content;
            var badge=ServiceBadge(service);
            badge.Margin=new Thickness(0,0,11,0);row.Children.Insert(1,badge);
            return b;
        }
        UIElement StrategySettingsCard()
        {
            string root=Root;
            var content=Stack();
            Action<bool> draw=null;
            draw=changed=>{
                content.Children.Clear();
                content.Children.Add(Label("СТРАТЕГИЯ ZAPRET"));
                content.Children.Add(ItemLink("Настроить стратегию",selected==null ? "Выбрать вариант" : selected.Name,()=>Navigate("Strategies"),AdjustGlyph,true));
                if (Bundle.IsV2(root)) content.Children.Add(YoutubeLink(root,()=>draw(true)));
                if (changed) content.Children.Add(Text(ChangedNotice(),14,Accent));
                else ((FrameworkElement)content.Children[content.Children.Count-1]).Margin=new Thickness(0);
            };
            draw(false);
            return Card(content);
        }
        UIElement CommonStrategySettings()
        {
            string root=Root;
            var content=Stack();
            Action<bool> draw=null;
            draw=changed=>{
                content.Children.Clear();
                content.Children.Add(Text("Изменения здесь относятся ко всему набору Flowseal.",15,Muted));
                Gap(content,14);
                content.Children.Add(YoutubeLink(root,()=>draw(true)));
                Gap(content,10);
                var help=Text("Эти пакеты используются, если для конкретной стратегии не задана замена.",14,Muted);
                content.Children.Add(Label("ОБЩИЕ ПАКЕТЫ"));
                content.Children.Add(help); Gap(content,12);
                var available=PacketFiles(root,true);
                foreach (string key in new[]{"ACTIVE_DISCORD","ACTIVE_GAME"}) {
                    string slot=key+"_UDP.bin";
                    string title=PacketPurpose(key,slot);
                    string original=StrategyFakes.CurrentActive(root,slot,available);
                    Action change=()=>{
                        PacketPicker(root,title,original,original,true,file=>{
                            CanChangePackets(root);
                            if (StrategyFakes.CurrentActive(root,slot,PacketFiles(root,true))!=original)
                                throw new IOException("Пакет уже изменился. Открой настройки ещё раз.");
                            if (!preview) StrategyFakes.SetActive(root,slot,file);
                            draw(true);
                        }).ShowDialog();
                    };
                    content.Children.Add(key=="ACTIVE_DISCORD" ? BrandedLink("Discord",title,PacketTitle(original),change) :
                        ItemLink(title,PacketTitle(original),change,GamepadGlyph));
                }
                Gap(content,8);
                content.Children.Add(changed ? (UIElement)Text(ChangedNotice(),14,Accent) :
                    Text("При замене общего пакета предыдущий файл сохраняется в папке bin с расширением .ui-backup.",14,Muted));
            };
            draw(false); return content;
        }
    }
}
