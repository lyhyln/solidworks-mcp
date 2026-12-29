using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Threading;
using SW=SolidWorks.Interop.sldworks;
using C=SolidWorks.Interop.swconst;

internal sealed partial class Session {
    internal SW.ISldWorks App;
    internal SW.IModelDoc2 Doc;
    internal SW.ISketch OwnedSketch;
    internal static readonly string Templates=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"SOLIDWORKS","SOLIDWORKS 2024","templates");
    internal const string Prog="SldWorks.Application.32";
    internal const double mm=0.001;
    internal static void Require(bool pass, string problem) { if(!pass) throw new InvalidOperationException(problem); }
    internal static double R(double v) { return Math.Round(v,7); }
    internal static bool Near(double a,double b,double abs=1e-5) {return Math.Abs(a-b)<=abs;}
    internal static void CheckValue(double v,double target,string label,double tol=1e-5){
        Require(Near(v,target,tol),label+" 读回 "+v+"，预期 "+target);
    }
    internal static object[] Items(object array) {return (array as object[]) ?? new object[0];}
    internal static double[] Dbl(object arr) {return (arr as double[]) ?? new double[0];}
    internal static string DocKind(int kind) { return kind==1?"part":kind==2?"assembly":kind==3?"drawing":"unknown"; }
    internal static bool Same(string a,string b){return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    internal static string Template(int kind) {
        return Path.Combine(Templates,kind==1?"gb_part.prtdot":kind==2?"gb_assembly.asmdot":"gb_a3.drwdot");
    }
    internal static int[] Pids(){
        var ids=new List<int>();
        foreach(var proc in Process.GetProcessesByName("SLDWORKS")) using(proc) {
            if(proc.SessionId==Process.GetCurrentProcess().SessionId) ids.Add(proc.Id);
        }
        return ids.ToArray();
    }
    internal Session(){
        var ids=Pids();
        Require(ids.Length==1,ids.Length==0?"请先打开 SOLIDWORKS 2024，或使用 sw_start。":"当前桌面有多个 SOLIDWORKS 实例，无法唯一确定目标。这次没有操作。");
        try {App=(SW.ISldWorks)Marshal.GetActiveObject(Prog);}
        catch(COMException){throw new InvalidOperationException("未连接到 SOLIDWORKS 2024。请检查启动是否完成、弹窗及两程序的权限级别。");}
        Require(ids[0]==App.GetProcessID() && App.RevisionNumber().StartsWith("32."),"当前实例与 SOLIDWORKS 2024 不匹配。");
        Doc=(SW.IModelDoc2)App.ActiveDoc;
    }
    internal void CheckActive(){
        var current=(SW.IModelDoc2)App.ActiveDoc;
        Require(Doc!=null && current!=null && Object.ReferenceEquals(current,Doc),"活动文档已变化，已停止。请重新读取 sw_status。");
    }
    internal void CheckReady(){
        Require(App.Visible,"SOLIDWORKS 正在启动或未显示，请等主窗口就绪。");
        if(Doc!=null){
            CheckActive();
            if(Doc.GetType()==3) {
                var drawing=(SW.IDrawingDoc)Doc;
                Require(drawing.GetEditSheet()&&!drawing.GetEditBlock(),"请先退出图纸格式或块编辑。");
            } else Require(Doc.GetActiveSketch2()==null,"正在编辑草图。请先完成或退出编辑，插件不会代为结束。");
        }
    }
    internal SW.IModelDoc2 New(int kind){
        CheckReady();
        string path=Template(kind);
        Require(File.Exists(path),"模板不存在："+path);
        var created=(SW.IModelDoc2)App.NewDocument(path,0,0,0);
        Require(created!=null && !Object.ReferenceEquals(created,Doc),"无法从模板建立新文档。");
        Doc=created;
        CheckActive();
        Require(Doc.GetType()==kind && string.IsNullOrEmpty(Doc.GetPathName()),"新文档类型或初始状态不正确。");
        return Doc;
    }
    internal T Command<T>(Func<T> work){
        bool old=App.CommandInProgress;
        Require(!old,"SOLIDWORKS 正在执行其他操作，请结束当前命令后再试。");
        try { App.CommandInProgress=true; return work(); }
        catch(Exception error) {
            string active="";
            try {
                if(Doc!=null && Object.ReferenceEquals(Doc,App.ActiveDoc)){
                    if(OwnedSketch!=null&&Object.ReferenceEquals(OwnedSketch,Sm.ActiveSketch)) Sm.InsertSketch(true);
                    active=" 当前文档："+Doc.GetTitle()+"。";
                }
            }catch(COMException){}
            string files=Saved.Count==0?"":" 已经保存："+String.Join("、",Saved);
            throw new InvalidOperationException(error.Message+active+files,error);
        }
        finally {App.CommandInProgress=old;}
    }
    internal IEnumerable<SW.IFeature> Features(SW.IModelDoc2 model=null){
        var d=model??Doc;
        int count=0;
        for(var f=(SW.IFeature)d.FirstFeature();f!=null && ++count<=10000;f=(SW.IFeature)f.GetNextFeature()) yield return f;
    }
    internal static IEnumerable<SW.IDimension> Dimensions(SW.IFeature f){
        int count=0;
        for(var dd=(SW.IDisplayDimension)f.GetFirstDisplayDimension();dd!=null && ++count<=512;dd=(SW.IDisplayDimension)f.GetNextDisplayDimension(dd)){
            var dim=(SW.IDimension)dd.GetDimension2(0);
            if(dim!=null)yield return dim;
        }
    }
    internal static void Healthy(SW.IFeature f) {
        Require(f!=null,"没有得到特征，检查草图、方向或尺寸是否相交。");
        bool warn;int code=f.GetErrorCode2(out warn);
        Require(code==0 || warn,"特征 "+f.Name+" 重建出错，代码 "+code);
    }
    internal SW.IBody2[] Bodies(){
        Require(Doc.GetType()==1,"需要活动零件。");
        return Items((object)((SW.IPartDoc)Doc).GetBodies2(0,false)).Cast<SW.IBody2>().ToArray();
    }
    internal double Volume(){
        return Bodies().Sum(b=>Dbl((object)b.GetMassProperties(1.0))[3]*1e9);
    }
    internal void VerifyVolume(double theoretical){
        CheckActive();
        Require(Doc.EditRebuild3(),"重建未通过，未保存。");
        Require(Bodies().Length==1,"预期为单实体，结果不符。");
        CheckValue(Volume(),theoretical,"体积 mm³",Math.Max(0.0002,Math.Abs(theoretical)*1e-6));
    }
    internal static SW.IFeature Named(SW.IFeature f,string name) {
        Healthy(f);
        f.Name=name;
        Require(f.Name==name,"特征命名未成功，已有同名特征或名称无效："+name);
        return f;
    }
    internal static void DimName(SW.IDimension dim,string name){
        if(String.IsNullOrEmpty(name))return;
        dim.Name=name;
        Require(dim.Name==name,"尺寸无法命名为 "+name);
    }
    internal void Iso(int view=7){
        CheckActive();
        Doc.ClearSelection2(true);
        Doc.ShowNamedView2("",view);
        Doc.ViewZoomtofit2();
        Doc.GraphicsRedraw2();
    }
    internal void NativeSave(string path,bool copy){
        CheckActive();
        Require(!File.Exists(path)&&!Directory.Exists(path),"目标已存在，拒绝覆盖："+path);
        Doc.ClearSelection2(true);
        int err=0,warn=0;
        bool ok=Doc.Extension.SaveAs3(path,0,copy?3:1,null,null,ref err,ref warn);
        Require(ok&&err==0&&File.Exists(path)&&new FileInfo(path).Length>0,"保存失败。错误 "+err+"，警告 "+warn+"。请检查文件："+path);
        if(warn!=0)Notes.Add("SOLIDWORKS 保存警告 "+warn+"："+Path.GetFileName(path));
        if(!copy)Require(Same(Doc.GetPathName(),path),"保存后活动文档路径异常，请检查。");
    }
    internal readonly List<string> Notes=new List<string>();
}
