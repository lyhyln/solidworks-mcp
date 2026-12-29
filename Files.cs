using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SW=SolidWorks.Interop.sldworks;

internal sealed partial class Session {
    internal static string Root=Path.GetFullPath(Environment.GetEnvironmentVariable("SW_MCP_WORKSPACE")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"SOLIDWORKS-MCP"));
    internal static string FileAt(string stem,string extension,bool fresh=true){
        Require(stem!=null&&stem.Trim()==stem&&stem.Length>0&&stem.Length<=85 && !stem.StartsWith(".")&&!stem.EndsWith(".")&&!stem.StartsWith("~$") &&
            !Regex.IsMatch(stem,@"\.(sldprt|sldasm|slddrw|png|stl|stp|step|pdf|x_t)$",RegexOptions.IgnoreCase) &&
            !stem.Any(c=>char.IsControl(c)||Path.GetInvalidFileNameChars().Contains(c)||"@#%".Contains(c)) &&
            !Regex.IsMatch(stem,@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)",RegexOptions.IgnoreCase),
            "请提供工作目录内的文件名，不带路径、扩展名或特殊字符。");
        Require(Directory.Exists(Root),"工作目录不存在："+Root);
        string dest=Path.GetFullPath(Path.Combine(Root,stem+extension));
        Require(Same(Path.GetDirectoryName(dest),Root)&&dest.Length<240,"目标路径无效或过长。");
        if(fresh)Require(!File.Exists(dest)&&!Directory.Exists(dest),"为防止覆盖，请更换名称："+dest);
        return dest;
    }
    internal void Expect(string target){
        CheckActive();
        string path=Doc.GetPathName();
        Require(!String.IsNullOrEmpty(target)&&Same(target,String.IsNullOrEmpty(path)?Doc.GetTitle():path),
          "请先用 sw_status 读取目标，target 需与活动文档的完整路径一致，未保存时使用完整标题。");
    }
    internal void NoSelection(){
        Require(((SW.ISelectionMgr)Doc.SelectionManager).GetSelectedObjectCount2(-1)==0,
                "请取消当前选择后再操作，避免仅导出选中部分。");
    }
    internal SW.IModelDoc2 LoadNative(string file,int kind){
        CheckReady();
        Require(File.Exists(file) && (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"未找到工作目录内的普通文件。");
        int err=0,warn=0;
        var found=Items((object)App.GetDocuments()).Cast<SW.IModelDoc2>().FirstOrDefault(d=>Same(d.GetPathName(),file));
        if(found==null){
            found=(SW.IModelDoc2)App.OpenDoc6(file,kind,1,"",ref err,ref warn);
            Require(found!=null&&err==0,"打开文档失败，错误码 "+err);
            if(warn!=0)Notes.Add("打开警告 "+warn+"："+Path.GetFileName(file));
        }
        if(!Object.ReferenceEquals(App.ActiveDoc,found)){
            found=(SW.IModelDoc2)App.ActivateDoc3(Path.GetFileName(file),false,1,ref err);
            Require(found!=null && err==0,"激活文档失败，代码 "+err);
        }
        Doc=found;CheckActive();
        Require(Doc.GetType()==kind&&Same(Doc.GetPathName(),file),"活动文档与请求不符。");
        return Doc;
    }
    internal void CheckNewName(string file){
        Require(!File.Exists(file)&&!Directory.Exists(file),"文件已经存在，拒绝覆盖。");
        foreach(var d in Items((object)App.GetDocuments()).Cast<SW.IModelDoc2>()){
            var title=Path.GetFileNameWithoutExtension(d.GetPathName());
            if(!string.IsNullOrEmpty(title))Require(!Same(Path.GetFileName(file),Path.GetFileName(d.GetPathName())),"已有同名文档在内存中，换一个名称。");
        }
    }
    internal List<string> Saved=new List<string>();
    internal void SaveNew(string dest){
        CheckActive();
        if(Doc.GetType()==1) ValidatePart();
        CheckNewName(dest);
        NativeSave(dest,false);
        Saved.Add(dest);
    }
    internal void ValidatePart(){
        CheckActive();
        Require(Doc.GetType()==1 && Doc.GetActiveSketch2()==null,"请先完成草图并确认是零件。");
        Require(Doc.EditRebuild3(),"重建未通过，不保存。");
        foreach(var f in Features()){
            bool warn;int err=f.GetErrorCode2(out warn);
            if(err==0)continue;
            Require(warn,"特征 "+f.Name+" 错误 "+err+"，未写入目标。");
            Notes.Add(f.Name+" 警告 "+err);
        }
        Require(Doc.Extension.NeedsRebuild2==0,"重建没有完成。");
        Require(Bodies().Length>0,"零件中没有实体。");
    }
    internal static string TempPath(string ext){return Path.Combine(Root,"SWtemp_"+Guid.NewGuid().ToString("N")+ext);}
    internal void Png(string path){
        CheckActive();
        string bmp=TempPath(".bmp");
        try{
            Doc.GraphicsRedraw2();
            Require(Doc.SaveBMP(bmp,1440,1080)&&File.Exists(bmp),"SOLIDWORKS 未能保存预览。");
            using(var img=Image.FromFile(bmp))
            using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write)){
                img.Save(stream,ImageFormat.Png);
            }
        } finally {if(File.Exists(bmp))File.Delete(bmp);}
    }
    internal static string Ext(string format){
        switch(format){
            case "part":return ".SLDPRT";case "assembly":return ".SLDASM";case "drawing":return ".SLDDRW";
            case "step":return ".STEP";case "png":return ".png";case "pdf":return ".pdf";
            case "parasolid":return ".x_t";case "stl":return ".STL";
            default:throw new ArgumentException("不可用的文件格式。");
        }
    }
    internal static void Preflight(string name,string[] formats,string kind,bool native){
        if(native)FileAt(name,Ext(kind));
        Require(formats.Distinct().Count()==formats.Length,"格式重复。");
        foreach(string fmt in formats){
            Require(fmt=="png"||(kind=="drawing"?fmt=="pdf":fmt=="step"||kind=="part"&&(fmt=="stl"||fmt=="parasolid")),
                    "此文档不支持 "+fmt+" 导出。");
            FileAt(name,Ext(fmt));
        }
    }
    internal void Export(string name,string[] formats){
        CheckReady();
        NoSelection();
        Preflight(name,formats,DocKind(Doc.GetType()),false);
        string original=Doc.GetPathName();
        foreach(var fmt in formats){
            string file=FileAt(name,Ext(fmt));
            if(fmt=="png")Png(file);
            else NativeSave(file,true);
            Saved.Add(file);
            CheckActive();
            Require(Same(original,Doc.GetPathName()),"导出后活动文档路径变化，已停止。");
            if(fmt=="step") {
                using(var reader=new StreamReader(file))Require((reader.ReadLine()??"").Contains("ISO-10303-21"),"STEP 文件头不正确。");
            }
            if(fmt=="stl")Notes.Add("STL 本身不存储单位，按本机 SOLIDWORKS 导出选项生成，使用前请确认比例。");
        }
    }
    internal sealed class Edit {
        internal string key;internal double oldValue,newValue;
    }
    internal SW.IDimension CheckDim(Edit edit){
        Require(!string.IsNullOrWhiteSpace(edit.key)&&edit.key.Count(c=>c=='@')==1,"尺寸名需要是 sw_inspect 返回的 尺寸@特征。");
        var d=(SW.IDimension)Doc.Parameter(edit.key);
        Require(d!=null&&Key(d)==edit.key,"找不到尺寸："+edit.key);
        Require(!d.ReadOnly&&d.DrivenState==2&&d.GetType()==0,"限可写的线性驱动尺寸，方程从动尺寸请修改源参数。");
        CheckValue(d.SystemValue/mm,edit.oldValue,edit.key+" 原始值");
        return d;
    }
    internal void CheckSource(){
        CheckReady();CheckActive();NoSelection();
        string p=Doc.GetPathName();
        Require(Doc.GetType()==1 && Doc.GetConfigurationCount()==1 && !Doc.GetSaveFlag() &&
            !string.IsNullOrEmpty(p)&&File.Exists(p)&&Same(Path.GetExtension(p),".sldprt"),
            "请使用单配置、已保存且无未保存修改的 SLDPRT。");
        Require(Doc.Extension.NeedsRebuild2==0,"源零件需要重建。");
        var equations=(SW.IEquationMgr)Doc.GetEquationMgr();
        Require(equations==null||!equations.LinkToFile,"为避免写入外部方程，暂不支持此零件。");
    }
    internal void ValidateEdits(Edit[] edits){
        CheckSource();
        Require(edits.Length>=1&&edits.Length<=32&&edits.Select(e=>e.key).Distinct().Count()==edits.Length,"需提供 1–32 个互不重复的尺寸。");
        foreach(var edit in edits)CheckDim(edit);
    }
    // Reopen an isolated physical duplicate, then Save As to a NEW name only after checking it.
    internal void OnCopy(string dest,Action change){
        CheckSource();CheckNewName(dest);
        string original=Doc.GetPathName(),scratch=TempPath(".SLDPRT");
        var source=Doc;
        int bodyCount=Bodies().Length;
        using(var input=new FileStream(original,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        using(var output=new FileStream(scratch,FileMode.CreateNew,FileAccess.Write))input.CopyTo(output);
        try{
            LoadNative(scratch,1);
            Require(!Object.ReferenceEquals(source,Doc)&&!Doc.IsOpenedReadOnly(),"副本未正常打开。");
            change();
            ValidatePart();
            Require(Bodies().Length==bodyCount,"实体数量发生变化，请核对参数。");
            Require(Same(source.GetPathName(),original)&&!source.GetSaveFlag(),"源文档状态发生变化，已中止。");
            CheckActive();
            Require(Same(Doc.GetPathName(),scratch),"副本已切换。");
            Iso();
            SaveNew(dest);
        } finally {
            if(File.Exists(scratch)&&!Items((object)App.GetDocuments()).Cast<SW.IModelDoc2>().Any(d=>Same(d.GetPathName(),scratch)))File.Delete(scratch);
        }
    }
    internal void EditCopy(string dest,Edit[] edits){
        ValidateEdits(edits);
        OnCopy(dest,delegate{
            foreach(var edit in edits){
                var d=CheckDim(edit);
                int status=d.SetSystemValue3(edit.newValue*mm,1,null);
                Require(status==0,"改参失败 "+edit.key+"，代码 "+status);
            }
            Require(Doc.EditRebuild3(),"副本重建失败。");
            foreach(var edit in edits)CheckValue(((SW.IDimension)Doc.Parameter(edit.key)).SystemValue/mm,edit.newValue,edit.key+" 修改值");
        });
    }
}
