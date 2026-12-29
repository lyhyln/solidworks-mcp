using System;
using System.Linq;
using System.Collections.Generic;
using SW=SolidWorks.Interop.sldworks;
using C=SolidWorks.Interop.swconst;

internal sealed partial class Session {
    internal static string Key(SW.IDimension d){return String.Join("@",d.FullName.Split('@').Take(2));}
    internal void Equation(string key,string expression){
        var em=(SW.IEquationMgr)Doc.GetEquationMgr();
        Require(em!=null&&!em.LinkToFile,"方程已链接外部文件，未修改。");
        int ix=em.Add2(-1,"\""+key+"\" = "+expression,true);
        Require(ix>=0,"无法创建方程："+key);
    }
    internal void Shaft(double[] dias,double[] lengths,double bore){
        New(1);
        double z=0, vol=0;
        var refs=new List<string>();
        for(int i=0;i<dias.Length;i++){
            string n="轴段"+(i+1);
            var f=RoundLayer(n,dias[i],lengths[i],"直径","长度",z,false,false);
            var lengthsHere=Dimensions(f).Where(d=>Key(d).Split('@')[1]==n && d.GetType()==0).ToArray();
            if(i==0) Require(lengthsHere.Length==1,"轴段长度未识别。");
            if(i>0){
                Require(lengthsHere.Length==2,"轴段的深度或偏移尺寸未识别。");
                var depth=lengthsHere.FirstOrDefault(d=>d.Name=="长度" || d.Name=="D1");
                Require(depth!=null,"轴段长度不可识别。");
                CheckValue(depth.SystemValue*1000,lengths[i],"轴段长度");
                var start=lengthsHere.Single(d=>Key(d)!=Key(depth));
                CheckValue(start.SystemValue*1000,z,"轴段起点");
                if(depth.Name!="长度")DimName(depth,"长度");
                DimName(start,"起点");
                Equation(Key(start),String.Join(" + ",refs.ToArray()));
            }
            refs.Add("\"长度@"+n+"\"");
            vol+=Math.PI*0.25*(dias[i]*dias[i]-bore*bore)*lengths[i];
            z+=lengths[i];
        }
        if(bore>0)RoundLayer("轴向通孔",bore,z,"内径",null,0,true,true);
        VerifyVolume(vol);Iso();
    }
    internal void BoxProfile(double x,double y,double w,double h,string xName="中心X",string yName="中心Y"){
        var sketch=(SW.ISketch)Sm.ActiveSketch;
        var segments=Items((object)Sm.CreateCenterRectangle(x*mm,y*mm,0,(x+w/2)*mm,(y+h/2)*mm,0)).Cast<SW.ISketchSegment>().ToArray();
        Require(segments.Length>=4,"矩形创建失败。");
        var pts=Items((object)sketch.GetSketchPoints2()).Cast<SW.ISketchPoint>().Where(p=>Near(p.X*1000,x)&&Near(p.Y*1000,y)).ToArray();
        Require(pts.Length<=1,"矩形中心点不唯一。");
        SW.ISketchPoint center=pts.FirstOrDefault();
        // Depending on the previous sketch, SOLIDWORKS returns diagonals or two bisectors.
        // In the second case no centre point exists yet. Bind it to a construction-line midpoint.
        if(center==null){
            var axis=Items((object)sketch.GetSketchSegments()).Cast<SW.ISketchSegment>().FirstOrDefault(l=>l.ConstructionGeometry);
            Require(axis!=null,"模板未生成中心构造线。");
            bool was=Sm.AddToDB;
            try{ Sm.AddToDB=true;center=(SW.ISketchPoint)Sm.CreatePoint(x*mm,y*mm,0); }
            finally{ Sm.AddToDB=was; }
            Require(center!=null&&center.Select4(false,null)&&axis.Select4(true,null),"无法标记矩形中心。");
            Doc.SketchAddConstraints("sgATMIDDLE");
            Doc.ClearSelection2(true);
        }
        var origin=Math.Abs(x)+Math.Abs(y)>1e-8?FixedPoint():null;
        Locate(origin,center,x,y,xName,yName,Math.Max(w,h)*0.6+5);
        var lines=segments.Where(a=>!a.ConstructionGeometry).ToArray();
        Require(lines.Length==4,"矩形的四条边不完整。");
        foreach(int dir in new int[]{1,2}){
            var edge=lines.First(a=>{
                var line=(SW.ISketchLine)a;
                var p=(SW.ISketchPoint)line.GetStartPoint2();
                var q=(SW.ISketchPoint)line.GetEndPoint2();
                return dir==1?Near(p.Y,q.Y,1e-9)&&p.Y>y*mm:Near(p.X,q.X,1e-9)&&p.X>x*mm;
            });
            Doc.ClearSelection2(true);
            Require(edge.Select4(false,null),"无法选中矩形边。");
            LengthDim(dir==1?"宽度":"高度",dir==1?w:h,dir==1?x:x+w/2+8,dir==1?y+h/2+8:y,dir);
        }
    }
    internal void Plate(double w,double h,double t,double bore,double pitchX,double pitchY,double hole){
        New(1);
        var rect=Begin("底板轮廓");
        BoxProfile(0,0,w,h);
        End(rect);
        Extrude(rect,"底板",t);
        if(bore>0)RoundLayer("中心孔",bore,t,"孔径",null,0,true,true);
        if(hole>0){
            int k=0;
            foreach(double y in new double[]{pitchY/2,-pitchY/2})
            foreach(double x in new double[]{pitchX/2,-pitchX/2}){
                string title="角孔"+(++k);
                RoundLayer(title,hole,t,"孔径",null,0,true,true,x,y,"横向半距","纵向半距");
                if(k>1)foreach(string key in new string[]{"孔径","横向半距","纵向半距"})
                    Equation(key+"@"+title+"截面","\""+key+"@角孔1截面\"");
            }
        }
        VerifyVolume((w*h-Math.PI/4*(bore*bore+4*hole*hole))*t);
        Iso();
    }
}
