using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        JObject health;
        sealed class HealthRow
        {
            internal string id,label;
            public override string ToString(){return label;}
        }
        string nodeFilter="",draftFilter;
        readonly HashSet<string> checkedNodes=new HashSet<string>();
        int healthPort;

        async void RefreshHealth(object input=null)
        {
            if(busy || modal || quitting || (page!=8 && page!=10))return;
            if(input==null)
            {
                await Send(new {action="snapshot"},true);
                if((page!=8 && page!=10) || state==null || quitting)return;
            }
            var result=await Tool(input??new {action="health",liveNodes=page==10},input==null);
            if(result==null || (page!=8 && page!=10))return;
            health=result;
            Render();
        }
        void HealthPage()
        {
            toolbar.Children.Add(Btn("刷新",()=>RefreshHealth()));
            if(health==null)return;
            var stats=health["stats"].ToDictionary(r=>r["kind"]+"/"+r["target_id"]);
            Func<string,string> summary=key=>{
                JToken r;
                if(!stats.TryGetValue(key,out r))return "暂无样本";
                double rate=100.0*(int)r["successes"]/Math.Max(1,(int)r["attempts"]);
                return "成功 "+r["successes"]+"/"+r["attempts"]+" ("+rate.ToString("0.#")+"%) · "+
                    (r["latency"].Type==JTokenType.Null?"—":"平均 "+r["latency"]+" ms")+" · "+LocalTime(r["latest"]);
            };
            toolbar.Children.Add(Btn("检测参数",MonitorSettings));
            bool running=(bool)health["running"];
            var action=running?Btn("取消检测",()=>RefreshHealth(new {action="cancelHealth"})):Btn("定时设置",()=>Navigate(6));
            body.Children.Add(Card(Row(Column(Title((string)health["status"]),Detail((state.scheduled?"定时检测 · 每 "+state.interval+" 秒":"定时检测已关闭")+
                "    ·    保留 "+health["options"]["days"]+" 天，最多 "+health["options"]["limit"]+" 条")),action)));
            var query=new TextBox{Text=nodeFilter};
            query.TextChanged+=delegate{draftFilter=query.Text;};
            query.Text=draftFilter??nodeFilter;
            var nodes=Matches(nodeFilter).ToArray();
            var list=new ListBox{Height=210,SelectionMode=SelectionMode.Multiple};
            var items=nodes.Select(n=>new HealthRow{id=n.id,label=n+"    ·    "+summary("node/"+n.id)}).ToArray();
            list.ItemsSource=items;
            checkedNodes.IntersectWith(nodes.Select(n=>n.id));
            foreach(var item in items.Where(item=>checkedNodes.Contains(item.id)))list.SelectedItems.Add(item);
            var counter=Detail("已选 "+checkedNodes.Count+" 个，单选可查看历史。");
            list.SelectionChanged+=(sender,args)=>{
                foreach(HealthRow item in args.RemovedItems)checkedNodes.Remove(item.id);
                foreach(HealthRow item in args.AddedItems)checkedNodes.Add(item.id);
                counter.Text="已选 "+checkedNodes.Count+" 个，单选可查看历史。";
            };
            var start=Btn("测速所选",()=>RunHealth(checkedNodes.ToArray(),new int[0]),true);
            var all=Btn("测速筛选结果",()=>RunHealth(nodes.Select(n=>n.id).ToArray(),new int[0]));
            start.IsEnabled=all.IsEnabled=!running;
            body.Children.Add(Card(Column(Row(Title("节点延迟 · "+nodes.Length),all,start),
                Detail("可多选。检测通过节点访问 Google generate_204，显示保留期内的成功次数和平均延迟。"),
                Row(query,Btn("筛选",()=>{nodeFilter=query.Text.Trim();checkedNodes.Clear();Render();})),
                HeadingRow(list),Row(counter,Btn("节点历史",()=>{
                    if(checkedNodes.Count!=1){Notice("请只选择一个节点。");return;}
                    ShowHistory("node",checkedNodes.Single());
                })))));
            var ports=state.pools;
            if(ports.Length==0)return;
            var choice=new ComboBox{ItemsSource=ports,SelectedItem=ports.FirstOrDefault(p=>p.port==healthPort)??ports.First()};
            var info=Detail("");
            var verifyPort=Btn("验证出口",()=>RunHealth(new string[0],new[]{healthPort}),true);
            Action change=()=>{
                var p=choice.SelectedItem as Pool;
                if(p==null)return;
                healthPort=p.port;
                info.Text=summary("port/"+p.port);
                verifyPort.IsEnabled=!running && p.enabled && !p.stale && (p.strategy!="session-round-robin" || p.session=="active");
            };
            choice.SelectionChanged+=delegate{change();};change();
            body.Children.Add(Card(Column(Title("出口分布"),Detail("每次使用 HTTPS 访问 ipwho.is "+health["options"]["attempts"]+" 次。会话池需要先开始会话。"),
                Row(choice,Btn("历史与分布",()=>ShowHistory("port",healthPort.ToString())),verifyPort),info)));
        }
        void RunHealth(string[] ids,int[] ports)
        {
            if(ids.Length+ports.Length==0){Notice("请先选择检测目标。");return;}
            if(ids.Length>100 && !Confirm("将依次检测 "+ids.Length+" 个节点，可能消耗较多流量。继续？"))return;
            RefreshHealth(new {action="runHealth",ids,ports});
        }
        async void ShowHistory(string kind,string id)
        {
            var data=await Tool(new {action="history",kind,id});
            if(data==null)return;
            string distribution=kind=="port"?"不同出口 "+data["exits"].Count()+" 个\n"+String.Join("\n",data["exits"].Values<string>())+"\n\n":"";
            Details("最近 100 条检测记录",distribution+(!data["rows"].Any()?"暂无样本":String.Join("\n",data["rows"].Select(r=>
                LocalTime(r["created_at"])+"    成功 "+r["successes"]+"/"+r["attempts"]+
                (r["latency_ms"].Type==JTokenType.Null?"":"    "+r["latency_ms"]+" ms")))));
        }
        void MonitorSettings()
        {
            var draft=(JObject)health["options"].DeepClone();
            var panel=Column(Detail("减少保留天数或条数会立即清理旧记录。定时任务每轮轮流检测最多 100 个节点。"));
            var controls=new Dictionary<string,TextBox>();
            Action<string,string> add=(key,label)=>{
                var field=new TextBox{Width=115,Text=(string)draft[key]};
                controls.Add(key,field);
                panel.Children.Add(HeadingRow(Row(Detail(label),field)));
            };
            add("days","历史天数 · 1–30");add("limit","总记录上限 · 100–50000");
            add("parallel","并发数 · 1–6");add("timeout","节点超时（毫秒） · 1000–10000");
            add("attempts","手动出口验证次数 · 2–8");
            var include=new CheckBox{Content="定时任务同时查询出口（每轮最多 10 个端口，各 1 次）",IsChecked=(bool)draft["includePorts"]};
            panel.Children.Add(HeadingRow(include));
            if(!Form("检测参数",panel,()=>{
                foreach(var pair in controls)
                {
                    int n;
                    if(!Int32.TryParse(pair.Value.Text,out n))return "请输入整数。";
                    draft[pair.Key]=n;
                }
                draft["includePorts"]=include.IsChecked==true;
                return "";
            }))return;
            RefreshHealth(new {action="healthSettings",options=draft});
        }
    }
}
