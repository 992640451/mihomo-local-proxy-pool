using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        readonly Dictionary<string,string> profileUrls=new Dictionary<string,string>();
        string previewTicket, previewText;
        JObject previewRequest;
        long profilesUntil, previewUntil;

        object ClientProfiles(string file)
        {
            profileUrls.Clear();
            if(String.IsNullOrEmpty(file))
                file=(from directory in new[]{Environment.SpecialFolder.ApplicationData,Environment.SpecialFolder.LocalApplicationData}
                      from folder in new[]{@"ziyoumao\ziyoumao","ziyoumao"}
                      select Path.Combine(Environment.GetFolderPath(directory),folder,"database.sqlite")).FirstOrDefault(File.Exists);
            Require(File.Exists(file) && new FileInfo(file).Length<=4194304,"请选择不超过 4 MB 的客户端数据库。");
            var items=new JArray();
            using(var db=new Database(file))
            {
                Require(db.One("SELECT 1 FROM sqlite_master WHERE type='table' AND name='profiles'")!=null,"没有找到客户端订阅表。");
                foreach(var r in db.Query(@"SELECT substr(label,1,60) label,url FROM profiles
                    WHERE typeof(url)='text' AND length(url) BETWEEN 1 AND 4096 LIMIT 64"))
                {
                    string url=(string)r["url"];
                    if(AccountKey(url)==null)continue;
                    var uri=new Uri(url);
                    var parts=uri.Query.TrimStart('?').Split('&').Where(p=>!p.StartsWith("flag=",StringComparison.OrdinalIgnoreCase));
                    string key=SecretBox.Token();
                    profileUrls[key]=uri.GetLeftPart(UriPartial.Path)+"?"+String.Join("&",parts)+"&flag=clash";
                    string name=((string)r["label"]??"").Trim();
                    if(name=="" || Regex.IsMatch(name,@"https?:|token|@|[a-zA-Z0-9_-]{24}",RegexOptions.IgnoreCase))name="客户端订阅";
                    items.Add(JObject.FromObject(new {key,name=name+" · "+(items.Count+1)}));
                }
            }
            Require(items.Count>0,"没有找到支持的自由猫订阅地址。");
            profilesUntil=Files.Now+600000;
            return new {items};
        }

        void DiscardPreview()
        {
            previewRequest=null;
            previewTicket=previewText=null;
        }
        void ExpireImports()
        {
            if(Files.Now>profilesUntil)profileUrls.Clear();
            if(Files.Now>previewUntil)DiscardPreview();
        }
        object PreviewSubscription(JObject input)
        {
            DiscardPreview();
            string source=((string)input["source"]??"").Trim(),key=(string)input["profile"];
            if(key!=null)
            {
                Require(Files.Now<=profilesUntil && profileUrls.ContainsKey(key),"请选择有效的客户端订阅。");
                source=profileUrls[key];
                profileUrls.Clear();
            }
            bool remote=source.StartsWith("http://",StringComparison.OrdinalIgnoreCase)||source.StartsWith("https://",StringComparison.OrdinalIgnoreCase);
            string id=(string)input["id"];
            bool create=String.IsNullOrEmpty(id);
            Require(create || remote || view.subscriptions.Any(s=>s.id==id && !s.remote),"替换在线订阅时请输入新的在线地址。");
            string content=remote?fetch(source):source;
            var nodes=ParseDocument(content)["proxies"] as JArray;
            Require(nodes!=null && nodes.Count>0 && nodes.Count<=5000,"请提供包含 1–5000 个节点的 proxies 数组。");
            int i=0;
            foreach(var node in nodes)
            {
                ++i;
                var n=node as JObject;
                int port;
                Require(n!=null && Normal(n,"name")!="" && Normal(n,"type")!="" && Normal(n,"server")!="" &&
                    Int32.TryParse(Normal(n,"port"),out port) && port>=1 && port<=65535,"请检查第 "+i+" 个节点。");
            }
            previewRequest=JObject.FromObject(new {action=create?"import":"patchSubscription",id,name=input["name"],
                priority=input["priority"],refreshIntervalSeconds=input["refreshIntervalSeconds"]});
            if(create)previewRequest["source"]=source;
            else if(remote)previewRequest["url"]=source;
            previewTicket=SecretBox.Token();
            previewUntil=Files.Now+600000;
            previewText=content;
            return new {ticket=previewTicket,count=nodes.Count,
                protocols=String.Join("、",nodes.GroupBy(n=>(string)n["type"]).Take(12).Select(g=>g.Key+" × "+g.Count())),
                names=String.Join("\n",nodes.Take(8).Select(n=>new string(((string)n["name"]).Take(70).ToArray())))};
        }
        void ApplyPreview(JObject input)
        {
            Require(previewRequest!=null && (string)input["ticket"]==previewTicket && Files.Now<=previewUntil,"预览已过期，请重新解析。");
            try {Subscription(previewRequest,previewText);view.message="订阅已保存。";}
            finally {DiscardPreview();}
        }
        void RefreshAll()
        {
            int ok=0,failed=0;
            foreach(var s in view.subscriptions.Where(s=>s.remote && s.enabled))
            {
                try {Subscription(JObject.FromObject(new {action="refreshSubscription",s.id}));ok++;}
                catch {failed++;if(!CoreAlive())throw;}
            }
            view.message="刷新完成 · 成功 "+ok+" 个，失败 "+failed+" 个";
            if(failed!=0)view.error=view.message;
        }
    }

    internal sealed partial class DesktopApp
    {
        void ImportClient(){ImportClient(null);}
        async void ImportClient(Subscription target)
        {
            var choice=new ComboBox{ItemsSource=new[]{"自动查找当前用户的自由猫数据库","手动选择 database.sqlite"},SelectedIndex=0};
            if(!Form("从客户端导入",Column(Detail("仅读取本机订阅列表，选择后才会下载对应订阅。"),choice),()=>"", "读取列表"))return;
            string file=null;
            if(choice.SelectedIndex==1)
            {
                var open=new OpenFileDialog{Filter="SQLite 数据库|*.sqlite;*.db"};
                if(!PickReport(open))return;
                file=open.FileName;
            }
            var data=await Tool(new {action="profiles",file});
            if(data==null)return;
            var items=data["items"].ToArray();
            var pick=new ComboBox{ItemsSource=items.Select(i=>(string)i["name"]).ToArray(),SelectedIndex=0};
            if(Form("选择订阅",Column(pick),()=>pick.SelectedIndex<0?"请选择订阅。":"","下一步"))
                EditSource(target,items[pick.SelectedIndex]);
        }
        async void EditSource(Subscription existing,JToken profile=null,string format=null)
        {
            string id=existing==null?"":existing.id;
            var title=new TextBox{Text=existing!=null?existing.name:profile!=null?(string)profile["name"]:"",MaxLength=128};
            var cycle=new TextBox{Text=existing==null?"3600":existing.intervalSeconds.ToString()};
            var order=new TextBox{Text=existing==null?"0":existing.priority.ToString()};
            var fields=Column(Detail("订阅名称"),title);
            var link=new TextBox{AcceptsReturn=true,Height=110,TextWrapping=System.Windows.TextWrapping.Wrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,IsUndoEnabled=false};
            if(profile==null)
            {
                fields.Children.Add(Detail(existing==null?(format=="url"?"订阅 URL":format=="yaml"?"Mihomo / Clash YAML":"可信订阅链接或 Clash YAML"):existing.remote?
                    "替换为新的在线地址，留空保留原内容":"替换 YAML 或改为在线地址，留空保留原内容"));
                fields.Children.Add(link);
            }
            fields.Children.Add(Detail("在线刷新周期（秒，60–604800）"));
            fields.Children.Add(cycle);
            fields.Children.Add(Detail("优先级（-10000 至 10000，较大值排在前面）"));
            fields.Children.Add(order);
            int priority=0,refreshIntervalSeconds=0;
            if(!Form(existing==null?"添加订阅":"编辑订阅",fields,()=>{
                if(String.IsNullOrWhiteSpace(title.Text))return "请填写订阅名称。";
                if(existing==null && profile==null && String.IsNullOrWhiteSpace(link.Text))return "请填写订阅内容。";
                if(format!=null){
                    bool url=Regex.IsMatch(link.Text.Trim(),@"^https?://",RegexOptions.IgnoreCase);
                    if(url!=(format=="url"))return format=="url"?"请填写 HTTP 或 HTTPS 订阅地址。":"请粘贴包含 proxies 的配置。";
                }
                if(!Int32.TryParse(cycle.Text,out refreshIntervalSeconds)||refreshIntervalSeconds<60||refreshIntervalSeconds>604800)return "刷新周期无效。";
                return !Int32.TryParse(order.Text,out priority)||priority< -10000||priority>10000?"优先级无效。":"";
            },existing==null?"解析预览":"继续"))return;
            string name=title.Text.Trim(),source=link.Text.Trim();
            if(existing!=null && source=="" && profile==null)
            {
                await Send(new {action="patchSubscription",id,name,priority,refreshIntervalSeconds});
                return;
            }
            var result=await Tool(new {action="preview",id,name,source,priority,refreshIntervalSeconds,profile=profile==null?null:(string)profile["key"]});
            if(result!=null && Confirm("共 "+result["count"]+" 个节点 · "+result["protocols"]+"\n\n节点示例\n"+result["names"]+
                "\n\n确认保存本次解析的内容？"+(existing!=null?"替换内容可能使旧节点失效。":"")))
                await Send(new {action="applyPreview",ticket=(string)result["ticket"]});
        }
    }
}
