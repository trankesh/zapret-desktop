using System;
using System.Collections.Generic;
using System.Linq;

namespace ZapretDesktop
{
    // One edit session is bound to the exact strategy and bundle it was opened
    // for. Browsing the list must not alter the selected startup strategy.
    internal sealed class StrategyDraft
    {
        internal readonly Strategy Strategy;
        internal readonly string Root;
        internal readonly string[] Slots;
        readonly Dictionary<string,string> originals;
        readonly Dictionary<string,string> initial;
        readonly Dictionary<string,string> pending=new Dictionary<string,string>();
        internal bool Dirty { get { return pending.Count!=0; } }
        internal bool HasReplacements { get { return initial.Keys.Union(pending.Keys).Any(key=>Replacement(key)!=null); } }
        internal StrategyDraft(Strategy strategy,string root)
        {
            Strategy=strategy; Root=root;
            string args=Bundle.RawArguments(strategy,root,GameFilter.Read(root));
            Slots=StrategyFakes.Slots(args,root);
            originals=Slots.ToDictionary(key=>key,key=>StrategyFakes.OriginalFile(root,args,key));
            initial=StrategyFakes.Read(strategy,root);
        }
        internal string Original(string key) { return originals[key]; }
        internal bool Changed(string key) { return pending.ContainsKey(key); }
        internal string Replacement(string key)
        {
            string file;
            return pending.TryGetValue(key,out file) || initial.TryGetValue(key,out file) ? file : null;
        }
        internal void Set(string key,string file)
        {
            if (!originals.ContainsKey(key)) throw new InvalidOperationException("Пакет не найден в этой стратегии.");
            if (String.Equals(Original(key),file,StringComparison.OrdinalIgnoreCase)) file=null;
            string original;
            initial.TryGetValue(key,out original);
            if (String.Equals(original,file,StringComparison.OrdinalIgnoreCase)) pending.Remove(key);
            else pending[key]=file;
        }
        internal void Reset()
        {
            pending.Clear();
            foreach (string key in initial.Keys) pending[key]=null;
        }
        internal void Undo() { pending.Clear(); }
        internal void Save()
        {
            if (!Dirty) return;
            StrategyFakes.SaveChanges(Strategy,Root,initial,pending);
            foreach (var p in pending) {
                if (p.Value==null) initial.Remove(p.Key);
                else initial[p.Key]=p.Value;
            }
            pending.Clear();
        }
    }
}
