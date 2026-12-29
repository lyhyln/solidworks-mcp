using System;
using System.Linq;
using System.Collections.Generic;
using SW=SolidWorks.Interop.sldworks;
using C=SolidWorks.Interop.swconst;

internal sealed partial class Session {
    internal SW.ISketchManager Sm {get{return Doc.SketchManager;}}
    internal SW.IFeature Begin(string name,int plane=0){
        CheckActive();
        Require(Doc.GetActiveSketch2()==null,"已有草图处于编辑状态。");
        var basis=Features().Where(f=>f.GetTypeName2()=="RefPlane").ElementAt(plane);
        Doc.ClearSelection2(true);
        Require(basis.Select2(false,0),"无法选择基准面。");
        Sm.InsertSketch(true);
        var sketch=(SW.ISketch)Sm.ActiveSketch;
        Require(sketch!=null,"进入草图失败。");
        OwnedSketch=sketch;
        var feature=(SW.IFeature)sketch;
        feature.Name=name;
        Require(feature.Name==name,"草图名不可用："+name);
        return feature;
    }
    internal void End(SW.IFeature sketch){
        CheckActive();
        Doc.ClearSelection2(true);
        Require(Sm.ActiveSketch!=null,"预期正在编辑新草图。");
        Sm.InsertSketch(true);
        Require(Sm.ActiveSketch==null,"未能正常退出新草图。");
        OwnedSketch=null;
        Healthy(sketch);
    }
    internal SW.ISketchPoint FixedPoint(double x=0,double y=0){
        var p=(SW.ISketchPoint)Sm.CreatePoint(x*mm,y*mm,0);
        Require(p!=null,"无法创建定位点。");
        FixCenter(p);
        return p;
    }
    internal void FixCenter(SW.ISketchPoint p){
        Doc.ClearSelection2(true);
        Require(p.Select4(false,null),"不能选择圆心。");
        Doc.SketchAddConstraints("sgFIXED");
        Doc.ClearSelection2(true);
    }
    // Avoid the interactive dimension dialog only for the duration of AddDimension.
    internal SW.IDimension LengthDim(string name,double length,double px,double py,int direction){
        int pref=(int)C.swUserPreferenceToggle_e.swInputDimValOnCreate;
        bool old=App.GetUserPreferenceToggle(pref);
        SW.IDisplayDimension dd;
        try {
            if(old)App.SetUserPreferenceToggle(pref,false);
            dd=(SW.IDisplayDimension)(direction==1?Doc.AddHorizontalDimension2(px*mm,py*mm,0):direction==2?Doc.AddVerticalDimension2(px*mm,py*mm,0):Doc.AddDimension2(px*mm,py*mm,0));
        } finally {if(old)App.SetUserPreferenceToggle(pref,old);}
        Doc.ClearSelection2(true);
        Require(dd!=null,"未能添加尺寸："+name);
        var d=(SW.IDimension)dd.GetDimension2(0);
        Require(d!=null && d.DrivenState!=1,"无法创建驱动尺寸："+name);
        double value=d.SystemValue*1000;
        CheckValue(value,length,name+" (mm)");
        DimName(d,name);
        return d;
    }
    internal void Locate(SW.ISketchPoint origin,SW.ISketchPoint center,double x,double y,string xName,string yName,double pad){
        if(Math.Abs(x)<1e-8 && Math.Abs(y)<1e-8){FixCenter(center);return;}
        for(int dir=1;dir<=2;dir++){
            Doc.ClearSelection2(true);
            Require(origin.Select4(false,null)&&center.Select4(true,null),"草图定位选择失败。");
            double value=dir==1?Math.Abs(x):Math.Abs(y);
            if(value<1e-8){
                Doc.SketchAddConstraints(dir==1?"sgVERTPOINTS":"sgHORIZPOINTS");
                Doc.ClearSelection2(true);
            }else LengthDim(dir==1?xName:yName,value,dir==1?x/2:x+(x<0?-pad:pad),dir==1?y+(y<0?-pad:pad):y/2,dir);
        }
    }
    internal SW.ISketchSegment Circle(double x,double y,double diameter,string diameterName,string xName,string yName){
        var sm=Sm;
        bool old=sm.AddToDB;
        SW.ISketchSegment seg;
        SW.ISketchPoint o=null;
        try{
            sm.AddToDB=true;
            seg=(SW.ISketchSegment)sm.CreateCircleByRadius(x*mm,y*mm,0,diameter*mm/2);
            Require(seg!=null,"圆创建失败。");
        } finally {sm.AddToDB=old;}
        var center=(SW.ISketchPoint)((SW.ISketchArc)seg).GetCenterPoint2();
        if(Math.Abs(x)+Math.Abs(y)>1e-8)o=FixedPoint();
        Locate(o,center,x,y,xName,yName,diameter*0.7+5);
        Require(seg.Select4(false,null),"无法选择草图圆。");
        LengthDim(diameterName,diameter,x+diameter*.58,y-diameter*.49,0);
        return seg;
    }
    internal SW.IFeature Extrude(SW.IFeature sketch,string name,double depth,bool cut=false,bool through=false,double offset=0,bool reverse=false,bool merge=true,string depthName="厚度"){
        CheckActive();
        Doc.ClearSelection2(true);
        Require(sketch.Select2(false,0),"草图无法选中："+sketch.Name);
        int start=Math.Abs(offset)<1e-9?0:3;
        SW.IFeature f;
        if(cut)
            f=Doc.FeatureManager.FeatureCut4(true,false,!reverse,through?1:0,0,depth*mm,0,false,false,false,false,0,0,false,false,false,false,false,true,true,false,false,false,start,Math.Abs(offset)*mm,offset<0,true);
        else
            f=Doc.FeatureManager.FeatureExtrusion3(true,false,reverse,0,0,depth*mm,0,false,false,false,false,0,0,false,false,false,false,merge,true,true,start,Math.Abs(offset)*mm,offset<0);
        Require(f!=null,"拉伸操作没有生成特征："+name);
        Named(f,name);
        if(!through && !String.IsNullOrEmpty(depthName)){
            var ds=Dimensions(f).Where(d=>d.FullName.Split('@').Skip(1).FirstOrDefault()==name && Near(d.SystemValue*1000,depth)).ToArray();
            if(ds.Length==1)DimName(ds[0],depthName);
        }
        Doc.ClearSelection2(true);
        return f;
    }
    internal SW.IFeature RoundLayer(string feature,double diameter,double depth,string diaName,string depthName,double offset,bool cut,bool through,double centerX=0,double centerY=0,string xName="横向距离",string yName="纵向距离"){
        var sf=Begin(feature+"截面");
        Circle(centerX,centerY,diameter,diaName,xName,yName);
        End(sf);
        return Extrude(sf,feature,depth,cut,through,offset,false,true,depthName);
    }
    internal void BoltPattern(SW.IFeature seed,double outside,int count){
        var face=Items((object)Bodies().Single().GetFaces()).Cast<SW.IFace2>().First(f=>{
            var s=(SW.ISurface)f.GetSurface();
            return s.IsCylinder() && Near(Dbl((object)s.CylinderParams)[6]*2000,outside);
        });
        Doc.ClearSelection2(true);
        var sel=(SW.ISelectionMgr)Doc.SelectionManager;
        var axis=sel.CreateSelectData();axis.Mark=1;
        Require(((SW.IEntity)face).Select4(false,axis) && seed.Select2(true,4),"圆周阵列选择失败。");
        var fpat=Doc.FeatureManager.FeatureCircularPattern5(count,Math.PI*2,false,"",false,true,false,false,false,false,0,0,"",false);
        Named(fpat,"安装孔圆周阵列");
        Doc.ClearSelection2(true);
    }
    internal void Flange(double outside,double bore,double t,double boltPitch,double hole,int count){
        New(1);
        RoundLayer("圆盘",outside,t,"外径","厚度",0,false,false);
        if(bore>0) RoundLayer("中心通孔",bore,t,"内径",null,0,true,true);
        if(count>0){
            var seed=RoundLayer("安装通孔",hole,t,"孔径",null,0,true,true,boltPitch/2,0,"分布半径");
            if(count>1) BoltPattern(seed,outside,count);
        }
        VerifyVolume(Math.PI/4*(outside*outside-bore*bore-count*hole*hole)*t);
        Iso();
    }
}
