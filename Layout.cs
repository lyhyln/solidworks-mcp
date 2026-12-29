using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using J=System.Collections.Generic.Dictionary<string,object>;
using SW=SolidWorks.Interop.sldworks;

internal sealed partial class Session {
    // SOLIDWORKS uses the three local basis vectors as rows, then translation in metres.
    internal static double[] TransformFor(J item){
        var ang=item.Arr("rotation_deg").Select(v=>Convert.ToDouble(v)*Math.PI/180).ToArray();
        if(ang.Length==0)ang=new double[3];
        var xyz=item.Arr("origin_mm").Select(v=>Convert.ToDouble(v)*mm).ToArray();
        double cx=Math.Cos(ang[0]),sx=Math.Sin(ang[0]),cy=Math.Cos(ang[1]),sy=Math.Sin(ang[1]),cz=Math.Cos(ang[2]),sz=Math.Sin(ang[2]);
        return new double[]{
            cz*cy,sz*cy,-sy,
            cz*sy*sx-sz*cx,sz*sy*sx+cz*cx,cy*sx,
            cz*sy*cx+sz*sx,sz*sy*cx-cz*sx,cy*cx,
            xyz[0],xyz[1],xyz[2],1,0,0,0};
    }
    internal void Assembly(J[] parts){
        string[] files=parts.Select(p=>FileAt(p.Str("part"),Ext("part"),false)).ToArray();
        foreach(var file in files.Distinct(StringComparer.OrdinalIgnoreCase)){
            LoadNative(file,1);
            Require(!Doc.GetSaveFlag()&&Doc.Extension.NeedsRebuild2==0&&Doc.GetConfigurationCount()==1,"请先确认源零件已保存、重建且为单配置："+file);
        }
        New(2);
        var asm=(SW.IAssemblyDoc)Doc;
        var maths=(SW.IMathUtility)App.GetMathUtility();
        var inserted=new List<SW.IComponent2>();
        for(int i=0;i<parts.Length;i++){
            CheckActive();
            var c=(SW.IComponent2)asm.AddComponent5(files[i],0,"",false,"",0,0,0);
            Require(c!=null && Same(c.GetPathName(),files[i]),"加载零件失败："+files[i]);
            inserted.Add(c);
            if(c.IsFixed()){
                Require(c.Select4(false,null,false),"无法选择组件。");
                asm.UnfixComponent(); Doc.ClearSelection2(true);
            }
            c.Transform2=(SW.MathTransform)maths.CreateTransform(TransformFor(parts[i]));
            if(parts[i].Bool("fixed",true)){
                Require(c.Select4(false,null,false),"无法选择需固定的组件。");
                asm.FixComponent();Doc.ClearSelection2(true);
            }
        }
        Require(Doc.EditRebuild3()&&asm.GetComponentCount(true)==parts.Length,"装配体重建或组件数量检查失败。");
        for(int i=0;i<inserted.Count;i++){
            var c=inserted[i];var read=Dbl((object)c.Transform2.ArrayData);var target=TransformFor(parts[i]);
            for(int k=0;k<13;k++)CheckValue(read[k],target[k],c.Name2+" 变换分量"+k,1e-7);
            Require(c.IsFixed()==parts[i].Bool("fixed",true),"组件固定状态不符："+c.Name2);
        }
        Iso();
        Notes.Add("已按坐标放置并校验各原点。未自动添加装配配合，移动装配文件时请一并保留引用零件。");
    }
    internal object CheckClashes(){
        CheckActive();NoSelection();
        Require(Doc.GetType()==2,"请选择活动装配体。");
        var asm=(SW.IAssemblyDoc)Doc;
        var components=Items((object)asm.GetComponents(false)).Cast<SW.IComponent2>().ToArray();
        Require(components.Length>=2&&components.Length<=150,"需要含 2–150 个组件的装配体。");
        Require(components.All(c=>c.GetModelDoc2()!=null),"有未解析或压缩的组件，检查前请先还原。");
        // Work on temporary bodies. The UI interference manager can dirty a clean assembly.
        bool before=Doc.GetSaveFlag();
        var modeler=(SW.IModeler)App.GetModeler();
        var copies=new List<Tuple<string,SW.IBody2,double[]>>();
        foreach(var c in components){
            if(((SW.IModelDoc2)c.GetModelDoc2()).GetType()!=1)continue;
            object info;
            var bodies=Items((object)c.GetBodies3(0,out info)).Cast<SW.IBody2>().ToArray();
            Require(bodies.Length>0,"组件没有可计算的实体："+c.Name2);
            foreach(var body in bodies){
                var b=(SW.IBody2)body.Copy();
                Require(b!=null&&b.ApplyTransform(c.Transform2),"无法生成定位后的临时实体。");
                copies.Add(Tuple.Create(c.Name2,b,Extremes(b)));
                Require(copies.Count<=180,"装配体实体过多，请分组检查。");
            }
        }
        var hits=new List<object>();int tested=0;
        for(int i=0;i<copies.Count;i++)for(int j=i+1;j<copies.Count;j++){
            var a=copies[i];var b=copies[j];
            if(a.Item1==b.Item1)continue;
            if(Enumerable.Range(0,3).Any(k=>a.Item3[k]>=b.Item3[k+3]||b.Item3[k]>=a.Item3[k+3]))continue;
            Require(++tested<=600,"可能相交的实体对过多，请分组检查。");
            object facesA,facesB,overlap;
            bool success=modeler.CheckInterferenceBetweenTwoBodies(a.Item2,b.Item2,false,out facesA,out facesB,out overlap);
            if(!success || Items(overlap).Length==0){
                // The API can also return false for disjoint objects with overlapping boxes.
                // Ask the solid kernel for a Boolean common volume before declaring no clash.
                var aa=(SW.IBody2)a.Item2.Copy();var bb=(SW.IBody2)b.Item2.Copy();
                int err;overlap=aa.Operations2(15901,bb,out err);
                Require(err==0||err==1067||err==5||err==6,"未能验证组件："+a.Item1+" / "+b.Item1+"，布尔运算代码 "+err);
            }
            var bodies=Items(overlap).Cast<SW.IBody2>().ToArray();
            double v=bodies.Sum(body=>Dbl((object)body.GetMassProperties(1.0))[3]*1e9);
            if(v>1e-7)hits.Add(new{components=new[]{a.Item1,b.Item1},volume_mm3=R(v),regions=bodies.Length});
        }
        Require(Doc.GetSaveFlag()==before,"检查后文档状态变化，请核查。");
        return new {ok=true,count=hits.Count,hits=hits.Take(60).ToArray(),truncated=hits.Count>60,bodies=copies.Count,exact_checks=tested,scope="当前配置下不同组件的相交实体对，含隐藏实体。仅接触不计，不检验公差或运动范围。"};
    }
    static double[] Outline(SW.IView v){return Dbl((object)v.GetOutline()).Select(q=>q*1000).ToArray();}
    static void MoveView(SW.IView v,double x,double y){
        var pos=Dbl((object)v.Position);
        var bounds=Outline(v);
        pos[0]+=mm*(x-(bounds[0]+bounds[2])/2);
        pos[1]+=mm*(y-(bounds[1]+bounds[3])/2);
        v.Position=pos;
    }
    static bool Collides(double[] a,double[] b,double padding=0){
        return a[0]<b[2]+padding && a[2]>b[0]-padding && a[1]<b[3]+padding && a[3]>b[1]-padding;
    }
    internal void PackViews(SW.ISheet sheet,SW.IView iso){
        var projected=Items((object)sheet.GetViews()).Cast<SW.IView>().Where(v=>!Object.ReferenceEquals(v,iso)).ToArray();
        Require(projected.Length==3,"投影视图数量不符。");
        var right=projected.OrderByDescending(v=>Outline(v)[0]+Outline(v)[2]).First();
        var rest=projected.Where(v=>!Object.ReferenceEquals(v,right)).OrderByDescending(v=>Outline(v)[1]+Outline(v)[3]).ToArray();
        var front=rest[0];var lower=rest[1];
        var views=new[]{front,lower,right,iso};
        foreach(var view in projected)view.SetDisplayMode3(false,1,false,false);
        foreach(var view in views)view.UseSheetScale=1;
        // Keep the projected views linked. Reserve a separate column for the shaded ISO view
        // and the lower right corner for the GB title block. Use actual SW envelopes, not pixels.
        var scales=new[]{20.0,10,5,4,2.5,2,1,0.5,0.4,0.25,0.2,0.1,0.05,0.025,0.02,0.01,0.005,0.002};
        Doc.EditRebuild3();
        double scale=front.ScaleDecimal;
        int attempts=0;
        while(attempts++<6){
            var boxes=views.Select(Outline).ToArray();
            double a=Math.Max(boxes[0][2]-boxes[0][0],boxes[1][2]-boxes[1][0]);
            double b=boxes[2][2]-boxes[2][0],c=boxes[3][2]-boxes[3][0];
            double f=Math.Max(boxes[0][3]-boxes[0][1],boxes[2][3]-boxes[2][1]);
            double t=boxes[1][3]-boxes[1][1],q=boxes[3][3]-boxes[3][1];
            double maxRatio=Math.Min(Math.Min(332/(a+b+c),191/(f+t)),185/q);
            double wanted=scales.FirstOrDefault(v=>v<=scale*maxRatio+1e-7);
            if(attempts==1 || maxRatio<1){
                if(wanted>0 && !Near(wanted,scale)){
                    sheet.SetScale(wanted>1?wanted:1,wanted>1?1:1/wanted,false,false);
                    foreach(var v in views)v.UseSheetScale=1;
                    Doc.EditRebuild3();scale=front.ScaleDecimal;
                    continue;
                }
            }
            Require(maxRatio>0.98,"视图过大，请选择较小的源模型。");
            double padding=(365-a-b-c)/4;
            double cx=36+padding+a/2,rx=cx+a/2+padding+b/2,ix=401-padding-c/2;
            double fy=153+(t+28)/2,ty=153-(f+28)/2;
            MoveView(front,cx,fy);MoveView(lower,cx,ty);MoveView(right,rx,fy);MoveView(iso,ix,169);
            Doc.EditRebuild3();Doc.GraphicsRedraw2();
            var now=views.Select(Outline).ToArray();
            for(int i=0;i<4;i++){
                var u=now[i];
                Require(u[0]>26&&u[2]<415&&u[1]>6&&u[3]<291 && !Collides(u,new[]{231.0,0.0,420.0,63.0},2)
                    && !Collides(u,new[]{25.0,278.0,90.0,297.0},2),"视图与国标边框相交，已停止保存。");
                for(int j=0;j<i;j++)Require(!Collides(u,now[j],1),"视图重叠，已停止保存。");
                CheckValue(views[i].ScaleDecimal,scale,"视图比例",0.0001);
            }
            return;
        }
        throw new InvalidOperationException("未能排布视图。");
    }
    internal void DrawViews(){
        CheckReady();CheckActive();
        Require(Doc.GetType()==1||Doc.GetType()==2,"仅接受活动零件或装配。");
        string source=Doc.GetPathName();
        Require(File.Exists(source)&&!Doc.GetSaveFlag()&&Doc.Extension.NeedsRebuild2==0,"先保存并确认模型重建无误。");
        var names=Items((object)Doc.GetModelViewNames()).Cast<string>().ToArray();
        string iso=names.FirstOrDefault(n=>n.StartsWith("*") && (n.Contains("等轴")||n.ToLowerInvariant().Contains("isometric")));
        if(iso==null && names.Length>7)iso=names[7];
        Require(!String.IsNullOrEmpty(iso),"未找到等轴测标准视图。");
        New(3);
        var dr=(SW.IDrawingDoc)Doc;
        var sheet=(SW.ISheet)dr.GetCurrentSheet();
        double w=0,h=0;sheet.GetSize(ref w,ref h);
        Require(w>h && w>0.35 && h>0.26,"需要 A3 横向模板。");
        Require(dr.Create1stAngleViews2(source),"第一角法三视图生成失败。");
        var isoView=(SW.IView)dr.CreateDrawViewFromModelView3(source,iso,w*.74,h*.36,0);
        Require(isoView!=null,"无法创建等轴测视图。");
        isoView.SetDisplayMode3(false,3,false,true);
        PackViews(sheet,isoView);
        Doc.EditRebuild3();
        Doc.ViewZoomtofit2();
        Doc.GraphicsRedraw2();
        var views=Items((object)sheet.GetViews()).Cast<SW.IView>().ToArray();
        Require(views.Length==4,"视图数量不符。");
        Notes.Add("第一角法视图底稿。仅生成视图，请复核布局、尺寸公差、剖视、比例和标题栏，不能直接投产。");
    }
}
