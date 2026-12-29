using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;
using J=System.Collections.Generic.Dictionary<string,object>;
using SW=SolidWorks.Interop.sldworks;
internal sealed partial class Session{
    static void Start(){
        if(Pids().Length==0){
            var cls=Type.GetTypeFromProgID(Prog,true).GUID;
            string path=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\"+cls.ToString("B")+@"\LocalServer32",null,null) as string;
            Require(!String.IsNullOrEmpty(path),"未注册 SOLIDWORKS 2024。");
            path=path.Trim().Trim('"');
            Require(Path.IsPathRooted(path)&&File.Exists(path)&&Same(Path.GetFileName(path),"SLDWORKS.exe")&&FileVersionInfo.GetVersionInfo(path).FileMajorPart==32,"未找到有效的 SOLIDWORKS 2024 安装。");
            Process.Start(new ProcessStartInfo(path){WorkingDirectory=Path.GetDirectoryName(path),UseShellExecute=false});
        }
        for(int i=0;i<40;i++){Thread.Sleep(250);if(Pids().Length==1)try{if(new Session().App.Visible)return;}catch{}}
    }
    internal static object Execute(string tool,J a){
        if(tool=="sw_start")Start();
        if(tool=="sw_status"||tool=="sw_start"){
            var ids=Pids();
            try{return new{ok=true,workspace=Root,host=new Session().Status()};}
            catch(Exception e){return new{ok=true,workspace=Root,host=new{connected=false,pids=ids,message=e.Message}};}
        }
        bool dry=a.Bool("dry_run",tool=="sw_edit_copy");
        string name=a.Str("name"),target=a.Str("target");
        string[] outputs=a.Arr("outputs").Cast<string>().ToArray();
        var s=new Session();
        if(tool=="sw_inspect"){
            if(target!="")s.Expect(target);
            return new{ok=true,model=s.Inspect(a.Bool("detail",true),(int)a.Num("limit",80))};
        }
        return s.Command<object>(delegate{
            s.CheckReady();
            if(target!="")s.Expect(target);
            switch(tool){
                case "sw_open":{
                    string kind=a.Str("kind","part");
                    s.LoadNative(FileAt(name,Ext(kind),false),kind=="part"?1:kind=="assembly"?2:3);
                    break;
                }
                case "sw_view":{
                    Require(s.Doc.GetType()==1||s.Doc.GetType()==2,"请激活零件或装配体。");
                    s.NoSelection();
                    string[] names={"","front","back","left","right","top","bottom","isometric","trimetric","dimetric"};
                    s.Iso(Array.IndexOf(names,a.Str("view")));
                    break;
                }
                case "sw_export":s.Export(name,outputs);break;
                case "sw_make_assembly":{
                    Preflight(name,outputs,"assembly",true);
                    string dest=FileAt(name,Ext("assembly"));s.CheckNewName(dest);
                    var items=a.Arr("components").Cast<J>().ToArray();
                    foreach(var part in items)Require(File.Exists(FileAt(part.Str("part"),Ext("part"),false)),"找不到组件："+part.Str("part"));
                    if(dry)return new{ok=true,preflight_only=true,files=items.Length,destination=dest};
                    s.Assembly(items);
                    s.SaveNew(dest);
                    if(outputs.Length>0)s.Export(name,outputs);
                    break;
                }
                case "sw_check_interference":return s.CheckClashes();
                case "sw_make_drawing":{
                    Preflight(name,outputs,"drawing",true);
                    string dest=FileAt(name,Ext("drawing"));s.CheckNewName(dest);
                    s.DrawViews();s.SaveNew(dest);
                    if(outputs.Length>0)s.Export(name,outputs);
                    break;
                }
                case "sw_make_flange":
                case "sw_make_shaft":
                case "sw_make_plate":
                case "sw_edit_copy":
                case "sw_build_part":{
                    Preflight(name,outputs,"part",true);
                    string dest=FileAt(name,Ext("part"));s.CheckNewName(dest);
                    Action action=null;
                    bool copy=false;
                    double bore=a.Num("bore_mm"),hole=a.Num("hole_mm"),t=a.Num("thickness_mm");
                    if(tool=="sw_make_flange"){
                        double outside=a.Num("outside_mm"),pitch=a.Num("pitch_mm");
                        int n=(int)a.Num("count");
                        Require(bore<outside,"内径必须小于外径。");
                        Require(n==0?(hole==0&&pitch==0):(pitch>0&&hole>0&&pitch+hole<outside&&pitch-hole>bore),"检查孔数、孔径和分布圆，安装孔须完全落在内外圆之间。");
                        Require(n<2||pitch*Math.Sin(Math.PI/n)>hole,"相邻安装孔发生相切或相交。");
                        action=delegate{s.Flange(outside,bore,t,pitch,hole,n);};
                    }else if(tool=="sw_make_shaft"){
                        var seg=a.Arr("segments").Cast<J>().ToArray();
                        var ds=seg.Select(x=>x.Num("diameter_mm")).ToArray();
                        var ls=seg.Select(x=>x.Num("length_mm")).ToArray();
                        Require(ds.Min()>bore&&ls.Sum()<=10000,"轴孔过大或总长超过 10000 mm。");
                        action=delegate{s.Shaft(ds,ls,bore);};
                    }else if(tool=="sw_make_plate"){
                        double w=a.Num("width_mm"),h=a.Num("height_mm"),px=a.Num("pitch_x_mm"),py=a.Num("pitch_y_mm");
                        Require(bore<Math.Min(w,h),"中心孔会超出板边。");
                        Require(hole==0?(px==0&&py==0):Math.Min(px,py)>hole&&px+hole<w&&py+hole<h&&Math.Sqrt(px*px+py*py)>hole+bore,"检查四孔间距、孔径及板边，不能相交或相切。");
                        action=delegate{s.Plate(w,h,t,bore,px,py,hole);};
                    }else if(tool=="sw_edit_copy"){
                        var edits=a.Arr("changes").Cast<J>().Select(x=>new Edit{key=x.Str("key"),oldValue=x.Num("old_mm"),newValue=x.Num("new_mm")}).ToArray();
                        s.ValidateEdits(edits);
                        copy=true;
                        action=delegate{s.EditCopy(dest,edits);};
                    }else{
                        copy=target.Length>0;
                        var steps=ValidateSteps(a,copy);
                        if(copy)s.CheckSource();
                        Action stepsAction=delegate{
                            s.Build(steps);
                            if(a.ContainsKey("expected_volume_mm3"))s.VerifyVolume(a.Num("expected_volume_mm3"));
                        };
                        action=delegate{if(copy)s.OnCopy(dest,stepsAction);else{s.New(1);stepsAction();}};
                    }
                    if(dry)return new {ok=true,preflight_only=true,tool=tool,destination=dest,requested=a,scope="已检查输入与目标，尚未建模或验证几何。"};
                    Require(action!=null,"未指定建模操作。");
                    action();if(!copy)s.SaveNew(dest);
                    if(outputs.Length>0)s.Export(name,outputs);
                    break;
                }
                default:throw new ArgumentException("未实现的工具。");
            }
            return new{ok=true,files=s.Saved,notes=s.Notes,model=s.Inspect(false)};
        });
    }
}
