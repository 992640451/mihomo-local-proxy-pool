using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        const long Day=86400000;
        readonly List<JObject> savedCandidates=new List<JObject>();
        string cacheFile {get{return Local("entry-history.json");}}
        string networkId;
        bool cacheUnavailable;
        Task<CandidateResult> pendingCandidate;
        readonly Dictionary<string,long> forgotten=new Dictionary<string,long>();
        sealed class CandidateResult
        {
            internal string provider,node,network,country,ownerKey;
            internal JObject row;
            internal long latency;
            internal bool ok;
        }

        static string NetworkId()
        {
            return SecretBox.Hex(Environment.MachineName+"|"+String.Join("|",NetworkInterface.GetAllNetworkInterfaces()
                .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
                .Select(n=>n.Id+"/"+n.GetPhysicalAddress()+"/"+String.Join(",",n.GetIPProperties().UnicastAddresses
                    .Select(a=>a.Address.ToString()).OrderBy(a=>a))+"/"+String.Join(",",n.GetIPProperties().GatewayAddresses
                    .Select(a=>a.Address.ToString()).OrderBy(a=>a))).OrderBy(a=>a)));
        }
        void LoadCandidates()
        {
            savedCandidates.Clear();
            forgotten.Clear();
            cacheUnavailable=false;
            verified.Clear();
            checkedAt.Clear();
            lastSample=nextPoll=0;
            identity=null;
            try
            {
                if(!File.Exists(cacheFile))return;
                var data=Files.Parse(box.Open((string)Files.Read(cacheFile)["protected"]));
                Require((int)data["version"]==1,"入口记录版本不兼容。");
                savedCandidates.AddRange(data["items"].OfType<JObject>().Take(512));
            }
            catch {cacheUnavailable=true;}
        }
        void SaveCandidates()
        {
            if(cacheUnavailable)return;
            var items=savedCandidates.OrderByDescending(c=>(long)c["seen"]).Take(512).ToArray();
            savedCandidates.Clear();
            savedCandidates.AddRange(items);
            Files.Save(cacheFile,new {@protected=box.Seal(Files.Json(new {version=1,items}))});
        }
        string CandidateScope(string provider,string node,string network)
        {
            return SecretBox.Hex(accounts[provider]+"|"+node+"|"+Files.Json(raw[node])+"|"+network);
        }
        static bool Fresh(JObject row)
        {
            long now=Files.Now;
            return new[]{"seen","passed"}.All(k=>(long?)row[k]<=now && (long?)row[k]>now-Day) &&
                ((long?)row["failed"] ?? 0)==0;
        }
        JObject RecordCandidate(string node,string ip,int count,long seen)
        {
            if(cacheUnavailable || selected==null || networkId==null)return null;
            string scope=CandidateScope(selected,node,networkId);
            long cutoff;
            if(forgotten.TryGetValue(scope+ip,out cutoff) && seen<=cutoff)return null;
            var existing=savedCandidates.Where(c=>(string)c["scope"]==scope).OrderBy(c=>(long)c["seen"]).ToList();
            var item=existing.Find(c=>(string)c["ip"]==ip);
            if(item==null)
            {
                if(existing.Count>=5 && (long)existing[0]["seen"]>=seen)return null;
                if(existing.Count>=5)savedCandidates.Remove(existing[0]);
                item=JObject.FromObject(new {scope,ip,id=SecretBox.Token(),seen,count});
                savedCandidates.Add(item);
            }
            else
            {
                if((long)item["seen"]>=seen)return item;
                item["seen"]=seen;
                item["count"]=Math.Max(count,(int)item["count"]+1);
            }
            SaveCandidates();
            return item;
        }
        CandidateResult PrepareCandidate(JObject row,string provider,string node,string network)
        {
            IPAddress address;
            Require(row!=null && (string)row["scope"]==CandidateScope(provider,node,network) &&
                (int)row["count"]>=2 && (long)row["seen"]>Files.Now-Day,"记录已过期或观测次数不足，请重新采集。");
            string ip=(string)row["ip"];
            Require(IPAddress.TryParse(ip,out address) && address.GetAddressBytes().Length==4 && PublicAddress(address),"入口无效。");
            return new CandidateResult{row=row,node=node,provider=provider,network=network,ownerKey=identity};
        }
        CandidateResult RunCandidate(CandidateResult test,JObject proxy,string address)
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            try {test.ok=VerifyCandidate(proxy,address,test);}
            catch {test.ok=false;}
            test.latency=watch.ElapsedMilliseconds;
            return test;
        }
        void CommitCandidate(CandidateResult test)
        {
            var row=test.row;
            Require(savedCandidates.Contains(row) && NetworkId()==test.network && accounts.ContainsKey(test.provider) &&
                raw.ContainsKey(test.node) && CandidateScope(test.provider,test.node,test.network)==(string)row["scope"],
                "网络或节点已切换，本次复验结果已丢弃。");
            row["latency"]=test.latency;
            row["checked"]=Files.Now;
            if(test.ok)
            {
                row["passed"]=Files.Now;
                row["country"]=test.country;
                row.Remove("failed");
            }
            else row["failed"]=Files.Now;
            SaveCandidates();
        }
        void QueueCandidate(JObject row,string node)
        {
            if(pendingCandidate!=null)return;
            var test=PrepareCandidate(row,selected,node,networkId);
            var proxy=(JObject)raw[node].DeepClone();
            string ip=(string)row["ip"];
            pendingCandidate=Task.Run(()=>RunCandidate(test,proxy,ip));
        }
        void FinishCandidate(bool stopping=false)
        {
            if(pendingCandidate==null || (!stopping && !pendingCandidate.IsCompleted))return;
            var task=pendingCandidate;
            pendingCandidate=null;
            var test=task.GetAwaiter().GetResult();
            if(stopping || !savedCandidates.Contains(test.row) || identity!=test.ownerKey || selected!=test.provider ||
                !plans.ContainsKey(selected) || ClientState(plans[selected],accounts[selected])!="watching")return;
            CommitCandidate(test);
        }
        static string CandidateStatus(JObject row)
        {
            if(Fresh(row))return "已验证 "+row["country"];
            if((long)row["seen"]<=Files.Now-Day)return "已过期";
            return row["failed"]!=null?"复验失败":row["passed"]!=null?"已过期":"待验证";
        }
        object CandidateCommand(JObject input)
        {
            FinishCandidate();
            Require(!cacheUnavailable,"入口历史无法解密，已保留原文件。请检查当前用户数据。");
            string provider=(string)input["id"], action=(string)input["action"];
            Require(plans.ContainsKey(provider),"订阅已变化，请刷新。");
            string network=NetworkId();
            var result=new JArray();
            bool found=false;
            foreach(var n in plans[provider].nodes)
            {
                string scope=CandidateScope(provider,n.id,network);
                foreach(var row in savedCandidates.Where(c=>(string)c["scope"]==scope).OrderByDescending(c=>(long)c["seen"]).ToArray())
                {
                    string ip=(string)row["ip"];
                    if((string)row["id"]==(string)input["record"])
                    {
                        found=true;
                        if(action=="entryForget")
                        {
                            forgotten[scope+ip]=Files.Now;
                            savedCandidates.Remove(row);
                            verified.Remove(n.id+":"+ip);
                            if(candidates.ContainsKey(n.id))candidates[n.id].Remove(ip);
                            SaveCandidates();
                            continue;
                        }
                        if(action=="entryRetry")
                        {
                            Require(pendingCandidate==null,"自动复验正在进行，请稍后重试。");
                            var test=PrepareCandidate(row,provider,n.id,network);
                            CommitCandidate(RunCandidate(test,raw[n.id],ip));
                        }
                    }
                    string status=CandidateStatus(row);
                    result.Add(JObject.FromObject(new {id=row["id"],name=n.name,status,seen=row["seen"],checkedAt=row["checked"],
                        duration=row["latency"],count=row["count"],address=String.Join(".",ip.Split('.').Take(2))+".*.*"}));
                }
            }
            Require(action=="entryRecords" || found,"候选记录已变化，请刷新。");
            return new {items=result};
        }
    }

    internal sealed partial class DesktopApp
    {
        async void CandidateDialog(string id)
        {
            var data=await Tool(new {action="entryRecords",id});
            while(data!=null && !quitting)
            {
                var rows=data["items"].ToArray();
                if(rows.Length==0){Notice("当前网络暂无候选记录。请检查客户端脚本并等待采样。");return;}
                var list=new ListBox{Height=240,ItemsSource=rows.Select(r=>r["name"]+"  ·  "+r["address"]+"  ·  "+r["status"]).ToArray(),SelectedIndex=0};
                var info=Detail("");
                Action select=()=>{
                    if(list.SelectedIndex<0)return;
                    var r=rows[list.SelectedIndex];
                    info.Text="观测 "+r["count"]+" 次    最近 "+LocalTime(r["seen"])+"\n最近验证 "+LocalTime(r["checkedAt"])+
                        (r["duration"].Type==JTokenType.Null?"":"    耗时 "+r["duration"]+" ms");
                };
                list.SelectionChanged+=delegate{select();};
                select();
                var op=new ComboBox{ItemsSource=new[]{"复验所选入口","删除所选记录"},SelectedIndex=0};
                if(!Form("候选入口 · 当前网络",Column(Detail("每个节点保留最近 5 个入口，验证有效期 24 小时。复验始终校验证书，不能通过校验的入口会显示失败。复验不会切换当前线路。"),list,info,op),
                    ()=>list.SelectedIndex<0?"请选择记录。":"","继续"))return;
                bool forget=op.SelectedIndex==1;
                if(!Confirm(forget?"删除这条历史记录？后续仍可重新观测。":"通过独立内核访问两次出口查询服务，复验所选入口？"))return;
                data=await Tool(new {action=forget?"entryForget":"entryRetry",id,record=(string)rows[list.SelectedIndex]["id"]});
            }
        }
    }
}
