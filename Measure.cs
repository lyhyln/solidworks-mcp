using System;
using System.Linq;
using System.Collections.Generic;
using SW=SolidWorks.Interop.sldworks;

internal sealed partial class Session {
    internal static object Summary(SW.IModelDoc2 d){
        if(d==null)return null;
        return new {title=d.GetTitle(),path=d.GetPathName(),kind=DocKind(d.GetType()),dirty=d.GetSaveFlag(),read_only=d.IsOpenedReadOnly()};
    }
    internal object Status(){
        var docs=Items((object)App.GetDocuments());
        return new { connected=true,visible=App.Visible,version=App.RevisionNumber(),pid=App.GetProcessID(),active=Summary(Doc),document_count=App.GetDocumentCount(),
            open_documents=docs.Take(40).Cast<SW.IModelDoc2>().Select(Summary).ToArray(),
            templates=new{part=System.IO.File.Exists(Template(1)),assembly=System.IO.File.Exists(Template(2)),drawing=System.IO.File.Exists(Template(3))}};
    }
    internal static double[] Extremes(SW.IBody2 b){
        var extents=new double[6];
        for(int i=0;i<6;i++){
            int k=i%3;int sign=i<3?-1:1;
            double x=0,y=0,z=0;
            Require(b.GetExtremePoint(k==0?sign:0,k==1?sign:0,k==2?sign:0,out x,out y,out z),"无法确定实体精确边界。");
            extents[i]=R(1000*(k==0?x:k==1?y:z));
        }
        return extents;
    }
    internal object PartGeometry(bool detailed){
        var bs=Bodies();
        var cylinders=new List<object>();
        var extent=new double[]{double.MaxValue,double.MaxValue,double.MaxValue,double.MinValue,double.MinValue,double.MinValue};
        double volume=0,area=0;
        int faceCount=0;
        if(bs.Length==0)return new {solid_bodies=0};
        if(bs.Length>200)return new {solid_bodies=bs.Length,detail="实体较多，请在简化配置下读取几何。"};
        for(int i=0;i<bs.Length;i++){
            var b=bs[i];
            var limits=Extremes(b);
            for(int k=0;k<6;k++)extent[k]=k<3?Math.Min(extent[k],limits[k]):Math.Max(extent[k],limits[k]);
            var mass=Dbl((object)b.GetMassProperties(1.0));
            Require(mass.Length>=5,"实体几何数据不完整。");
            volume+=mass[3]*1e9; area+=mass[4]*1e6;
            int nf=b.GetFaceCount();faceCount+=nf;
            if(detailed && nf<=1200 && faceCount<=2500 && cylinders.Count<96){
                foreach(var face in Items((object)b.GetFaces()).Cast<SW.IFace2>()){
                    var surf=(SW.ISurface)face.GetSurface();
                    if(surf==null||!surf.IsCylinder())continue;
                    var p=Dbl((object)surf.CylinderParams);
                    if(p.Length!=7)continue;
                    cylinders.Add(new {body=i+1,diameter_mm=R(p[6]*2000),axis_point_mm=new[]{R(p[0]*1000),R(p[1]*1000),R(p[2]*1000)},axis=new[]{R(p[3]),R(p[4]),R(p[5])}});
                    if(cylinders.Count>=96)break;
                }
            }
        }
        return new {solid_bodies=bs.Length,volume_mm3=R(volume),area_mm2=R(area),face_count=faceCount,xyz_min_max_mm=extent,
            size_mm=new[]{R(extent[3]-extent[0]),R(extent[4]-extent[1]),R(extent[5]-extent[2])},
            cylindrical_faces=detailed?cylinders:null,cylinder_scan_limited=!detailed||faceCount>1200||cylinders.Count==96};
    }
    internal static object FeatureList(SW.IModelDoc2 doc,IEnumerable<SW.IFeature> features,int limit){
        var result=new List<object>();var seen=new HashSet<string>();
        int dims=0;
        foreach(var f in features){
            var type=f.GetTypeName2();
            if(type.EndsWith("Folder")||new[]{"RefPlane","OriginProfileFeature","HistoryFolder","CommentsFolder","FtrFolder","SensorFolder","MaterialFolder","DetailCabinet","Reference","SelectionSetFolder","Annotations","CoordSys"}.Contains(type)) continue;
            bool warning;int err=f.GetErrorCode2(out warning);
            int? constrained=null;
            if(type=="ProfileFeature"||type=="3DProfileFeature"){
                var sk=(SW.ISketch)f.GetSpecificFeature2();
                if(sk!=null)constrained=sk.GetConstrainedStatus();
            }
            var list=new List<object>();
            if(!f.IsSuppressed())foreach(var d in Dimensions(f)){
                string name=Key(d);
                if(!seen.Add(name))continue;
                int dt=d.GetType();
                double scale=dt==0?1000:dt==1?180/Math.PI:1;
                list.Add(new {key=name,value=R(d.SystemValue*scale),units=dt==0?"mm":dt==1?"deg":dt==2?"count":"system",driving=d.DrivenState==2,read_only=d.ReadOnly});
                if(++dims>=240)break;
            }
            result.Add(new {name=f.Name,kind=type,suppressed=f.IsSuppressed(),error=warning?0:err,warning=warning?err:0,
                sketch=constrained==null?null:constrained==3?"fully_defined":constrained==2?"under_defined":"status_"+constrained,dimensions=list});
            if(result.Count>=limit || dims>=240)break;
        }
        return new{items=result,limit_reached=result.Count>=limit || dims>=240};
    }
    internal static object AssemblyInfo(SW.IModelDoc2 d){
        var asm=(SW.IAssemblyDoc)d;
        var comps=Items((object)asm.GetComponents(true)).Cast<SW.IComponent2>().ToArray();
        return new {top_level_count=comps.Length,components=comps.Take(120).Select(c=>{
            var trans=(SW.IMathTransform)c.Transform2;
            var t=trans==null?new double[0]:Dbl((object)trans.ArrayData);
            return new {name=c.Name2,path=c.GetPathName(),fixed_in_assembly=c.IsFixed(),state=c.GetSuppression2(),
                position_mm=t.Length>=12?t.Skip(9).Take(3).Select(q=>R(q*1000)).ToArray():null,rotation=t.Length>=9?t.Take(9).Select(R).ToArray():null};
        }).ToArray()};
    }
    internal static object DrawingInfo(SW.IModelDoc2 d){
        var dd=(SW.IDrawingDoc)d;
        var sheet=(SW.ISheet)dd.GetCurrentSheet();
        var sheetView=(SW.IView)dd.GetFirstView();
        var views=new List<object>();
        if(sheetView!=null)for(var v=(SW.IView)sheetView.GetNextView();v!=null && views.Count<100;v=(SW.IView)v.GetNextView()){
            views.Add(new {name=v.GetName2(),model=v.GetReferencedModelName(),scale=v.ScaleDecimal,
                orientation=v.GetOrientationName(),outline_mm=Dbl((object)v.GetOutline()).Select(x=>R(x*1000)).ToArray()});
        }
        double w=0,h=0;sheet.GetSize(ref w,ref h);
        return new{active_sheet=sheet.GetName(),size_mm=new[]{R(w*1000),R(h*1000)},sheets=(object)dd.GetSheetNames(),views=views};
    }
    internal object Inspect(bool detail=true,int count=80){
        CheckActive();
        int type=Doc.GetType();
        var info=new Dictionary<string,object>();
        info["document"]=Summary(Doc);
        if(type==1||type==2){
            var config=(SW.IConfiguration)Doc.GetActiveConfiguration();
            info["configuration"]=config==null?"":config.Name;
            info["configuration_count"]=Doc.GetConfigurationCount();
            info["needs_rebuild"]=Doc.Extension.NeedsRebuild2;
        }
        if(type==1){
            info["geometry"]=PartGeometry(detail);
            if(detail){
                info["features"]=FeatureList(Doc,Features(),count);
                var eq=(SW.IEquationMgr)Doc.GetEquationMgr();
                if(eq!=null)info["equations"]=Enumerable.Range(0,Math.Min(eq.GetCount(),64)).Select(i=>eq.get_Equation(i)).ToArray();
            }
        }else if(type==2)info["assembly"]=AssemblyInfo(Doc);
        else if(type==3)info["drawing"]=DrawingInfo(Doc);
        return info;
    }
}
