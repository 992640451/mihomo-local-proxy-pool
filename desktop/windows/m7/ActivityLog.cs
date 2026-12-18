using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        void ActivityLog()
        {
            body.Children.Add(Row(Column(Text("操作记录",26,Navy,true),Detail("本机持久化记录配置变更、恢复、诊断和登录结果。敏感内容会在写入前脱敏。")),
                Btn("刷新",()=>RefreshAudit()),Btn("清理记录",()=>{
                    if(!Confirm("清空本机全部操作记录？此操作无法撤销。"))return;
                    auditOffset=0;RefreshAudit(true);
                })));
            var filter=new ComboBox{ItemsSource=new[]{"全部结果","成功","失败"},SelectedIndex=auditFilter};
            var keyword=new TextBox{Text=auditQuery,MaxLength=80,Tag="搜索操作名称或动作代码"};
            Action searchLogs=()=>{auditFilter=filter.SelectedIndex;auditQuery=keyword.Text.Trim();auditOffset=0;RefreshAudit();};
            filter.SelectionChanged+=delegate{searchLogs();};
            keyword.KeyDown+=(sender,args)=>{if(args.Key==System.Windows.Input.Key.Enter)searchLogs();};
            int total=auditData==null?0:auditData["rows"].Count();
            var options=Columns("80 115 16 * 70 118",Text("结果筛选"),filter,new Border(),keyword,Btn("查找",searchLogs),Text("当前显示 "+total+" 条",13,Slate));
            body.Children.Add(Card(options));
            if(auditData==null)return;
            var list=Column();
            if((bool)auditData["logUnavailable"])list.Children.Add(Detail("本次运行有记录未写入，请检查磁盘。"));
            if(total==0)list.Children.Add(Pad(Detail("暂无操作记录"),24,30));
            foreach(var row in auditData["rows"]){
                bool success=(string)row["outcome"]=="success";
                list.Children.Add(Pad(Columns("24 162 * 54",Text("●",12,success?Green:"#B33438"),Text(LocalTime(row["created_at"]),13,Slate),
                    Column(Text(((string)row["message"]??"").Replace("自由猫","第三方代理软件"),14,Navy,true),
                        Text(row["action"]+" · "+row["source"],12,Slate)),Text(success?"成功":"失败",13,success?Green:"#B33438")),24,14,list.Children.Count!=0));
            }
            if(auditOffset>0 || (bool)auditData["more"]){
                var previous=Btn("上一页",()=>{auditOffset-=50;RefreshAudit();});previous.IsEnabled=auditOffset>0;
                var next=Btn("加载更早记录",()=>{auditOffset+=50;RefreshAudit();});next.IsEnabled=(bool)auditData["more"];
                list.Children.Add(Pad(Row(Detail("第 "+(auditOffset/50+1)+" 页"),previous,next),20,12,true));
            }
            body.Children.Add(Surface(list,0,0));
        }
    }
}
