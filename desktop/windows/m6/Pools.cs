using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        JObject RepairPlan(int port)
        {
            JObject current;
            Require(ports.TryGetValue(port,out current),"代理池不存在。");
            var ids=current["nodeIds"].ToObject<string[]>();
            var lines=new List<string>();
            bool valid=true;
            for(int i=0;i<ids.Length;i++)
            {
                if(available.Contains(ids[i]))continue;
                var old=Subs.One("SELECT subscription_id,name FROM subscription_nodes WHERE id=?",ids[i]);
                var matches=view.nodes.Where(n=>old!=null && n.providerId==(string)old["subscription_id"] && n.name==(string)old["name"]
                    && n.type==(string)raw[ids[i]]["type"]).ToArray();
                if(matches.Length!=1 || ids.Contains(matches[0].id))
                {
                    lines.Add("位置 "+(i+1)+" · 无唯一替代项，请手动编辑。");
                    valid=false;
                    continue;
                }
                var match=matches[0];
                lines.Add(match.provider+" / "+match.name+" · "+raw[ids[i]]["server"]+" → "+raw[match.id]["server"]);
                ids[i]=match.id;
            }
            var revision=SecretBox.Hex(Files.Json(current)+Files.Json(ids)+String.Join("|",ids.Where(raw.ContainsKey).Select(id=>Files.Json(raw[id]))));
            return JObject.FromObject(new {revision,ids,canApply=valid && lines.Count>0,
                summary=lines.Count==0?"当前没有失效节点。":String.Join("\n",lines)});
        }
        void RepairPool(int port,JObject input)
        {
            var plan=RepairPlan(port);
            Require((bool)plan["canApply"] && (string)input["revision"]==(string)plan["revision"],"修复计划已变化，请重新检查。");
            var command=(JObject)ports[port].DeepClone();
            command["action"]="savePool";
            command["edit"]=true;
            command["ids"]=plan["ids"];
            SavePool(command,port);
            view.message="已修复失效节点。";
        }
    }

    internal sealed partial class DesktopApp
    {
        sealed class StrategyFields
        {
            internal readonly TextBox alias=new TextBox{MaxLength=80};
            internal readonly JObject options;
            readonly TextBox url=new TextBox();
            readonly List<Func<string>> checks=new List<Func<string>>();

            internal StrategyFields(StackPanel fields,Pool existing)
            {
                alias.Text=existing==null?"":existing.alias;
                options=existing==null?new JObject():Files.Parse(existing.optionsJson);
                url.Text=(string)options["healthCheckUrl"]??"";
                fields.Children.Add(Detail("代理池别名"));
                fields.Children.Add(alias);
                var panel=Column(Detail("健康检查地址，留空使用默认值。参数仅用于支持检测的策略。"),url);
                Add(panel,"timeoutMs","超时（毫秒）",500,60000,5000);
                Add(panel,"intervalSeconds","间隔（秒）",10,86400,60);
                Add(panel,"toleranceMs","优选容差（毫秒）",0,5000,50);
                Add(panel,"maxFailedTimes","最大失败次数",1,20,3);
                fields.Children.Add(HeadingRow(new Expander{Header="高级策略参数",Content=panel}));
            }
            void Add(StackPanel panel,string key,string label,int min,int max,int fallback)
            {
                var value=new TextBox{Width=120,Text=((int?)options[key]??fallback).ToString()};
                panel.Children.Add(HeadingRow(Row(Detail(label+" · "+min+"–"+max),value)));
                checks.Add(()=>{
                    int n;
                    if(!Int32.TryParse(value.Text,out n)||n<min||n>max)return label+"超出范围";
                    if(options[key]!=null || n!=fallback)options[key]=n;
                    return "";
                });
            }
            internal string Validate()
            {
                if(url.Text.Trim()=="")options.Remove("healthCheckUrl");
                else options["healthCheckUrl"]=url.Text.Trim();
                return checks.Select(check=>check()).FirstOrDefault(s=>s!="")??"";
            }
        }

        int poolStatus,poolOrder;
        string poolQuery="";
        IEnumerable<Pool> VisiblePools()
        {
            if(page!=1)return state.pools.OrderBy(p=>p.port);
            var query=new TextBox{Text=poolQuery};
            var status=new ComboBox{ItemsSource=new[]{"全部状态","已启用","已停用","节点失效"},SelectedIndex=poolStatus};
            var order=new ComboBox{ItemsSource=new[]{"端口升序","端口降序","最近创建","别名排序"},SelectedIndex=poolOrder};
            body.Children.Add(Card(Column(Detail("搜索端口、别名、协议或节点名称"),Row(query,status,order,Btn("筛选",()=>{
                poolStatus=status.SelectedIndex;poolOrder=order.SelectedIndex;poolQuery=query.Text.Trim();Render();
            }),Btn("重置",()=>{poolStatus=poolOrder=0;poolQuery="";Render();})))));
            var names=state.nodes.ToDictionary(n=>n.id,n=>n.name);
            var rows=state.pools.Where(p=>(poolStatus==0 || (poolStatus==1?p.enabled:poolStatus==2?!p.enabled:p.stale))
                && (p.port+" "+p.alias+" "+p.protocol+" "+String.Join(" ",p.ids.Where(names.ContainsKey).Select(id=>names[id])))
                .IndexOf(poolQuery,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            if(rows.Length==0)body.Children.Add(Detail("没有符合筛选条件的代理池。"));
            if(poolOrder==1)return rows.OrderByDescending(p=>p.port);
            if(poolOrder==2)return rows.OrderByDescending(p=>p.created).ThenBy(p=>p.port);
            if(poolOrder==3)return rows.OrderBy(p=>p.alias).ThenBy(p=>p.port);
            return rows.OrderBy(p=>p.port);
        }

        async void RepairDialog(Pool p)
        {
            var plan=await Tool(new {action="repairPreview",p.port});
            if(plan==null)return;
            if(!(bool)plan["canApply"]){Details("无法自动修复",(string)plan["summary"]);return;}
            var review=new TextBox{Text=(string)plan["summary"],IsReadOnly=true,Height=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                TextWrapping=System.Windows.TextWrapping.Wrap};
            if(Form("修复端口 "+p.port,Column(Detail("以下节点来自同一订阅，名称和协议相同。请核对新服务器后再替换。"),review),()=>"", "确认替换"))
                await Send(new {action="repairPool",p.port,revision=(string)plan["revision"]});
        }
    }
}
