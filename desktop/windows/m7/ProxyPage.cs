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
        void ReadActiveRoutes(Pool[] pools)
        {
            var groups=pools.Where(p=>p.enabled && p.ids.Length>1 && p.strategy!=Rotation).ToArray();
            if(groups.Length==0 || !CoreAlive())return;
            try{
                var proxies=(JObject)Controller("/proxies",1500)["proxies"];
                foreach(var p in groups){
                    var group=proxies["PPM-"+p.port] as JObject;
                    if(group!=null)p.activeId=p.ids.FirstOrDefault(id=>"ppm-node-"+id==(string)group["now"]);
                }
            }catch{
                // A temporary controller failure leaves multi-region routes with a globe.
            }
        }
        object RenameAlias(JObject input)
        {
            int port=(int)input["port"];
            string alias=((string)input["alias"]??"").Trim();
            Require(ports.ContainsKey(port) && alias.Length<=80 && !alias.Any(Char.IsControl),"端口或代理名称无效。");
            var old=(JObject)ports[port].DeepClone();
            ports[port]["alias"]=alias;
            try {WritePools();}catch{ports[port]=old;throw;}
            return new {port};
        }
    }
    internal sealed partial class DesktopApp
    {
        bool filtering;
        string poolRegion="",poolProvider="";
        static readonly string[] badgeColors={"#00735D","#B73468","#464CB0","#58721C","#1564C1","#7544B8","#BD5315","#057394"};
        static string StrategyLabel(Pool p)
        {
            int index=Array.IndexOf(Strategies,p.strategy);
            return index>=0?Labels[index]:p.strategy;
        }
        internal static string ShortName(string value)
        {
            return System.Text.RegularExpressions.Regex.Replace(value??"",@"(?:\uD83C[\uDDE6-\uDDFF]){2}","").Trim();
        }
        internal static ImageSource RegionImage(string code)
        {
            return !String.IsNullOrEmpty(code) && images.Value[code]!=null?Bitmap(code):Bitmap("GlobeHemisphereEast"+(night?"dark":"light"));
        }
        StackPanel NodePicker(List<Node> selected,ComboBox strategy)
        {
            var input=new TextBox{Tag="搜索节点名称"};
            var results=new ListBox{Height=178};
            var chosen=new ListBox{Height=119};
            foreach(var list in new[]{results,chosen}){
                list.ItemTemplate=(DataTemplate)Resources["NodeTemplate"];
                list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
                list.Margin=new Thickness(0,8,0,8);
            }
            string region="",provider="";
            var count=Text("",13,Slate);
            var summary=Detail("");
            Action update=()=>{
                chosen.ItemsSource=selected.ToArray();
                summary.Text="已选择节点   "+selected.Count+" / 64";
            };
            Action searchNodes=()=>{
                var matches=Matches(input.Text).Where(n=>IsMatch(n,provider,region)).ToArray();
                results.ItemsSource=matches;count.Text=matches.Length+" 个";
            };
            var sources=SelectFilter(state.nodes,false,"",v=>{provider=v;searchNodes();});
            var countries=SelectFilter(state.nodes,true,"",v=>{region=v;searchNodes();});
            input.TextChanged+=delegate{searchNodes();};
            Action add=()=>{
                var node=results.SelectedItem as Node;
                if(node==null)return;
                if(strategy.SelectedIndex==0)selected.Clear();
                if(selected.Count<64 && !selected.Contains(node))selected.Add(node);
                update();
            };
            results.MouseDoubleClick+=delegate{add();};
            var all=Btn("全选",()=>{
                var remaining=results.Items.Cast<Node>().Except(selected).ToArray();
                if(selected.Count+remaining.Length>64){summary.Text="全选超过 64 个节点，请缩小筛选范围。";return;}
                selected.AddRange(remaining);update();
            });
            all.IsEnabled=strategy.SelectedIndex!=0;
            strategy.SelectionChanged+=delegate{
                all.IsEnabled=strategy.SelectedIndex!=0;
                if(strategy.SelectedIndex==0 && selected.Count>1)selected.RemoveRange(1,selected.Count-1);
                update();
            };
            Action<int> move=delta=>{
                int from=chosen.SelectedIndex,to=from+delta;
                if(from<0 || to<0 || to>=selected.Count)return;
                var item=selected[from];selected.RemoveAt(from);selected.Insert(to,item);update();
                chosen.SelectedIndex=to;chosen.ScrollIntoView(item);
            };
            searchNodes();update();
            return Column(HeadingRow(Row(Text("选择节点 · 双击添加或替换",14,Navy,true),count,Btn("添加所选",add),all)),
                Pad(Columns("* 10 *",sources,new Border(),countries),0,8),input,results,
                Row(summary,Btn("上移",()=>move(-1)),Btn("下移",()=>move(1)),Btn("移除",()=>{selected.Remove(chosen.SelectedItem as Node);update();}),
                    Btn("清空",()=>{selected.Clear();update();})),chosen);
        }
        static Border PortBadge(Pool p,string code)
        {
            string color=badgeColors[p.port%8];
            var circle=Pad(Flag(code,30),2,2);circle.Background=Brushes.White;circle.CornerRadius=new CornerRadius(18);
            var number=Text((p.port%100).ToString("00"),14,night?Navy:color,true);
            number.Margin=new Thickness(6,0,0,0);
            var badge=Pad(Horizontal(circle,number),5,4);badge.Background=Ink("#26"+color.Substring(1));
            badge.Height=42;badge.Width=74;badge.CornerRadius=new CornerRadius(22);
            badge.VerticalAlignment=VerticalAlignment.Center;return badge;
        }
        sealed class MenuChoice
        {
            public string Id {get;set;}
            public string Name {get;set;}
            public ImageSource Symbol {get;set;}
            public override string ToString(){return Name;}
        }
        ComboBox SelectFilter(IEnumerable<Node> nodes,bool countries,string selected,Action<string> change)
        {
            var box=new ComboBox{MinWidth=124,SelectedValuePath="Id",ItemTemplate=(DataTemplate)Resources["LabelTemplate"]};
            box.Items.Add(new MenuChoice{Id="",Name=countries?"全部地区":"全部订阅"});
            foreach(var group in nodes.GroupBy(n=>countries?n.code:n.providerId).OrderByDescending(g=>g.Count())){
                var n=group.First();
                box.Items.Add(new MenuChoice{Id=group.Key,Name=countries?n.country+" ("+group.Count()+")":n.provider,
                    Symbol=countries?RegionImage(n.code):null});
            }
            box.SelectedValue=selected;
            if(box.SelectedIndex<0){box.SelectedIndex=0;change("");}
            box.SelectionChanged+=delegate{change((string)box.SelectedValue??"");};
            return box;
        }
        static bool IsMatch(Node n,string provider,string country)
        {
            return (provider=="" || n.providerId==provider) && (country=="" || n.code==country);
        }
        Button Total(int count,string label,Action click)
        {
            var value=Text(count.ToString(),23,Navy,true);value.HorizontalAlignment=HorizontalAlignment.Center;
            var name=Text(label,13,Slate);name.HorizontalAlignment=HorizontalAlignment.Center;
            var button=Flat(Column(value,name),click);button.Width=Narrow?66:90;return button;
        }
        void ShowRegions()
        {
            var items=Column();
            foreach(var group in state.nodes.GroupBy(n=>n.code).OrderByDescending(g=>g.Count()))
                items.Children.Add(Pad(Row(Horizontal(Flag(group.Key),Pad(Text(group.First().country),10,0)),Text(group.Count()+" 个节点",13,Slate)),0,10,true));
            var uptime=DateTime.Now-System.Diagnostics.Process.GetCurrentProcess().StartTime;
            items.Children.Add(Detail("服务已运行 "+(int)uptime.TotalHours+" 小时 "+uptime.Minutes+" 分钟 · Windows"));
            Form("地区分布",items,()=>"", "关闭");
        }
        void ProxyPage()
        {
            bool home=page==0, empty=state.nodes.Length==0;
            if(home && (empty || state.pools.Length==0)){
                PageTitle("首页");
                var welcomeIcon=Icon("PlugsConnected",34,false,"accent");
                welcomeIcon.HorizontalAlignment=HorizontalAlignment.Left;
                var intro=Column(welcomeIcon,
                    Heading(!empty?"创建你的第一个代理":state.pools.Length>0?"请检查订阅":"从添加订阅开始"),
                    Detail(empty?"导入自己的订阅，创建应用可用的本地代理。":"已找到 "+state.nodes.Length+" 个节点，选好节点即可创建代理。"),
                    ActionButton(empty?(state.subscriptions.Length==0?"添加订阅":"管理订阅"):"新建代理","ArrowRight",()=>{if(empty)Navigate(2);else EditPool(null);},true));
                var steps=Column();
                string[] icons={empty?"LinkSimple":"Check","Stack","Copy"};
                string[] titles={"1. 添加订阅","2. 选择节点","3. 开始使用"};
                string[] hints={"粘贴服务商提供的订阅链接，或导入 YAML 配置。","选择一个或多个节点，自动分配本地端口。","复制代理地址到应用，或连接模拟器。"};
                for(int i=0;i<3;i++)steps.Children.Add(Pad(Columns("42 *",Icon(icons[i],22,i==(empty?0:1)),Column(Text(titles[i],14,Navy,true),Detail(hints[i]))),10,7));
                body.Children.Add(Card(Columns("* 26 *",intro,new Border(),steps)));
                if(state.pools.Length==0)return;
            }
            else PageTitle(home?"首页":"我的代理",ActionButton(empty?"添加订阅":"新建代理","Plus",()=>{if(empty)Navigate(2);else EditPool(null);},true));
            if(home && !empty){
                int enabled=state.pools.Count(p=>p.enabled);
                int issues=state.pools.Count(p=>p.enabled && (p.stale || p.probeState=="offline" || p.probeState=="partial"));
                int tested=state.pools.Count(p=>Ready(p) && p.probeState=="online");
                var icon=Pad(Icon("GlobeHemisphereEast",34,false,"accent"),12,12);
                icon.HorizontalAlignment=HorizontalAlignment.Left;icon.CornerRadius=new CornerRadius(30);icon.Background=Ink("#FFF1E5");icon.VerticalAlignment=VerticalAlignment.Center;
                var hint=Detail(enabled==0?"在「我的代理」中启用代理":issues>0?issues+" 个代理需要检查":
                    tested>0?tested+" 个代理最近一次连接测试正常":"点击「测试连接」检查代理是否可用");
                hint.Margin=new Thickness(0,6,0,0);
                var summary=Columns("74 *",icon,Column(Text(enabled+" 个代理已启用",21,Navy,true),hint));
                body.Children.Add(Surface(Row(summary,Total(state.subscriptions.Count(s=>s.enabled),"订阅",()=>Navigate(2)),
                    Total(state.nodes.Length,"节点",()=>Navigate(10)),Total(state.nodes.Select(n=>n.code).Distinct().Count(),"地区",ShowRegions)),24,28));
            }
            if(state.pools.Length==0){
                body.Children.Add(Card(Column(Title("开始使用"),Detail("1   添加订阅     →     2   新建代理     →     3   设备接入"),
                    Btn(empty?"添加订阅":"新建代理",()=>{if(empty)Navigate(2);else EditPool(null);},true))));return;
            }
            var names=state.nodes.ToDictionary(n=>n.id);
            var list=Column();var panel=Column();
            Action refresh=()=>{
                list.Children.Clear();
                var rows=state.pools.OrderBy(p=>p.port).AsEnumerable();
                if(!home)rows=rows.Where(p=>{
                    var nodes=p.ids.Where(names.ContainsKey).Select(id=>names[id]);
                    return (poolStatus==0 || (poolStatus==1?p.enabled:poolStatus==2?!p.enabled:p.stale)) &&
                        ((poolRegion=="" && poolProvider=="") || nodes.Any(n=>IsMatch(n,poolProvider,poolRegion))) &&
                        (p.port+" "+p.alias+" "+p.protocol+" "+String.Join(" ",nodes.Select(n=>n+" "+n.country)))
                            .IndexOf(poolQuery.Trim(),StringComparison.OrdinalIgnoreCase)>=0;
                });
                if(poolOrder==1)rows=rows.Reverse();
                if(poolOrder==2)rows=rows.OrderByDescending(p=>p.created);
                if(poolOrder==3)rows=rows.OrderBy(p=>p.created);
                if(poolOrder==4)rows=rows.OrderBy(p=>String.IsNullOrEmpty(p.alias)?p.name:p.alias);
                foreach(var p in home?rows.Take(5):rows)list.Children.Add(ProxyRow(p,p.ids.Where(names.ContainsKey).Select(id=>names[id]).ToArray()));
                if(list.Children.Count==0)list.Children.Add(Pad(Detail("没有符合筛选条件的代理。"),24,16,true));
            };
            var sort=new ComboBox{ItemsSource=new[]{"端口从小到大","端口从大到小","最新创建优先","最早创建优先","按代理名称"},SelectedIndex=poolOrder,Width=148};
            sort.SelectionChanged+=async delegate{poolOrder=sort.SelectedIndex;refresh();await Send(new{action="sortPools",order=poolOrder},true);};
            if(home)panel.Children.Add(Pad(Row(Title("常用代理"),sort,ActionButton("查看全部 ("+state.pools.Length+")","ArrowRight",()=>Navigate(1),false,true)),24,16));
            else{
                var query=new TextBox{Text=poolQuery,ToolTip="搜索端口、名称、协议或节点",Tag="搜索端口、名称、协议或节点"};
                query.TextChanged+=delegate{poolQuery=query.Text;refresh();};
                panel.Children.Add(Pad(Row(Columns("30 *",Icon("MagnifyingGlass"),query),sort,ActionButton("筛选","SlidersHorizontal",()=>{filtering=!filtering;Render();})),24,16));
                if(filtering){
                    var status=new ComboBox{ItemsSource=new[]{"全部状态","已启用","已停用","节点失效"},SelectedIndex=poolStatus,Width=125};
                    status.SelectionChanged+=delegate{poolStatus=status.SelectedIndex;refresh();};
                    panel.Children.Add(Pad(Row(SelectFilter(state.nodes,false,poolProvider,v=>{poolProvider=v;refresh();}),
                        SelectFilter(state.nodes,true,poolRegion,v=>{poolRegion=v;refresh();}),status,
                        Btn("清空筛选",()=>{poolStatus=0;poolQuery=poolRegion=poolProvider="";Render();})),24,12,true));
                }
            }
            refresh();panel.Children.Add(list);body.Children.Add(Surface(panel,0,0));
        }
        void CopyUri(Pool p,bool socks)
        {
            string value=(socks?"socks5h://":"http://")+p.Address;
            CopyText(value, "已复制 " + value);
        }
        async void Rename(Pool p)
        {
            var input=new TextBox{Text=p.alias,MaxLength=80};
            if(Form("重命名代理",Column(Detail("留空恢复默认名称"),input),()=>"") &&
               await Tool(new {action="renameAlias",p.port,alias=input.Text})!=null)await Send(new {action="snapshot"});
        }
        static bool Ready(Pool p){return p.enabled && !p.stale && (p.strategy!="session-round-robin" || p.session=="active");}
        async void Distribution(Pool p)
        {
            var data=await Tool(new{action="verifyDistribution",p.port,attempts=8});
            if(data==null)return;
            var items=Column(Detail("成功 "+data["successes"]+" / 8    ·    "+data["uniqueExitCount"]+" 个出口"));
            foreach(var row in data["distribution"])
                items.Children.Add(Pad(Columns("38 * 55 86",Flag((string)row["countryCode"]),Text(row["country"]+" · "+row["ip"]),
                    Text("× "+row["count"]),Text(row["averageLatencyMs"]+" ms")),0,12,true));
            Form("出口分布 · "+p.port,items,()=>"","关闭");
            await Send(new{action="snapshot"},true);
        }
        Border ProxyRow(Pool p,Node[] nodes)
        {
            var active=nodes.FirstOrDefault(n=>n.id==p.activeId)??nodes.FirstOrDefault();
            bool mixed=String.IsNullOrEmpty(p.activeId) && nodes.Select(n=>n.code).Distinct().Count()>1;
            string region=nodes.Select(n=>n.code).Distinct().Count()>1?"多地区":active==null?"本地":active.country;
            var pencil=Flat(Icon("PencilSimple",15),()=>Rename(p));pencil.ToolTip="重命名";
            var name=Text(String.IsNullOrEmpty(p.alias)?region+"代理":p.alias,16,Navy,true);name.ToolTip=name.Text;
            var address=Text(p.Address,13,Slate);address.FontFamily=new FontFamily("Consolas");address.Margin=new Thickness(0,6,0,0);
            var identity=Columns("88 *",PortBadge(p,mixed || active==null?null:active.code),Column(Row(name,pencil),address));
            var caption=Text(nodes.Length>1 && String.IsNullOrEmpty(p.activeId)?nodes.Length+" 个节点":ShortName(active==null?p.name:active.name),14,Navy,true);
            var edit=Flat(Row(caption,Icon("CaretDown",14)),()=>EditPool(p));edit.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            edit.HorizontalAlignment=HorizontalAlignment.Stretch;edit.ToolTip="切换节点\n"+String.Join("\n",nodes.Select(n=>n.name));
            var desc=Text(StrategyLabel(p)+" · "+p.protocol+(active==null?"":" · "+active.provider),12,Slate);
            desc.ToolTip=desc.Text;desc.Margin=new Thickness(0,6,0,0);
            var route=Pad(Column(edit,desc),18,0);
            bool valid=Ready(p);
            bool failed=p.probeState=="offline",partial=p.probeState=="partial",tested=p.probeState=="online";
            var pill=Pill(!p.enabled?"已停用":p.stale?"节点异常":!valid?"等待开始":partial?"连接不稳":tested?"连接正常":failed?"连接失败":"待测试",
                !valid?Slate:partial?Orange:tested?Green:failed?"#B33438":Slate);
            var status=Column(pill);status.VerticalAlignment=VerticalAlignment.Center;
            if(valid && !String.IsNullOrEmpty(p.probeDetail)){
                status.ToolTip=p.probe;
                var detail=Horizontal();
                if(!String.IsNullOrEmpty(p.probeCode))detail.Children.Add(Flag(p.probeCode,15));
                detail.Children.Add(Pad(Text(p.probeDetail,12,Slate),4,0));
                status.Children.Add(Pad(detail,0,3));
            }
            var copy=ActionButton("复制地址","Copy",()=>CopyUri(p,p.protocol=="SOCKS5"));
            var choose=ActionButton("","CaretDown",delegate{});choose.Width=27;choose.Visibility=p.protocol=="Mixed"?Visibility.Visible:Visibility.Collapsed;
            Drop(choose,Option("HTTP",()=>CopyUri(p,false)),Option("SOCKS5",()=>CopyUri(p,true)));
            var probe=ActionButton("测试连接","Pulse",async()=>{
                await Send(new{action="probe",p.port});
                if(state!=null && !String.IsNullOrEmpty(state.error))await CheckPortPin(p.port,afterProbe:true);
            });probe.IsEnabled=valid;probe.Margin=new Thickness(8,0,4,0);
            var more=ActionButton("","DotsThree",delegate{},false,true);more.ToolTip="更多操作";
            var verifyExit=Option("验证出口分布（8 次）",()=>Distribution(p));verifyExit.IsEnabled=valid;
            var actionsList=new List<MenuItem>();
            if(valid && p.strategy!="session-round-robin" &&
                state.entries.Any(e=>nodes.Any(n=>n.providerId==e.id && n.type=="trojan")))
            {
                actionsList.Add(Option("修复入口",()=>EntryWizard(p)));
                actionsList.Add(Option("智能自动模式",()=>EditSmartMode(p.port)));
                actionsList.Add(Option("证书变化历史",()=>ShowPinHistory(p.port)));
                if(failed || partial)status.Children.Add(Flat(Text("修复入口",13,Slate,true),()=>EntryWizard(p)));
            }
            foreach(var entry in state.entries.Where(e=>nodes.Any(n=>n.providerId==e.id)))
                actionsList.Add(Option("查看入口详情 · "+entry.name,async()=>{page=5;await Send(new{action="entry",entry.id});}));
            var change=Option("修改代理 / 切换节点",()=>EditPool(p));
            var toggle=Option(p.enabled?"停用":"启用",async()=>await Send(new{action="savePool",p.port,p.ids,p.strategy,p.protocol,enabled=!p.enabled,edit=true}));
            var delete=Option("删除代理",async()=>{if(Confirm("删除端口 "+p.port+" 的代理池？"))await Send(new{action="removePool",p.port});});
            edit.IsEnabled=change.IsEnabled=toggle.IsEnabled=delete.IsEnabled=String.IsNullOrEmpty(p.session) &&
                String.IsNullOrEmpty(p.browser) && !state.devices.Any(d=>d.port==p.port);
            actionsList.AddRange(new[]{Option("重命名",()=>Rename(p)),change,verifyExit,toggle,delete});
            Drop(more,actionsList.ToArray());
            var actions=Horizontal(copy,choose,probe,more);
            var row=Narrow?Column(Columns("* *",identity,route),HeadingRow(Row(status,actions))):
                Column(Columns("222 * 88 Auto",identity,route,status,actions));
            if(p.stale)row.Children.Add(HeadingRow(Btn("检查失效节点并修复",()=>RepairDialog(p))));
            if(p.strategy=="session-round-robin")row.Children.Add(SessionRow(p));
            return Pad(row,24,state.pools.Length>5 && page==1?13:22,true);
        }
    }
}
