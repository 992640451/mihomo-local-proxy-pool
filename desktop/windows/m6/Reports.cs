using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        bool PickReport(FileDialog picker)
        {
            modal=true;
            try {return picker.ShowDialog(MainWindow)==true;}
            finally {modal=false;}
        }
        string BackupPassword(bool exporting)
        {
            var pass=new PasswordBox{MaxLength=256};
            var repeat=new PasswordBox{MaxLength=256};
            var fields=Column(Detail("恢复口令（8–256 位）"),pass);
            if(exporting)
            {
                fields.Children.Add(Detail("再次输入。请另外保存口令，遗失后无法恢复。"));
                fields.Children.Add(repeat);
            }
            try
            {
                if(!Form(exporting?"加密备份":"预检恢复包",fields,()=>pass.Password.Length<8?"至少需要 8 位。":
                    exporting && pass.Password!=repeat.Password?"两次口令不一致。":"",exporting?"导出":"预检"))return null;
                return pass.Password;
            }
            finally {pass.Clear();repeat.Clear();}
        }

        async void ExportReport(bool diagnostic)
        {
            try
            {
                var save=new SaveFileDialog{Filter="JSON 文件|*.json",DefaultExt=".json",OverwritePrompt=false,
                    FileName="PPM-"+(diagnostic?"Diagnostics":"Backup")+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json"};
                if(!PickReport(save))return;
                if(File.Exists(save.FileName)){Notice("请使用新文件名，已有文件不会被覆盖。",true);return;}
                string password=diagnostic?null:BackupPassword(true);
                if(!diagnostic && password==null)return;
                var result=await Tool(new {action=diagnostic?"exportDiagnostics":"export",password});
                if(result==null)return;
                using(var file=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(file))writer.Write(Files.Json(result));
                Notice(diagnostic?"已导出诊断报告。":"已导出加密备份，请妥善保存口令。");
            }
            catch {Notice("文件未能完整写入，请检查目标目录和磁盘空间。",true);}
        }

        async void RestoreReport()
        {
            try
            {
                var open=new OpenFileDialog{Filter="PPM 加密备份|*.json"};
                if(!PickReport(open))return;
                if(new FileInfo(open.FileName).Length>34*1024*1024){Notice("文件超过 34 MiB。",true);return;}
                var recoveryPackage=Files.Read(open.FileName);
                var password=BackupPassword(false);
                if(password==null)return;
                var plan=await Tool(new {action="plan",recoveryPackage,password});
                if(plan==null)return;
                var labels=new[]{"订阅","节点","代理池"};
                var lines=new[]{"subscriptions","nodes","ports"}.Select((key,i)=>{
                    var delta=plan["changes"][key];
                    return labels[i]+"    新增 "+delta["added"].Count()+"    修改 "+delta["modified"].Count()+
                        "    删除 "+delta["deleted"].Count()+"    保留 "+delta["unchanged"];
                });
                string summary=String.Join("\n",lines);
                if(plan["mapping"].Any())
                    summary+="\n\n仅在桌面版重映射以下端口，Docker 保持原样。\n"+String.Join("\n",plan["mapping"].Values<string>());
                if(!(bool)plan["canApply"])
                {
                    Details("无法恢复",summary+"\n\n"+String.Join("\n",plan["errors"].Values<string>().Distinct())+
                        "\n缺少节点的端口数 "+plan["missingNodes"].Count()+"，含不可用节点的端口数 "+plan["unavailableNodes"].Count());
                    return;
                }
                var review=new TextBox{Text=summary,IsReadOnly=true,Height=220,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                    TextWrapping=System.Windows.TextWrapping.Wrap};
                if(!Form("确认恢复配置",Column(review,Detail("将替换现有订阅、节点和代理池。请确认来源可信且已备份当前配置。")),
                    ()=>"","确认替换"))return;
                if(await Tool(new {action="apply",recoveryPackage,password,planToken=(string)plan["planToken"]})==null)return;
                await Send(new {action="snapshot"});
                Notice("已恢复订阅、节点和代理池。");
            }
            catch {Notice("无法读取恢复包，请检查文件格式和口令。",true);}
        }
    }
}
