using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        void MergeCoreHealth(List<JObject> latest)
        {
            JObject map;
            try{map=Controller("/proxies",1500)["proxies"] as JObject;}catch{return;}
            if(map==null)return;
            var byId=latest.Where(x=>(string)x["kind"]=="node").ToDictionary(x=>(string)x["target_id"]);
            foreach(var node in view.nodes){
                var proxy=map["ppm-node-"+node.id] as JObject;
                var history=proxy==null?null:proxy["history"] as JArray;
                var last=history==null?null:history.Last;
                DateTimeOffset time;
                if(last==null || !DateTimeOffset.TryParse((string)last["time"],out time))continue;
                long timestamp=time.ToUnixTimeMilliseconds();
                JObject existing;
                if(byId.TryGetValue(node.id,out existing)){
                    if((long)existing["created_at"]>=timestamp)continue;
                }else{
                    existing=JObject.FromObject(new{kind="node",target_id=node.id});
                    latest.Add(existing);
                }
                int delay=(int?)last["delay"]??0;
                bool ok=delay>0 && (bool?)proxy["alive"]!=false;
                existing["successes"]=ok?1:0;existing["created_at"]=timestamp;
                existing["latency_ms"]=ok?(int?)delay:null;
            }
        }
    }
    internal sealed partial class DesktopApp
    {
        int nodePage,nodeOrder;
        string nodeRegion="",nodeProvider="";
        bool adding;
        async void CopySource(Subscription sub)
        {
            if(!Confirm("完整订阅地址含访问凭据，将写入系统剪贴板。确认复制？"))return;
            var value=await Tool(new{action="copySource",sub.id});
            if(value==null)return;
            try{Clipboard.SetText((string)value["url"]);Notice("已复制订阅地址");}
            catch{Notice("剪贴板忙，请稍后重试。",true);}
        }
        void CatalogPage()
        {
            Tabs("","订阅管理","节点列表 ("+state.nodes.Length+")",2,10,null,null);
            if(page==10){NodeLibrary();return;}
            var refresh=ActionButton("刷新全部","ArrowClockwise",async()=>await Send(new{action="refreshAll"}));
            refresh.IsEnabled=state.subscriptions.Any(s=>s.remote && s.enabled);
            body.Children.Add(Row(Column(Text("订阅管理",26,Navy,true),Detail("通过订阅链接、Mihomo / Clash 配置或第三方代理软件导入节点。")),refresh));
            var add=Flat(Horizontal(Icon(adding?"CaretUp":"CaretDown",15),Pad(Text("添加订阅",15,Navy,true),10,0)),()=>{adding=!adding;Render();});
            var content=Column(add);
            if(adding || state.subscriptions.Length==0){
                content.Children.Add(HeadingRow(Horizontal(ActionButton("订阅链接","LinkSimple",()=>EditSource(null,null,"url")),
                    Pad(ActionButton("粘贴配置","FileText",()=>EditSource(null,null,"yaml")),10,0),ActionButton("第三方代理软件","Desktop",ImportClient))));
            }
            var form=Card(content);form.Margin=new Thickness(0,12,0,18);body.Children.Add(form);
            int width=Narrow?1:LayoutBand(MainWindow.ActualWidth)==2?3:2;
            var cards=new System.Windows.Controls.Primitives.UniformGrid{Columns=width,Margin=new Thickness(-8,0,-8,0)};
            foreach(var sub in state.subscriptions){
                var sync=Btn("刷新",async()=>await Send(new{action="refreshSubscription",sub.id}));
                sync.IsEnabled=sub.enabled && sub.remote;
                var delete=Btn("删除",async()=>{if(Confirm("删除订阅“"+sub.name+"”及其节点？"))await Send(new{action="removeSubscription",sub.id});});
                delete.Foreground=Ink("#B33438");
                var info=Column(Row(new Border(),Pill("优先级 "+sub.priority),Pill(!sub.enabled?"已停用":sub.failed?"刷新失败":"已启用",!sub.enabled?Slate:sub.failed?Orange:Green)),
                    Heading(sub.name),Horizontal(Text(sub.count.ToString(),28,Navy,true),Pad(Text("个节点",13,Slate),8,0)),
                    Detail(sub.masked+"\n上次成功   "+LocalTime(sub.updated)+"\n刷新周期   "+Math.Round(sub.intervalSeconds/60.0)+" 分钟"));
                if(state.entries.Any(e=>e.id==sub.id)){
                    info.Children.Add(Btn("入口观察",async()=>{page=5;await Send(new {action="entry",sub.id});}));
                    info.Children.Add(Pad(Horizontal(Btn("重新获取地址",()=>ImportClient(sub)),Pad(Btn("复制订阅地址",()=>CopySource(sub)),8,0)),0,10));
                }
                var toggle=Btn(sub.enabled?"停用":"启用",async()=>await Send(new{action="enableSubscription",sub.id,enabled=!sub.enabled}));
                info.Children.Add(Pad(Row(toggle,Btn("设置",()=>EditSource(sub)),sync,delete),0,10,true));
                var card=Card(info);card.Margin=new Thickness(8,0,8,16);cards.Children.Add(card);
            }
            body.Children.Add(cards);
            body.Children.Add(Card(new Expander{Header="订阅库状态",Content=Column(Detail("数据源    本机订阅库"),
                Detail("节点总数    "+state.nodes.Length),Btn("入口观察",()=>Navigate(5)))}));
        }
        bool RunningCheck {get{return health!=null && (bool)health["running"];}}
        static Border RegionLabel(Node n)
        {
            return Pad(Horizontal(Flag(n.code),Pad(Text(n.country,13),7,0)),0,0);
        }
        void NodeLibrary()
        {
            body.Children.Add(Column(Text("节点健康",26,Navy,true),Detail("显示 Mihomo 和本机历史中最近一次检测结果。测速衡量请求延迟，不代表下载带宽。")));
            var query=new TextBox{Text=nodeFilter,Tag="搜索节点名称",ToolTip="搜索节点、协议、订阅"};
            var list=Column();
            var count=Text("",13,Slate);
            var latest=health==null?new Dictionary<string,JToken>():health["latest"].Where(r=>(string)r["kind"]=="node").ToDictionary(r=>(string)r["target_id"]);
            checkedNodes.IntersectWith(state.nodes.Select(n=>n.id));
            Node[] visible=new Node[0],filtered=new Node[0];
            Action counter=()=>count.Text="共 "+filtered.Length+" 个节点    ·    已选 "+checkedNodes.Count;
            Action draw=()=>{
                var matches=Matches(nodeFilter).Where(n=>IsMatch(n,nodeProvider,nodeRegion));
                if(nodeOrder==1)matches=matches.OrderBy(n=>n.name);
                if(nodeOrder==2)matches=matches.OrderBy(n=>n.country);
                if(nodeOrder==3)matches=matches.OrderBy(n=>latest.ContainsKey(n.id)?(int?)latest[n.id]["latency_ms"]??Int32.MaxValue:Int32.MaxValue);
                filtered=matches.ToArray();checkedNodes.IntersectWith(filtered.Select(n=>n.id));counter();
                nodePage=Math.Min(Math.Max(0,nodePage),Math.Max(0,(filtered.Length-1)/100));
                visible=filtered.Skip(nodePage*100).Take(100).ToArray();
                list.Children.Clear();
                string widths=Narrow?"30 * 96 66 74 94 58":"36 * 140 100 100 155 76";
                list.Children.Add(Pad(Columns(widths,new Border(),Text("节点 / 订阅",13,Slate),Text("地区",13,Slate),Text("状态",13,Slate),
                    Text("延迟",13,Slate),Text("检测时间",13,Slate),Text("操作",13,Slate)),20,14));
                foreach(var n in visible){
                    var check=new CheckBox{IsChecked=checkedNodes.Contains(n.id),VerticalAlignment=VerticalAlignment.Center};
                    check.Checked+=delegate{if(checkedNodes.Count>=100){check.IsChecked=false;Notice("一次最多选择 100 个节点。");return;}checkedNodes.Add(n.id);counter();};
                    check.Unchecked+=delegate{checkedNodes.Remove(n.id);counter();};
                    JToken recent;latest.TryGetValue(n.id,out recent);
                    bool ok=recent!=null && (int)recent["successes"]>0;
                    var name=Text(ShortName(n.name),14,Navy,true);name.ToolTip=n.name;
                    var history=Btn("历史",()=>ShowHistory("node",n.id));history.Padding=new Thickness(7,0,7,0);
                    history.MinHeight=30;
                    list.Children.Add(Pad(Columns(widths,check,Column(name,Text(n.type+" · "+n.provider,12,Slate)),RegionLabel(n),
                        Pill(recent==null?"待检测":ok?"可用":"失败",recent==null?Slate:ok?Green:Orange),
                        Text(ok?recent["latency_ms"]+" ms":"—",13),Text(recent==null?"—":LocalTime(recent["created_at"]),12,Slate),history),20,12,true));
                }
                if(visible.Length==0)list.Children.Add(Pad(Detail("没有符合条件的节点。"),20,16,true));
                var prev=Btn("上一页",()=>{nodePage--;Render();Find<ScrollViewer>("Scroll").ScrollToTop();});prev.IsEnabled=nodePage>0;
                var next=Btn("下一页",()=>{nodePage++;Render();Find<ScrollViewer>("Scroll").ScrollToTop();});next.IsEnabled=(nodePage+1)*100<filtered.Length;
                list.Children.Add(Pad(Row(Detail("第 "+(nodePage+1)+" 页 · 每页 100 个"),prev,next),20,12,true));
            };
            Action changed=()=>{nodePage=0;draw();};
            var sort=new ComboBox{ItemsSource=new[]{"默认排序","名称排序","地区排序","延迟升序"},SelectedIndex=nodeOrder,Width=122};
            sort.SelectionChanged+=delegate{nodeOrder=sort.SelectedIndex;changed();};
            query.TextChanged+=delegate{nodeFilter=query.Text;changed();};
            var filters=Columns("* 12 * 12 146 12 122",query,new Border(),SelectFilter(state.nodes,false,nodeProvider,v=>{nodeProvider=v;changed();}),
                new Border(),SelectFilter(state.nodes,true,nodeRegion,v=>{nodeRegion=v;changed();}),new Border(),sort);
            var run=Btn("测速所选",()=>RunHealth(filtered.Where(n=>checkedNodes.Contains(n.id)).Select(n=>n.id).ToArray(),new int[0]),true);
            var all=Btn("测速筛选结果",()=>RunHealth(filtered.Select(n=>n.id).ToArray(),new int[0]));
            run.IsEnabled=all.IsEnabled=!RunningCheck;
            body.Children.Add(Card(Column(filters,HeadingRow(Row(count,Btn("全选本页",()=>{checkedNodes.Clear();checkedNodes.UnionWith(visible.Select(n=>n.id));draw();}),
                Btn("清空选择",()=>{checkedNodes.Clear();draw();}),all,run)))));
            if(RunningCheck)body.Children.Add(Card(Row(Title((string)health["status"]),Btn("取消检测",()=>RefreshHealth(new{action="cancelHealth"})))));
            draw();body.Children.Add(Surface(list,0,0));
        }
        void MonitorPage()
        {
            PageTitle("运行监控",ActionButton("刷新","ArrowClockwise",()=>RefreshHealth()));
            if(health==null){body.Children.Add(Detail("正在读取检测记录…"));return;}
            body.Children.Add(Detail("区分监听可连接与真实代理出口可用。数据保存在本机，后台检测会产生真实外部请求。"));
            var trend=health["trend"].ToDictionary(r=>(long)r["bucket"]);
            int attempts=(int)health["totals"]["attempts"],success=(int)health["totals"]["successes"];
            Func<string,string,Border> metric=(k,v)=>Surface(Column(Text(k,13,Slate),Text(v,22,Navy,true)),16,18);
            body.Children.Add(Columns("* 12 * 12 * 12 *",metric("近 24 小时端口成功率",attempts==0?"—":(100.0*success/attempts).ToString("0.#")+"%"),
                new Border(),metric("成功 / 总连接",success+" / "+attempts),new Border(),metric("端口异常连接",(attempts-success).ToString()),
                new Border(),metric("后台检测",state.scheduled?"已开启":"已关闭")));
            var bars=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Height=110,Margin=new Thickness(0,18,0,0)};
            for(long i=(long)health["hour"]-23;i<=(long)health["hour"];i++){
                JToken bucket;trend.TryGetValue(i,out bucket);
                double rate=bucket==null?0:1.0*(int)bucket["successes"]/Math.Max(1,(int)bucket["attempts"]);
                string time=DateTimeOffset.FromUnixTimeMilliseconds(i*3600000).LocalDateTime.ToString("HH");
                var bar=new Border{Height=82,Background=Ink(bucket==null?"#E9EBF1":Green),
                    Margin=new Thickness(4,0,4,5),CornerRadius=new CornerRadius(3)};
                if(bucket!=null)bar.Child=new Border{Height=82*(1-rate),VerticalAlignment=VerticalAlignment.Top,Background=Ink("#B33438"),CornerRadius=new CornerRadius(3)};
                var hour=Text(time,11,Slate);hour.HorizontalAlignment=HorizontalAlignment.Center;
                var slot=Column(bar,hour);slot.VerticalAlignment=VerticalAlignment.Bottom;
                slot.ToolTip=time+" 时 · "+(bucket==null?"无样本":bucket["successes"]+"/"+bucket["attempts"]);bars.Children.Add(slot);
            }
            body.Children.Add(Card(Column(Title("端口连接失败趋势"),bars,Detail("近 24 个小时，左旧右新。灰色无样本，绿色全部成功，红色为失败比例。"))));
            var stats=health["stats"].Where(r=>(string)r["kind"]=="port").ToDictionary(r=>(string)r["target_id"]);
            var items=Column(Pad(Row(Title("端口池实时状态与历史"),Text((string)health["status"],13,Slate),
                RunningCheck?Btn("取消检测",()=>RefreshHealth(new{action="cancelHealth"})):Btn("检测全部",()=>RunHealth(new string[0],state.pools.Where(Ready).Select(p=>p.port).ToArray()),true)),22,16));
            foreach(var p in state.pools){
                JToken record;stats.TryGetValue(p.port.ToString(),out record);
                var start=Btn("验证出口",()=>RunHealth(new string[0],new[]{p.port}));start.IsEnabled=!RunningCheck && Ready(p);
                items.Children.Add(Pad(Row(Column(Text(p.Address+"    "+StrategyLabel(p),14,Navy,true),
                    Text(ShortName(p.name),13,Slate)),Text(record==null?"暂无样本":"成功 "+record["successes"]+"/"+record["attempts"]+"  ·  "+LocalTime(record["latest"]),13,Slate),
                    Btn("历史与分布",()=>ShowHistory("port",p.port.ToString())),start),22,15,true));
            }
            body.Children.Add(Surface(items,0,0));
            body.Children.Add(Card(Row(Column(Title("后台检测设置"),Detail(state.scheduled?"每 "+state.interval+" 秒检测":"后台检测已关闭")),
                Btn("检测参数",MonitorSettings),Btn("定时设置",()=>{settingTab=0;Navigate(6);}))));

        }
    }
}
