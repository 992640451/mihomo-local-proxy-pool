using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        Database Metrics {get{return databases["observability"];}}
        sealed class MonitorJob
        {
            internal int total,done,failed;
            internal bool cancelled,scheduled;
        }
        MonitorJob monitor;
        string progress="尚未开始";
        int nextNode,nextPort;
        long nextTrim;
        JObject monitorOptions;

        static JObject MonitorOptions(JObject prefs)
        {
            var limits=new[]{
                new {key="days",min=1,max=30,initial=7},new {key="limit",min=100,max=50000,initial=20000},
                new {key="timeout",min=1000,max=10000,initial=5000},new {key="parallel",min=1,max=6,initial=3},
                new {key="attempts",min=2,max=8,initial=3}};
            var result=new JObject();
            foreach(var l in limits)
            {
                int n=(int?)prefs[l.key]??l.initial;
                Require(n>=l.min && n<=l.max,"请检查检测参数。");
                result[l.key]=n;
            }
            result["includePorts"]=(bool?)prefs["includePorts"]??false;
            return result;
        }
        void LoadMonitoring()
        {
            var row=Metrics.One("SELECT value FROM observation_meta WHERE key='desktop.monitor'");
            monitorOptions=MonitorOptions(row==null?new JObject():Files.Parse((string)row["value"]));
            TrimHistory();
        }
        void TrimHistory()
        {
            Metrics.Query("DELETE FROM observations WHERE created_at<?",Files.Now-Day*(int)monitorOptions["days"]);
            Metrics.Query("DELETE FROM observations WHERE id<=(SELECT id FROM observations ORDER BY id DESC LIMIT 1 OFFSET ?)",(int)monitorOptions["limit"]);
            nextTrim=Files.Now+3600000;
        }
        void CancelMonitoring()
        {
            if(monitor!=null)monitor.cancelled=true;
        }
        static T[] Rotate<T>(T[] items,int max,ref int index)
        {
            if(items.Length==0)return items;
            var chosen=items.Skip(index%items.Length).Concat(items).Take(Math.Min(max,items.Length)).ToArray();
            index=(index+chosen.Length)%items.Length;
            return chosen;
        }
        static bool CanProbe(Pool p)
        {
            return p.enabled && !p.stale && (p.strategy!=Rotation || p.session=="active");
        }
        void ScheduleMonitoring()
        {
            if(Files.Now>=nextTrim)TrimHistory();
            if(!view.scheduled || Files.Now<nextProbe || monitor!=null)return;
            nextProbe=Files.Now+view.interval*1000L;
            var ids=Rotate(view.nodes.Select(n=>n.id).ToArray(),100,ref nextNode);
            var pools=(bool)monitorOptions["includePorts"]?Rotate(Pools().Where(CanProbe).ToArray(),10,ref nextPort):new Pool[0];
            if(ids.Length+pools.Length>0)StartMonitoring(ids,pools,true);
        }

        // Each response is attributed only while its original core configuration is current.
        // A cancelled job keeps its slot until its outstanding I/O drains.
        void StartMonitoring(string[] ids,Pool[] pools,bool scheduled)
        {
            Require(monitor==null && CoreAlive(),"已有任务执行中，或内核不可用。");
            Require(ids.Length+pools.Length>0 && ids.All(available.Contains) && pools.All(CanProbe),"请选择可用节点或已启用的端口。");
            int attempts=scheduled?1:(int)monitorOptions["attempts"];
            int parallel=(int)monitorOptions["parallel"],timeout=(int)monitorOptions["timeout"];
            var job=new MonitorJob{scheduled=scheduled,total=ids.Length+attempts*pools.Length};
            var work=ids.Select(id=>new {id,pool=(Pool)null}).Concat(pools.Select(p=>new {id=p.port.ToString(),pool=p})).ToArray();
            monitor=job;
            Task.Run(()=>{
                bool error=false;
                try
                {
                    Parallel.ForEach(work,new ParallelOptions{MaxDegreeOfParallelism=parallel},(target,loop)=>{
                        var pool=target.pool;
#if M7
                        int good=0;
#endif
                        for(int i=0;i<(pool==null?1:attempts);i++)
                        {
                            lock(gate)
                            {
                                if(closed || job.cancelled || !CoreAlive()){loop.Stop();return;}
                            }
                            int ms=-1;
                            JObject exit=null;
                            try
                            {
                                if(pool==null)ms=Measure(target.id,HealthUrl,timeout);
                                else
                                {
                                    Require(EntryTable.Owns(process.Id,pool.port),"端口归属已变化。");
                                    exit=QueryExit(pool.port,pool.protocol=="SOCKS5");
                                    ms=(int)exit["latencyMs"];
                                }
                            }
                            catch {ms=-1;}
                            lock(gate)
                            {
                                if(closed || job.cancelled){loop.Stop();return;}
                                RecordObservation(pool==null?"node":"port",target.id,ms,exit);
#if M7
                                if(pool!=null)
                                {
                                    if(ms>=0)good++;
                                    if(i+1==attempts)
                                        probes[pool.port]=new ProbeStatus{
                                            state=good==0?"offline":good==attempts?"online":"partial",
                                            detail=good+" / "+attempts,
                                            description="端口监控 · "+attempts+" 次检测，成功 "+good+" 次"};
                                }
#endif
                                job.done++;
                                if(ms<0)job.failed++;
                            }
                        }
                    });
                }
                catch {error=true;}
                finally
                {
                    lock(gate)
                    {
                        monitor=null;
                        if(!closed)
                        {
                            try {TrimHistory();}catch {error=true;}
                            progress=(error?"任务异常":job.cancelled?"已取消":"已完成")+" · "+job.done+"/"+job.total+" · 失败 "+job.failed;
                            LogOperation(scheduled?"scheduledHealth":"finishHealth",!error && !job.cancelled && job.failed==0);
                        }
                    }
                }
            });
        }

        void RecordObservation(string kind,string id,int ms,JObject exit)
        {
            string payload="{}";
            IPAddress address;
            if(ms>=0 && exit!=null && IPAddress.TryParse((string)exit["ip"],out address))
            {
                string ip=address.ToString(), country=(string)exit["country_code"];
                string label=address.GetAddressBytes().Length==4?String.Join(".",ip.Split('.').Take(2))+".*.*":ip.Split(':')[0]+":…";
                payload=Files.Json(new {country,label,key=SecretBox.Hex(ip)});
            }
            Metrics.Query(@"INSERT INTO observations(kind,target_id,created_at,attempts,successes,latency_ms,payload_json)
                VALUES(?,?,?,1,?,?,?)",kind,id,Files.Now,ms>=0,ms<0?null:(object)ms,payload);
        }

        object MonitoringCommand(JObject input)
        {
            string action=(string)input["action"];
            if(action=="cancelHealth")CancelMonitoring();
            if(action=="healthSettings")
            {
                var options=MonitorOptions((JObject)input["options"]);
                Metrics.Query("INSERT OR REPLACE INTO observation_meta VALUES('desktop.monitor',?)",Files.Json(options));
                monitorOptions=options;
                TrimHistory();
            }
            if(action=="runHealth")
            {
                var ids=input["ids"].Values<string>().Distinct().ToArray();
                var selectedPorts=input["ports"].Values<int>().Distinct().ToArray();
                var chosen=Pools().Where(p=>selectedPorts.Contains(p.port)).ToArray();
                Require(chosen.Length==selectedPorts.Length,"代理池已变化，请刷新。");
                StartMonitoring(ids,chosen,false);
            }
            if(action=="history")
            {
                string kind=(string)input["kind"],id=(string)input["id"];
                var rows=Metrics.Query(@"SELECT created_at,attempts,successes,latency_ms,payload_json FROM observations
                    WHERE kind=? AND target_id=? ORDER BY id DESC LIMIT 100",kind,id);
                var exits=rows.Where(r=>(int)r["successes"]>0).Select(r=>Files.Parse((string)r["payload_json"]))
                    .Where(p=>p["key"]!=null).GroupBy(p=>(string)p["key"])
                    .OrderByDescending(g=>g.Count()).Select(g=>g.First()["country"]+" "+g.First()["label"]+" × "+g.Count()).ToArray();
                foreach(var row in rows)row.Remove("payload_json");
                return new {rows,exits};
            }
            var stats=Metrics.Query(@"SELECT kind,target_id,sum(attempts) attempts,sum(successes) successes,
                cast(round(avg(latency_ms)) as integer) latency,max(created_at) latest FROM observations
                WHERE kind IN ('node','port') GROUP BY kind,target_id");
            string status=monitor==null?progress:(monitor.cancelled?"等待当前请求结束":monitor.scheduled?"定时检测":"检测中")+
                " · "+monitor.done+"/"+monitor.total+" · 失败 "+monitor.failed;
#if M7
            var latest=Metrics.Query(@"SELECT kind,target_id,latency_ms,successes,created_at FROM observations WHERE id IN
                (SELECT max(id) FROM observations WHERE kind IN ('node','port') GROUP BY kind,target_id)");
            if((bool?)input["liveNodes"]==true)MergeCoreHealth(latest);
            long hour=Files.Now/3600000;
            var trend=Metrics.Query(@"SELECT created_at/3600000 bucket,sum(attempts) attempts,sum(successes) successes
                FROM observations WHERE kind='port' AND created_at>=? GROUP BY bucket",(hour-23)*3600000);
            var totals=Metrics.One(@"SELECT coalesce(sum(attempts),0) attempts,coalesce(sum(successes),0) successes
                FROM observations WHERE kind='port' AND created_at>=?",Files.Now-86400000L);
            return new {stats,status,running=monitor!=null,options=monitorOptions,latest,trend,hour,totals};
#else
            return new {stats,status,running=monitor!=null,options=monitorOptions};
#endif
        }
    }
}
