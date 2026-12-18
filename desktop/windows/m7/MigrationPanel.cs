using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        void MigrationPanel()
        {
            var panel=Column(Title("从 Docker 迁移到 Windows"),
                Detail("可先对比正在运行的部署。完整冷备和切换仅限旧容器已停止的维护窗口。应用不会启动、停止或删除 Docker 资源。"),
                Row(Detail("第一步    核对在线副本与本机配置"),Btn("在线比对",CompareDeployment)),
                Row(Detail("第二步    备份管理器卷、内核卷及部署配置"),Btn("创建冷备",CreateColdBackup)),
                Row(Detail("第三步    转换副本，核对差异并选择是否切换"),Btn("管理冷备与切换",ManageColdBackups)),
                Row(Detail("第四步    核对端口、验收结果及回退点"),Btn("验收与回退",ReviewAcceptance)));
            body.Children.Add(Card(panel));
        }
        async void CompareDeployment()
        {
            if(!Confirm("将从本机运行中的 Docker 读取七个数据库的一致性副本和配置，使用临时目录核对。不会改写原卷或接入设备。继续？"))return;
            var result=await Tool(new {action="migrationCompare"});
            if(result!=null)Details("在线比对 · 不用于正式切换",(string)result["report"]);
        }
        async void CreateColdBackup()
        {
            if(!Confirm("仅在原管理端已断开设备、结束会话并正常停止两个容器后继续。请确认没有进行中的更新或其他卷写入。\n\n"+
                "冷备含订阅凭据和部署密钥，将使用当前 Windows 用户密钥加密。原卷保持不变。现在读取？"))return;
            var result=await Tool(new {action="migrationBackup"});
            if(result!=null)Details("双卷冷备已保存","冷备编号 "+result["id"]+"\n\n"+Session.BackupRoot+
                "\n\n在「管理冷备与切换」中选择这份冷备。请保留原卷和原容器，直到完成桌面验收。");
        }
        async void ManageColdBackups()
        {
            var result=await Tool(new {action="migrationStatus"});
            if(result==null)return;
            var copies=result["copies"].OrderByDescending(c=>(long)c["created"]).ToArray();
            int unreadable=(int)result["unreadable"];
            if(copies.Length==0){Notice(unreadable>0?"未找到可读冷备，请检查磁盘空间、Windows 用户和备份目录。":"当前用户没有完整冷备。请先创建双卷冷备。");return;}
            var list=new ListBox{Height=185,ItemsSource=copies.Select(c=>LocalTime(c["created"])+"   ·   "+
                c["size"]+" MiB   ·   "+((bool)c["prepared"]?"已转换":"待转换")+"   ·   "+((string)c["id"]).Substring(0,8)).ToArray(),SelectedIndex=0};
            var task=new ComboBox{ItemsSource=new[]{"生成或复核候选，查看切换计划","导出原始双卷和部署配置（含明文密钥）"},SelectedIndex=0};
            if(!Form("管理冷备",Column(Detail("选择本机加密冷备。预检不会替换当前配置。"+
                (unreadable>0?"另有 "+unreadable+" 份不完整或无法读取。":"")),list,HeadingRow(task)),
                ()=>list.SelectedIndex<0?"请选择冷备。":"","继续"))return;
            var chosen=copies[list.SelectedIndex];
            string id=(string)chosen["id"];
            if(task.SelectedIndex==1)
            {
                if(!Confirm("将生成未加密的 ZIP，内含两份原始 TAR 和部署环境，包括明文密码材料、令牌和订阅密钥。仅保存到可信加密磁盘，不要上传或分享。继续？"))return;
                var save=new SaveFileDialog{Filter="原始冷备|*.zip",FileName="PPM-Recovery-"+id.Substring(0,8)+".zip",OverwritePrompt=false};
                if(!PickReport(save))return;
                if(File.Exists(save.FileName)){Notice("请选择新文件名。",true);return;}
                if(await Tool(new {action="migrationExport",id,file=save.FileName})!=null)Notice("已提取冷备，请妥善保管明文文件。");
                return;
            }
            var plan=await Tool(new {action=(bool)chosen["prepared"]?"migrationReview":"migrationPrepare",id});
            if(plan==null)return;
            var summary=new TextBox{Text=(string)plan["report"],IsReadOnly=true,Height=230,TextWrapping=TextWrapping.Wrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Top};
            var check=new CheckBox{Content="已退出旧客户端连接、浏览器窗口和桥接，原部署不会自动启动"};
            var phrase=new TextBox{MaxLength=8};
            var username=new TextBox{MaxLength=128};
            var password=new PasswordBox{MaxLength=256};
            var fields=Column(summary,
                Detail("候选会整体替换当前桌面数据。旧设备不会自动接入，需重新登录和签发令牌。API、定时检测和入口观察默认关闭。"),
                Detail("当前桌面版本和数据将成为新的回退点，取代原快捷回退点。仅查看请点取消。"),
                check);
            if((bool)plan["login"])
            {
                fields.Children.Add(Detail("核对 Docker 管理账号和密码（仅在本机验证，不记住密码）"));
                fields.Children.Add(username);
                fields.Children.Add(HeadingRow(password));
            }
            fields.Children.Add(Detail("如需立即切换，请输入「确认切换」"));
            fields.Children.Add(phrase);
            if(!Form("切换计划 · 10 分钟有效",fields,
                ()=>check.IsChecked!=true?"请先确认已处理外部连接。":phrase.Text=="确认切换"?"":"请准确输入确认切换。","退出并切换"))
            {password.Clear();return;}
            var pending=Tool(new {action="migrationApprove",id,username=username.Text,password=password.Password});
            password.Clear();
            var approval=await pending;
            if(approval==null || quitting)return;
            maintenance="--adopt "+id;
            Quit();
        }

        async void ReviewAcceptance()
        {
            var result=await Tool(new {action="migrationStatus"});
            if(result==null)return;
            var receipt=result["receipt"];
            string status=receipt["backup"]==null?"当前配置没有整卷迁移记录":"来自冷备 "+((string)receipt["backup"]).Substring(0,8);
            var fields=Column(Title(status),Detail("订阅刷新异常 "+result["failed"]+"    已导入入口 "+result["entries"]+
                "    浏览器绑定 "+result["bindings"]+"\n可回退版本 "+((string)result["previous"]??"无")),
                Detail("当前配置重载后的最近一次出口查询结果。下方可发起批量检测，导出使用已保存的手动记录。"),
                new TextBox{Text=result["listeners"].Any()?String.Join("\n",result["listeners"].Values<string>()):"没有已启用的代理池",
                    IsReadOnly=true,Height=114,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},
                Detail("以下为手动验收记录。订阅或代理池变化后重新确认。上次记录 "+LocalTime(result["report"]["at"])));
            var previous=result["report"]["items"] as JArray;
            var picks=result["labels"].Select((label,i)=>{
                var pick=new ComboBox{ItemsSource=new[]{"未验收","已通过","需处理","不使用"},SelectedIndex=previous==null?0:(int)previous[i]};
                fields.Children.Add(Row(Detail((string)label),pick));
                return pick;
            }).ToArray();
            var task=new ComboBox{ItemsSource=new[]{"保存手动记录","打开健康监控","查看回退步骤","打开版本回退设置","批量检测可用端口","导出脱敏验收报告"},SelectedIndex=0};
            fields.Children.Add(HeadingRow(task));
            if(!Form("验收与回退",fields,()=>"","继续"))return;
            if(task.SelectedIndex==1){Navigate(8);return;}
            if(task.SelectedIndex==4)
            {
                if(!Confirm("通过所有已启用、有效且可检测的代理池访问 ipwho.is，使用健康监控设置的次数。不会开启会话或接入设备。继续？"))return;
                if(await Tool(new {action="migrationCheck"})!=null)Navigate(8);
                return;
            }
            if(task.SelectedIndex==5)
            {
                var save=new SaveFileDialog{FileName="PPM-Acceptance-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json",
                    Filter="JSON 报告|*.json",OverwritePrompt=false};
                if(!PickReport(save))return;
                try
                {
                    var saved=previous==null?new int[result["labels"].Count()]:previous.Values<int>().ToArray();
                    var report=new {generated=Files.Now,ports=result["listeners"],previousVersion=result["previous"],
                        subscriptionFailures=result["failed"],browserBindings=result["bindings"],verifiedRoutes=result["entries"],
                        recorded=result["report"]["at"],manual=result["labels"].Select((label,i)=>new {label,
                            outcome=new[]{"未验收","已通过","需处理","不使用"}[saved[i]]})};
                    using(var file=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var writer=new StreamWriter(file))writer.Write(Files.Json(report));
                    Notice("已导出最近保存的验收记录和端口状态。");
                }
                catch {Notice("请检查磁盘并选择未使用的文件名。",true);}
                return;
            }
            if(task.SelectedIndex==2)
            {
                Details("回退顺序","1. 先在设置中导出桌面新增配置。断开 MuMu，确认设备恢复，结束会话并关闭相关浏览器。\n\n"+
                    "2. 若要恢复切换前的桌面数据，使用「设置 → 系统与诊断 → 回退版本」。回退不会合并新增记录。\n\n"+
                    "3. 如需返回 Docker，请彻底退出桌面应用，确认监听端口和设备映射释放，再从原部署目录启动原有容器。不要删除卷或覆盖原数据。\n\n"+
                    "4. 需要设备时才启动桥接，重新确认设备归属后接入。不要启用旧守护任务。");
                return;
            }
            if(task.SelectedIndex==3){Navigate(6);return;}
            if(await Tool(new {action="migrationRecord",revision=(string)result["revision"],items=picks.Select(p=>p.SelectedIndex).ToArray()})!=null)
                Notice("已保存手动验收记录。");
        }
    }
}
